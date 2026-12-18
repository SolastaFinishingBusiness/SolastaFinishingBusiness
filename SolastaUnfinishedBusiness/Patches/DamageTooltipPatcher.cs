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
/// hover of a combat log damage line, between the nominal damage and the game's difficulty multiplier line.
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
        [UsedImplicitly]
        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var addSteps = AccessTools.Method(typeof(DamageReceived_Patch), nameof(AddSteps));
            var inserted = false;

            foreach (var code in instructions)
            {
                if (!inserted && code.opcode == OpCodes.Call && code.operand is MethodInfo
                    {
                        Name: nameof(ServiceRepository.GetService), IsGenericMethod: true
                    } method && method.GetGenericArguments()[0] == typeof(IGameSettingsService))
                {
                    inserted = true;

                    var first = new CodeInstruction(OpCodes.Ldloc_2);

                    code.MoveLabelsTo(first);

                    yield return first;
                    yield return new CodeInstruction(OpCodes.Ldarg_1); // character
                    yield return new CodeInstruction(OpCodes.Ldarg_2); // damage
                    yield return new CodeInstruction(OpCodes.Ldarg_3); // damage type
                    yield return new CodeInstruction(OpCodes.Ldarg_S, 5); // roll info
                    yield return new CodeInstruction(OpCodes.Call, addSteps);
                    yield return new CodeInstruction(OpCodes.Stloc_2);
                }

                yield return code;
            }

            if (!inserted)
            {
                Main.Error("DamageReceived_Patch: the difficulty multiplier anchor was not found");
            }
        }

        // The record is taken (and so consumed) for every logged damage line, so it never reaches a later line. The
        // steps are shown only when they start from the nominal damage and end at the logged damage; otherwise the
        // hover stays as the game made it.
        private static string AddSteps(
            string tooltip, RulesetActor character, int damage, string damageType, RollInfo rollInfo)
        {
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
            var shownNominal = rollInfo.Modifier + rollInfo.Values.Sum();

            if (shownNominal != record.Nominal)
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
            }

            var lines = record.Steps.Select(FormatStep).Where(x => x != null).ToList();

            return lines.Count == 0 ? tooltip : tooltip + "\n" + string.Join("\n", lines);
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
                            (adjusted > 0 ? "+" : "\u2212") + Amount(adjusted));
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
                0.5f => "\u00bd",
                0.25f => "\u00bc",
                _ => factor.ToString("0.###", CultureInfo.CurrentCulture)
            };
        }
    }
}
