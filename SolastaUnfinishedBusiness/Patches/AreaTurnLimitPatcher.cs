using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;
using TA;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Patches;

// The hooks of AreaTurnLimitContext (issue #154, once per turn for area effects). Each transpiler here counts the
// call sites it rewrote and throws when the count isn't the expected one: a game update that moves a site must
// fail at load, not leave an area unlimited or, worse, limit another call.
[UsedImplicitly]
public static class AreaTurnLimitPatcher
{
    private static readonly MethodInfo ApplyEffectOnCharacterMethod =
        typeof(RulesetEffect).GetMethod(nameof(RulesetEffect.ApplyEffectOnCharacter));

    private static void Expect(string patch, string what, int found, int expected)
    {
        if (found == expected)
        {
            return;
        }

        var message = $"AreaTurnLimitPatcher.{patch}: expected {expected} {what}, found {found}";

        Main.Error(message);

        throw new InvalidOperationException(message);
    }

    private static bool LoadsInt(CodeInstruction instruction, int value)
    {
        return (instruction.opcode == OpCodes.Ldc_I4_S || instruction.opcode == OpCodes.Ldc_I4) &&
               instruction.operand is IConvertible operand && operand.ToInt32(null) == value;
    }

    // Inside Spell/Power ApplyEffectOnCharacter: the effect's form list (asked twice, for the saving throw and for
    // the application) and whether it has a saving throw are asked through the context, which narrows them while a
    // maintenance application runs and passes the effect's own values otherwise.
    private static IEnumerable<CodeInstruction> NarrowForms(IEnumerable<CodeInstruction> instructions, string patch)
    {
        var getForms = typeof(EffectDescription).GetProperty(nameof(EffectDescription.EffectForms))!.GetGetMethod();
        var getHasSave = typeof(EffectDescription).GetProperty(nameof(EffectDescription.HasSavingThrow))!
            .GetGetMethod();
        var myForms = new Func<EffectDescription, List<EffectForm>>(AreaTurnLimitContext.FormsToApply).Method;
        var myHasSave = new Func<EffectDescription, bool>(AreaTurnLimitContext.HasSavingThrow).Method;
        var code = instructions.ToList();
        var forms = 0;
        var saves = 0;

        foreach (var instruction in code)
        {
            if (instruction.Calls(getForms))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = myForms;
                forms++;
            }
            else if (instruction.Calls(getHasSave))
            {
                instruction.opcode = OpCodes.Call;
                instruction.operand = myHasSave;
                saves++;
            }
        }

        Expect(patch, "EffectForms reads", forms, 2);
        Expect(patch, "HasSavingThrow reads", saves, 1);

