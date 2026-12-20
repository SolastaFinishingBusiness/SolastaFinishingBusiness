using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

/// <summary>
/// Adds the recorded damage steps (reductions, resistances, vulnerabilities, immunity, halving and the like) to the
/// hover of a combat log damage line, between the nominal damage and the game's difficulty multiplier line, and ends
/// the hover with the final damage when it differs from the nominal damage shown.
/// </summary>
[UsedImplicitly]
internal static class DamageTooltipPatcher
{
    [HarmonyPatch(typeof(GameConsole), nameof(GameConsole.DamageReceived))]
    [UsedImplicitly]
    internal static class DamageReceived_Patch
    {
        // GameConsole.DamageReceived builds the hover text in V_2: the damage type, then "Nominal damage output"
        // (with the roll's dice), then fetches IGameSettingsService to add the difficulty multiplier line. The steps
        // are added right before that fetch, which is also the target of the branch that skips the roll details,
        // so its labels move to the inserted code.
        // At the end the method passes V_2 to the log entry (ldloc.2, ldnull, callvirt GameConsoleEntry.AddParameter,
        // after the optional "Difficulty multiplier" line), so the final damage line is appended to the value read
        // there. The nominal value the hover shows travels between the two insertions in a local declared here, so
        // each call has its own and a damage line logged while another is being built can't disturb it. Both anchors
        // are found before anything is changed: without the step anchor the method is left as it is; without the
        // final anchor only the steps are added.
        [UsedImplicitly]
        internal static IEnumerable<CodeInstruction> Transpiler(
            IEnumerable<CodeInstruction> instructions, ILGenerator generator)
        {
            var codes = instructions.ToList();
            var stepIndex = codes.FindIndex(code =>
                code.opcode == OpCodes.Call && code.operand is MethodInfo
                {
                    Name: nameof(ServiceRepository.GetService), IsGenericMethod: true
                } method && method.GetGenericArguments()[0] == typeof(IGameSettingsService));

            if (stepIndex < 0)
            {
                Main.Error("DamageReceived_Patch: the difficulty multiplier anchor was not found");

                return codes;
            }

            var finalIndex = FindFinalAnchor(codes, stepIndex);

            if (finalIndex < 0)
            {
                Main.Error("DamageReceived_Patch: the final damage anchor was not found");
            }

            var shownNominal = generator.DeclareLocal(typeof(int));
            var first = new CodeInstruction(OpCodes.Ldloc_2);

            codes[stepIndex].MoveLabelsTo(first);

            var steps = new List<CodeInstruction>
            {
                first,
                new(OpCodes.Ldarg_1), // character
                new(OpCodes.Ldarg_2), // damage
                new(OpCodes.Ldarg_3), // damage type
                new(OpCodes.Ldarg_S, 5), // roll info
                new(OpCodes.Ldloca, shownNominal),
                new(OpCodes.Call, AccessTools.Method(typeof(DamageReceived_Patch), nameof(AddSteps))),
                new(OpCodes.Stloc_2)
            };

            // the final insertion comes later in the method, so it goes in first to keep the step index valid; it
            // follows the ldloc.2 and turns the tooltip on the stack into the tooltip with the final line
            if (finalIndex >= 0)
            {
                codes.InsertRange(finalIndex + 1,
                [
                    new CodeInstruction(OpCodes.Ldloc, shownNominal),
                    new CodeInstruction(OpCodes.Ldarg_2), // damage
                    new CodeInstruction(OpCodes.Call,
                        AccessTools.Method(typeof(DamageReceived_Patch), nameof(AddFinal)))
                ]);
            }

            codes.InsertRange(stepIndex, steps);

            return codes;
        }

        // The "Difficulty multiplier" term and the store of V_2 after it, then the read of V_2 that is passed straight
        // to GameConsoleEntry.AddParameter (ldloc.2, ldnull, callvirt). Returns the index of that ldloc.2, or -1 when
        // the sequence isn't there or isn't unique.
        private static int FindFinalAnchor(List<CodeInstruction> codes, int start)
        {
            var term = codes.FindIndex(start,
                code => code.opcode == OpCodes.Ldstr && code.operand as string == "Feedback/&DamageMultiplierLine");

            if (term < 0)
            {
                return -1;
            }

            var store = codes.FindIndex(term, code => code.opcode == OpCodes.Stloc_2);

            if (store < 0)
            {
                return -1;
            }

            var found = -1;

            for (var i = store + 1; i + 2 < codes.Count; i++)
            {
                if (codes[i].opcode != OpCodes.Ldloc_2 || codes[i + 1].opcode != OpCodes.Ldnull ||
                    codes[i + 2].opcode != OpCodes.Callvirt || codes[i + 2].operand is not MethodInfo
                    {
                        Name: nameof(GameConsoleEntry.AddParameter)
                    } method || method.DeclaringType != typeof(GameConsoleEntry))
                {
                    continue;
                }

                if (found >= 0)
                {
                    return -1;
                }

                found = i;
            }

            return found;
        }