        return code;
    }

    [HarmonyPatch(typeof(GameLocationEnvironmentManager),
        nameof(GameLocationEnvironmentManager.ApplyEffectToCharacterList))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ApplyEffectToCharacterList_Patch
    {
        //PATCH: once per turn for area effects: the application to a creature newly inside an area goes through
        // the limit. The method applies an effect in two places, each right after testing the effect's recurrence
        // against one trigger: OnEnter (16) for a new member, OnMove (64) for a member moving inside. Only the
        // call that follows the OnEnter test is rewritten; movement inside an area stays per cell.
        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var applyOnEntry =
                new Action<RulesetEffect, RulesetActor, bool, int3>(AreaTurnLimitContext.ApplyOnEntry).Method;
            var code = instructions.ToList();
            var lastTest = 0;
            var calls = 0;
            var rewritten = 0;

            for (var i = 0; i < code.Count; i++)
            {
                // "ldc.i4.s <trigger>; and": the recurrence test that guards the next application
                if (i + 1 < code.Count && code[i + 1].opcode == OpCodes.And)
                {
                    if (LoadsInt(code[i], (int)RecurrentEffect.OnEnter))
                    {
                        lastTest = (int)RecurrentEffect.OnEnter;
                    }
                    else if (LoadsInt(code[i], (int)RecurrentEffect.OnMove))
                    {
                        lastTest = (int)RecurrentEffect.OnMove;
                    }
                }

                if (!code[i].Calls(ApplyEffectOnCharacterMethod))
                {
                    continue;
                }

                calls++;

                if (lastTest != (int)RecurrentEffect.OnEnter)
                {
                    continue;
                }

                // same stack (effect, actor, bool, position), no return value
                code[i].opcode = OpCodes.Call;
                code[i].operand = applyOnEntry;
                rewritten++;
            }

            Expect("ApplyEffectToCharacterList", "ApplyEffectOnCharacter calls", calls, 2);
            Expect("ApplyEffectToCharacterList", "entry applications", rewritten, 1);

            return code;
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.CheckRecurrentEffects))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CheckRecurrentEffects_Patch
    {
        //PATCH: once per turn for area effects: the application of each area a creature is in at its own turn
        // start or turn end goes through the limit, which also gets the trigger (the method's recurrentType).
        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var applyOnTurn = new Action<RulesetEffect, RulesetActor, bool, int3, RecurrentEffect>(
                AreaTurnLimitContext.ApplyOnTurn).Method;
            var code = instructions.ToList();
            var rewritten = 0;

            for (var i = 0; i < code.Count; i++)
            {
                if (!code[i].Calls(ApplyEffectOnCharacterMethod))
                {
                    continue;
                }

                // (effect, actor, bool, position) is on the stack; add recurrentType, then call the helper. The
                // call instruction is kept as the first of the two so any label on it stays in place.
                code[i].opcode = OpCodes.Ldarg_2;
                code[i].operand = null;
                code.Insert(i + 1, new CodeInstruction(OpCodes.Call, applyOnTurn));
                i++;
                rewritten++;
            }

            Expect("CheckRecurrentEffects", "ApplyEffectOnCharacter calls", rewritten, 1);

            return code;
        }
    }

    [HarmonyPatch(typeof(GameLocationEnvironmentManager),
        nameof(GameLocationEnvironmentManager.UpdateAffectedCharactersOfGlobalEffect))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class UpdateAffectedCharactersOfGlobalEffect_Patch
    {
        //PATCH: once per turn for area effects: remember which refresh (activation, entry, turn start, turn end)
        // is applying an area's effect to its new members, restoring the outer one when a nested refresh ends
        [UsedImplicitly]
        public static void Prefix(RecurrentEffect context, out RecurrentEffect __state)
        {
            __state = AreaTurnLimitContext.EnterUpdate(context);
        }

        [UsedImplicitly]
        public static void Finalizer(RecurrentEffect __state)
        {
            AreaTurnLimitContext.ExitUpdate(__state);
        }
    }

    [HarmonyPatch(typeof(RulesetEffectSpell), nameof(RulesetEffectSpell.ApplyEffectOnCharacter))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RulesetEffectSpell_ApplyEffectOnCharacter_Patch
    {
        //PATCH: once per turn for area effects: every application is tracked from before any other prefix runs
        // (one of them may skip the game's method) until it has ended, however it ends
        [HarmonyPriority(Priority.First)]
        [UsedImplicitly]
        public static void Prefix(RulesetEffectSpell __instance, RulesetActor targetCharacter)
        {
            AreaTurnLimitContext.PushFrame(__instance, targetCharacter);
        }

        [UsedImplicitly]
        public static void Finalizer()
        {
            AreaTurnLimitContext.PopFrame();
        }

        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            return NarrowForms(instructions, "RulesetEffectSpell.ApplyEffectOnCharacter");
        }
    }

    [HarmonyPatch(typeof(RulesetEffectPower), nameof(RulesetEffectPower.ApplyEffectOnCharacter))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RulesetEffectPower_ApplyEffectOnCharacter_Patch
    {
        //PATCH: once per turn for area effects: as for spells above
        [HarmonyPriority(Priority.First)]
        [UsedImplicitly]
        public static void Prefix(RulesetEffectPower __instance, RulesetActor targetCharacter)
        {
            AreaTurnLimitContext.PushFrame(__instance, targetCharacter);
        }

        [UsedImplicitly]
        public static void Finalizer()
        {
            AreaTurnLimitContext.PopFrame();
        }

        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            return NarrowForms(instructions, "RulesetEffectPower.ApplyEffectOnCharacter");
        }
    }

    [HarmonyPatch(typeof(RulesetEffectSpell), nameof(RulesetEffectSpell.SerializeElements))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RulesetEffectSpell_SerializeElements_Patch
    {
        //PATCH: once per turn for area effects: the allowances used in the current turn are saved with the effect,
        // after its own elements (the method calls its base first and ends with its own, so this stays last)
        [UsedImplicitly]
        public static void Postfix(RulesetEffectSpell __instance, IElementsSerializer serializer)
        {
            AreaTurnLimitContext.SerializeRecord(__instance, serializer);
        }
    }

    [HarmonyPatch(typeof(RulesetEffectPower), nameof(RulesetEffectPower.SerializeElements))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RulesetEffectPower_SerializeElements_Patch
    {
        //PATCH: once per turn for area effects: as for spells above
        [UsedImplicitly]
        public static void Postfix(RulesetEffectPower __instance, IElementsSerializer serializer)
        {
            AreaTurnLimitContext.SerializeRecord(__instance, serializer);
        }
    }

    [HarmonyPatch(typeof(WorldLocationSpecialEffectsManager),
        nameof(WorldLocationSpecialEffectsManager.ActiveEffectApplied))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ActiveEffectApplied_Patch
    {
        //PATCH: once per turn for area effects: no impact visual on a creature that only regains the area's
        // standing state; one that actually makes the roll flashes as before. This is the game's only listener of
        // RulesetEffect.Applied.
        [UsedImplicitly]
        public static bool Prefix(RulesetEffect rulesetActiveEffect, RulesetActor targetCharacter)
        {
            return !AreaTurnLimitContext.HidesImpact(rulesetActiveEffect, targetCharacter);
        }
    }

    [HarmonyPatch(typeof(GameLocationCharacter), nameof(GameLocationCharacter.StartBattleTurn))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class StartBattleTurn_Patch
    {
        //PATCH: once per turn for area effects: a turn that starts frees every allowance. A prefix, as the method
        // itself applies the areas the creature stands in; first, so that anything another prefix on this method
        // sets off already belongs to the new turn.
        [HarmonyPriority(Priority.First)]
        [UsedImplicitly]
        public static void Prefix(GameLocationCharacter __instance)
        {
            AreaTurnLimitContext.TurnStarting(__instance);
        }
    }

    [HarmonyPatch(typeof(GameLocationBattle), nameof(GameLocationBattle.IntroduceNewContender))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class IntroduceNewContender_Patch
    {
        //PATCH: once per turn for area effects: a contender that replaces another one in the middle of a turn
        // (a shape change) takes over its allowances and, if it owned the turn, the turn
        [UsedImplicitly]
        public static void Postfix(GameLocationCharacter character, GameLocationCharacter characterToReplace)
        {
            if (characterToReplace != null)
            {
                AreaTurnLimitContext.ContenderReplaced(characterToReplace, character);
            }
        }
    }

    [HarmonyPatch(typeof(GameLocationBattleManager), nameof(GameLocationBattleManager.TriggerBattleStart))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class TriggerBattleStart_Patch
    {
        //PATCH: once per turn for area effects: a new battle starts with no allowance used. The method returns at
        // once when a battle is already running, which must not clear that battle's records.
        [UsedImplicitly]
        public static void Prefix(GameLocationBattleManager __instance, out bool __state)
        {
            __state = !__instance.IsBattleInProgress;
        }

        [UsedImplicitly]
        public static void Postfix(bool __state)
        {
            if (__state)
            {
                AreaTurnLimitContext.BattleChanged();
            }
        }
    }

    [HarmonyPatch(typeof(GameLocationBattleManager), nameof(GameLocationBattleManager.TriggerBattleEnd))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class TriggerBattleEnd_Patch
    {
        //PATCH: once per turn for area effects: no record outlives its battle
        [UsedImplicitly]
        public static void Postfix(GameLocationBattleManager __instance)
        {
            if (!__instance.IsBattleInProgress)
            {
                AreaTurnLimitContext.BattleChanged();
            }
        }
    }

    [HarmonyPatch(typeof(GameLocationBattleManager), nameof(GameLocationBattleManager.AbortBattle))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class AbortBattle_Patch
    {
        //PATCH: once per turn for area effects: no record outlives its battle
        [UsedImplicitly]
        public static void Postfix()
        {
            AreaTurnLimitContext.BattleChanged();
        }
    }

    [HarmonyPatch]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class MagicEffectExecuteOnZone_Patch
    {
        // the coroutine's state machine; AccessTools.EnumeratorMoveNext isn't in the Harmony the build uses
        [UsedImplicitly]
        public static MethodBase TargetMethod()
        {
            return AccessTools.Method(
                typeof(CharacterActionMagicEffect).GetNestedTypes(BindingFlags.NonPublic)
                    .First(x => x.Name.StartsWith(
                        $"<{nameof(CharacterActionMagicEffect.MagicEffectExecuteOnZone)}>")),
                "MoveNext");
        }

        //PATCH: once per turn for area effects: keep what the cast's zone step finds for the impact cell's spell
        // immunity (and the gadgets among its targets) for the area registration that follows. The game's call is
        // kept as it is, a virtual call that reaches the spell action's override; its result only passes through
        // the context on its way to the state machine's field. The action is the state machine's local 1.
        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var isImmune = typeof(CharacterActionMagicEffect).GetMethod(
                nameof(CharacterActionMagicEffect.IsPositionAffectedBySpellImmunity),
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var capture = new Func<bool, CharacterActionMagicEffect, bool>(AreaTurnLimitContext.CaptureZone).Method;
            var code = instructions.ToList();
            var wrapped = 0;

            for (var i = 0; i < code.Count; i++)
            {
                if (!code[i].Calls(isImmune))
                {
                    continue;
                }

                code.Insert(i + 1, new CodeInstruction(OpCodes.Ldloc_1));
                code.Insert(i + 2, new CodeInstruction(OpCodes.Call, capture));
                i += 2;
                wrapped++;
            }

            Expect("MagicEffectExecuteOnZone", "IsPositionAffectedBySpellImmunity calls", wrapped, 1);

            return code;
        }
    }

    [HarmonyPatch(typeof(GameLocationEnvironmentManager),
        nameof(GameLocationEnvironmentManager.RegisterGlobalActiveEffect))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RegisterGlobalActiveEffect_Patch
    {
        //PATCH: once per turn for area effects: an area without an activation trigger (Cloudkill, Sleet Storm)
        // gives its standing state to the creatures in it when it is cast
        [UsedImplicitly]
        public static void Postfix(
            GameLocationEnvironmentManager __instance, RulesetEffect activeEffect, bool postLoad)
        {
            AreaTurnLimitContext.AfterRegistered(__instance, activeEffect, postLoad);
        }
    }
}