        // The record is taken (and so consumed) for every logged damage line, so it never reaches a later line. The
        // steps are shown only when they start from the nominal damage and end at the logged damage; otherwise the
        // hover stays as the game made it. shownNominal is the value the hover's nominal line ends up showing: the
        // game's value on every path that leaves the line alone, the recorded value once the line is rebuilt.
        private static string AddSteps(
            string tooltip, RulesetActor character, int damage, string damageType, RollInfo rollInfo,
            out int shownNominal)
        {
            // added up like the game does (modifier first, then each die, unchecked), so an overflow wraps instead of
            // throwing where the game wouldn't
            var rollTotal = 0;

            if (rollInfo != null)
            {
                rollTotal = rollInfo.Modifier;

                foreach (var value in rollInfo.Values)
                {
                    rollTotal = unchecked(rollTotal + value);
                }
            }

            shownNominal = DamageHoverFinal.ShownNominal(rollInfo != null, rollTotal, damage, false, 0);

            if (!DamageBreakdownContext.TryTake(character, damageType, out var record) ||
                rollInfo == null || !record.HasRollInfo || !record.Reconciled || record.Final != damage)
            {
                return tooltip;
            }

            // The game shows the roll's dice plus modifier as the nominal damage. A cached roll, a doubled critical
            // bonus or extra dice added after the roll make the recorded starting value differ. The steps are worked
            // out from the recorded value, so the nominal line is rebuilt with it and without the dice details, which
            // would no longer add up to it. The damage type text is rebuilt as the game makes it, so only the part
            // after it is replaced; if it doesn't match, the hover is left as the game made it.
            if (rollTotal != record.Nominal)
            {
                var damageDefinition = DatabaseRepository.GetDatabase<DamageDefinition>().GetElement(damageType, true);

                if (damageDefinition == null)
                {
                    return tooltip;
                }

                var typeText = Gui.Format("{0}: {1}", damageDefinition.GuiPresentation.Title,
                    damageDefinition.GuiPresentation.Description);

                if (!tooltip.StartsWith(typeText))
                {
                    return tooltip;
                }

                tooltip = typeText + "\n\n" +
                          Gui.Format("Feedback/&DamageValueLine", record.Nominal.ToString());
                // the rebuilt line stays the shown nominal even when no step line follows (a difficulty-only record,
                // whose line the game writes itself)
                shownNominal = DamageHoverFinal.ShownNominal(true, rollTotal, damage, true, record.Nominal);
            }

            var lines = record.Steps.Select(FormatStep).Where(x => x != null).ToList();

            return lines.Count == 0 ? tooltip : tooltip + "\n" + string.Join("\n", lines);
        }

        // Ends the hover with "Final damage output: <logged damage>" when that differs from the nominal value shown,
        // whether or not the step lines were added: the logged damage is the number the log line itself shows.
        private static string AddFinal(string tooltip, int shownNominal, int damage)
        {
            return DamageHoverFinal.ShowFinal(shownNominal, damage)
                ? tooltip + "\n" + Gui.Format("Feedback/&DamageFinalLine", damage.ToString())
                : tooltip;
        }

        [CanBeNull]
        private static string FormatStep(DamageStep step)
        {
            var sources = Sources(step);

            switch (step.Kind)
            {
                case DamageStepKind.Resistance:
                    return Gui.Format("Feedback/&DamageStepResistance", sources);
                case DamageStepKind.Vulnerability:
                    return Gui.Format("Feedback/&DamageStepVulnerability", sources);
                case DamageStepKind.Immunity:
                    return Gui.Format("Feedback/&DamageStepImmunity", sources);
                case DamageStepKind.Halved:
                    return Gui.Format("Feedback/&DamageStepHalved", sources);
                case DamageStepKind.Doubled:
                    return Gui.Format("Feedback/&DamageStepDoubled", sources);
                case DamageStepKind.AttackerMultiplier:
                case DamageStepKind.DefenderMultiplier:
                    return Multiplier(step.Factor, sources);
                case DamageStepKind.MultiplierCapped:
                    return Gui.Format("Feedback/&DamageStepCapped", sources, Factor(step.Factor));
                case DamageStepKind.Reduction:
                    var reduced = step.Before - step.After;

                    return reduced == 0 ? null : Gui.Format("Feedback/&DamageStepReduction", sources, Amount(reduced));
                case DamageStepKind.AdditionalDamage:
                    var added = step.After - step.Before;

                    return added == 0
                        ? null
                        : Gui.Format(added > 0 ? "Feedback/&DamageStepAdditional" : "Feedback/&DamageStepReduction",
                            sources, Amount(added));
                case DamageStepKind.HitPointFloor:
                case DamageStepKind.Flying:
                    var adjusted = step.After - step.Before;

                    return adjusted == 0
                        ? null
                        : Gui.Format("Feedback/&DamageStepAdjustment", sources,
                            (adjusted > 0 ? "+" : "-") + Amount(adjusted));
                // the game's own "Difficulty multiplier" line follows the steps
                case DamageStepKind.Difficulty:
                default:
                    return null;
            }
        }

        private static string Multiplier(float factor, string sources)
        {
            return factor switch
            {
                2f => Gui.Format("Feedback/&DamageStepDoubled", sources),
                0.5f => Gui.Format("Feedback/&DamageStepHalved", sources),
                _ => Gui.Format("Feedback/&DamageStepMultiplier", sources, Factor(factor))
            };
        }

        // " (Fire Resistance, Stoneskin)" or " (Uncanny Dodge, saving throw)": the visible source names, then the
        // reasons of a halving; empty when there is neither.
        private static string Sources(DamageStep step)
        {
            var names = step.SourceTitleTerms.Select(x => Gui.Localize(x))
                .Concat(step.Reasons.Select(x => Gui.Localize($"Feedback/&DamageReason{x}")))
                .Where(x => !string.IsNullOrEmpty(x))
                .Distinct()
                .ToList();

            return names.Count == 0
                ? string.Empty
                : " " + Gui.Format("Feedback/&DamageStepSources", string.Join(", ", names));
        }

        private static string Amount(int value)
        {
            return System.Math.Abs(value).ToString(CultureInfo.InvariantCulture);
        }

        private static string Factor(float factor)
        {
            return factor switch
            {
                0.5f => "1/2",
                0.25f => "1/4",
                _ => factor.ToString("0.###", CultureInfo.CurrentCulture)
            };
        }
    }
}
