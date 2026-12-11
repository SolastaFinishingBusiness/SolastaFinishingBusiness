using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Behaviors;
using SolastaUnfinishedBusiness.Behaviors.Specific;
using SolastaUnfinishedBusiness.Interfaces;
using SolastaUnfinishedBusiness.Models;
using TA;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class RulesetEffectSpellPatcher
{
    [HarmonyPatch(typeof(RulesetEffectSpell), nameof(RulesetEffectSpell.ApplyEffectOnCharacter))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    // ReSharper disable once InconsistentNaming
    public static class ApplyEffectOnCharacter_Patch
    {
        //BUGFIX: prevent recurrent effects from applying on positions with spell immunity
        [UsedImplicitly]
        public static bool Prefix(
            RulesetEffectSpell __instance,
            RulesetActor targetCharacter,
            bool hasValidPosition,
            int3 targetPosition)
        {
            var spellDefinition = __instance.SpellDefinition;
            var rulesetSource = EffectHelpers.GetCharacterByGuid(__instance.SourceGuid);
            var source = GameLocationCharacter.GetFromActor(rulesetSource);
            var locationTarget = GameLocationCharacter.GetFromActor(targetCharacter);

            //PATCH: support for `IFilterRulesetEffectTargets` (Evocation wizard)
            var filters = rulesetSource.GetSubFeaturesByType<IFilterRulesetEffectTargets>();
            if (!filters.All(f => f.CanAffectTarget(__instance, source, locationTarget)))
            {
                return false;
            }

            if (!hasValidPosition ||
                !IsPositionImmuneToSpell(targetPosition, source.LocationPosition, spellDefinition.SpellLevel,
                    out var spellLevel))
            {
                return true;
            }

            targetCharacter.ImmuneToSpellLevel?.Invoke(targetCharacter, spellDefinition, spellLevel);

            return false;
        }

        //PATCH: supports CasterLevelTable with recurrent effects
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var computeAdditionalDiceBySlotDeltaMethod =
                typeof(EffectAdvancement).GetMethod("ComputeAdditionalDiceBySlotDelta");
            var myComputeAdditionalDiceBySlotDeltaMethod =
                new Func<EffectAdvancement, int, RulesetEffectSpell, int>(MyComputeAdditionalDiceBySlotDelta)
                    .Method;

            return instructions.ReplaceCalls(computeAdditionalDiceBySlotDeltaMethod,
                "RulesetEffectSpell.ApplyEffectOnCharacter",
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Call, myComputeAdditionalDiceBySlotDeltaMethod));
        }

        // internal: the lasting area tooltip shows the dice count this gives (LastingAreaRows)
        internal static int MyComputeAdditionalDiceBySlotDelta(
            EffectAdvancement effectAdvancement,
            int delta,
            RulesetEffectSpell rulesetEffectSpell)
        {
            var characterLevel = rulesetEffectSpell.caster.TryGetAttributeValue(AttributeDefinitions.CharacterLevel);

            if (characterLevel == 0 ||
                effectAdvancement.EffectIncrementMethod != EffectIncrementMethod.CasterLevelTable)
            {
                return effectAdvancement.ComputeAdditionalDiceBySlotDelta(delta);
            }

            return effectAdvancement.ComputeAdditionalDiceByCasterLevel(characterLevel);
        }
    }

    //PATCH: support for `ICustomMagicEffectBasedOnCaster` and `IModifySpellEffect` 
    [HarmonyPatch(typeof(RulesetEffectSpell), nameof(RulesetEffectSpell.EffectDescription), MethodType.Getter)]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    // ReSharper disable once InconsistentNaming
    public static class EffectDescription_Getter_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetEffectSpell __instance, ref EffectDescription __result)
        {
            // allowing to pick and/or tweak spell effect depending on some caster properties
            __result = PowerBundle.ModifySpellEffect(__result, __instance);
        }
    }

    [HarmonyPatch(typeof(RulesetEffectSpell), nameof(RulesetEffectSpell.SaveDC), MethodType.Getter)]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    // ReSharper disable once InconsistentNaming
    public static class SaveDC_Getter_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetEffectSpell __instance, ref int __result)
        {
            if (DeviceSpellSnapshot.TryRead(__instance, out _, out var dc, out _))
            {
                __result = dc;
                return;
            }

            //PATCH: allow devices have DC based on user or item summoner stats, instead of static value
            var originItem = __instance.OriginItem;

            if (originItem == null || __result >= 0)
            {
                return;
            }

            var caster = __instance.Caster;

            if (__result == EffectHelpers.BasedOnItemSummoner)
            {
                caster = EffectHelpers.GetCharacterByEffectGuid(originItem.SourceSummoningEffectGuid) ?? caster;
            }

            var classHolder = originItem.ItemDefinition.GetFirstSubFeatureOfType<ClassHolder>();

            __result = EffectHelpers.CalculateSaveDc(
                caster, __instance.spellDefinition.effectDescription, classHolder?.Class);
        }
    }

    [HarmonyPatch(typeof(RulesetEffectSpell), nameof(RulesetEffectSpell.MagicAttackBonus), MethodType.Getter)]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class MagicAttackBonus_Getter_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetEffectSpell __instance, ref int __result)
        {
            if (DeviceSpellSnapshot.TryRead(__instance, out _, out _, out var attack))
            {
                __result = attack;
                return;
            }

            //PATCH: allow devices have magic attack bonus based on user or item summoner stats, instead of static value
            var originItem = __instance.OriginItem;

            if (originItem == null || originItem.UsableDeviceDescription.magicAttackBonus >= 0)
            {
                return;
            }

            var caster = __instance.Caster;
            string className = null;

            if (__result == EffectHelpers.BasedOnItemSummoner)
            {
                caster = EffectHelpers.GetCharacterByEffectGuid(originItem.SourceSummoningEffectGuid) ?? caster;
            }

            var classHolder = originItem.ItemDefinition.GetFirstSubFeatureOfType<ClassHolder>();

            if (classHolder != null)
            {
                className = classHolder.Class.Name;
            }

            var repertoire = caster.GetClassSpellRepertoire(className);

            if (repertoire != null)
            {
                __result = repertoire.SpellAttackBonus;
            }
        }
    }

    [HarmonyPatch(typeof(RulesetEffectSpell), nameof(RulesetEffectSpell.MagicAttackTrends), MethodType.Getter)]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class MagicAttackTrends_Getter_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetEffectSpell __instance, ref List<TrendInfo> __result)
        {
            LiveDeviceTrends(__instance, ref __result);

            //PATCH: keeps the attack breakdown of a device spell equal to its cast-time attack bonus.
            // MagicAttackBonus_Getter_Patch returns the bonus stored at the cast, but the breakdown is still
            // rebuilt from the current origin item and caster, and the game returns no breakdown at all once the
            // item is gone (IL_00d2). When the live breakdown no longer adds up to the stored bonus (the scroll
            // was used up, the effect was reloaded or received from another computer, or the caster's stats
            // changed), it is replaced by one entry for the whole stored bonus, labelled with the spell.
            if (!DeviceSpellSnapshot.TryRead(__instance, out _, out _, out var attack))
            {
                return;
            }

            var total = 0;

            if (__result != null)
            {
                foreach (var trend in __result)
                {
                    total += trend.value;
                }
            }

            if (__result != null && total == attack)
            {
                return;
            }

            var spell = __instance.SpellDefinition;

            __result = [new TrendInfo(attack, FeatureSourceType.Spell, spell.Name, spell)];
        }

        private static void LiveDeviceTrends(RulesetEffectSpell __instance, ref List<TrendInfo> __result)
        {
            //PATCH: allow devices have magic attack trends based on user or item summoner stats, instead of static value
            var originItem = __instance.OriginItem;

            if (originItem == null || originItem.UsableDeviceDescription.magicAttackBonus >= 0)
            {
                return;
            }

            var caster = __instance.Caster;
            string className = null;

            if (originItem.UsableDeviceDescription.magicAttackBonus == EffectHelpers.BasedOnItemSummoner)
            {
                caster = EffectHelpers.GetCharacterByEffectGuid(originItem.SourceSummoningEffectGuid) ?? caster;
            }

            var classHolder = originItem.ItemDefinition.GetFirstSubFeatureOfType<ClassHolder>();

            if (classHolder != null)
            {
                className = classHolder.Class.Name;
            }

            var repertoire = caster.GetClassSpellRepertoire(className);

            if (repertoire != null)
            {
                __result = repertoire.MagicAttackTrends;
            }
        }
    }

    //PATCH: Multiclass: enforces cantrips to be cast at character level 
    [HarmonyPatch(typeof(RulesetEffectSpell), nameof(RulesetEffectSpell.GetClassLevel))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GetClassLevel_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetEffectSpell __instance, ref int __result, RulesetCharacter character)
        {
            if (character is not RulesetCharacterHero hero)
            {
                return;
            }

            if (__instance.SpellDefinition.SpellLevel == 0)
            {
                __result = hero.TryGetAttributeValue(AttributeDefinitions.CharacterLevel);
                return;
            }

            //PATCH: support for `IClassHoldingFeature`
            var holder = __instance.SpellDefinition.GetFirstSubFeatureOfType<ClassHolder>();

            if (holder == null)
            {
                return;
            }

            __result = hero.GetClassLevel(holder.Class);
        }
    }

    // Both vanilla methods branch around war-list bonuses when OriginItem is present. Only widen
    // that predicate: the target method has already computed the extra charges as a slot delta.
    private static IEnumerable<CodeInstruction> DeviceAdvancement(IEnumerable<CodeInstruction> instructions) =>
        instructions.ReplaceCalls(typeof(RulesetEffect).GetMethod("get_OriginItem"), "Device spell advancement",
            new CodeInstruction(OpCodes.Call, new Func<RulesetEffectSpell, bool>(DeviceSpellSnapshot.HasDeviceOrigin).Method));

    //PATCH: Exclude device spells from war-list level bonuses after losing the origin item.
    [HarmonyPatch(typeof(RulesetEffectSpell), nameof(RulesetEffectSpell.EffectLevel), MethodType.Getter)]
    internal static class DeviceEffectLevelPatch
    {
        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
            DeviceAdvancement(instructions);
    }

    //PATCH: Preserve device repertoire selection for form ability bonuses.
    [HarmonyPatch(typeof(RulesetEffectSpell), nameof(RulesetEffectSpell.GetFormAbilityBonus))]
    internal static class DeviceFormAbilityPatch
    {
        // Vanilla selects the first class repertoire on the supplied character for every device.
        // Keep the loop and its zero fallback, replacing only the origin field used as its condition.
        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var origin = AccessTools.Field(typeof(RulesetEffectSpell), "originItem");
            foreach (var instruction in instructions)
            {
                if (instruction.opcode == OpCodes.Ldfld && Equals(instruction.operand, origin))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = new Func<RulesetEffectSpell, bool>(DeviceSpellSnapshot.HasDeviceOrigin).Method;
                }

                yield return instruction;
            }
        }
    }

    //PATCH: Preserve scroll repertoire selection for source ability bonuses.
    [HarmonyPatch(typeof(RulesetEffectSpell), nameof(RulesetEffectSpell.ComputeSourceAbilityBonus))]
    internal static class ScrollSourceAbilityPatch
    {
        internal static void Postfix(RulesetEffectSpell __instance, RulesetCharacter source, ref int __result)
        {
            if (__instance.OriginItem != null || !DeviceSpellSnapshot.TryRead(__instance, out var scroll, out _, out _) ||
                !scroll)
            {
                return;
            }

            // Unlike the DC getter, vanilla visits every spell list (no auto-prepared match)
            // and uses the LAST matching ability. The original result already covers no match.
            var repertoire = source.SpellRepertoires.LastOrDefault(r =>
                r.SpellCastingFeature.SpellListDefinition.ContainsSpell(__instance.SpellDefinition));
            if (repertoire != null)
            {
                __result = AttributeDefinitions.ComputeAbilityScoreModifier(
                    source.GetAttribute(repertoire.SpellCastingAbility).CurrentValue);
            }
        }
    }

    //PATCH: enforces cantrips to be cast at character level
    [HarmonyPatch(typeof(RulesetEffectSpell), nameof(RulesetEffectSpell.ComputeTargetParameter))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ComputeTargetParameter_Patch
    {
        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            //replaces repertoire's SpellCastingLevel with character level for cantrips
            var spellCastingLevelMethod = typeof(RulesetSpellRepertoire).GetMethod("get_SpellCastingLevel");
            var spellCastingLevel =
                new Func<RulesetSpellRepertoire, RulesetEffectSpell, int>(MulticlassContext.SpellCastingLevel).Method;

            return DeviceAdvancement(instructions).ReplaceCalls(spellCastingLevelMethod, "RulesetEffectSpell.ComputeTargetParameter",
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Call, spellCastingLevel));
        }
    }

    //PATCH: fix duration determination if spell in any War List (vanilla BUGFIX)
    [HarmonyPatch(typeof(RulesetEffectSpell), MethodType.Constructor, typeof(RulesetCharacter),
        typeof(RulesetSpellRepertoire), typeof(SpellDefinition), typeof(int))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RulesetEffectSpell_Constructor1_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetEffectSpell __instance)
        {
            __instance.RemainingRounds = __instance.EffectDescription.ComputeRoundsDuration(__instance.EffectLevel);
        }
    }

    //PATCH: fix duration determination if spell in any War List (vanilla BUGFIX)
    [HarmonyPatch(typeof(RulesetEffectSpell), MethodType.Constructor,
        typeof(RulesetCharacter), typeof(SpellDefinition))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RulesetEffectSpell_Constructor2_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetEffectSpell __instance)
        {
            __instance.RemainingRounds = __instance.EffectDescription.ComputeRoundsDuration(__instance.EffectLevel);
        }
    }

    //PATCH: fix duration determination if spell in any War List (vanilla BUGFIX)
    [HarmonyPatch(typeof(RulesetEffectSpell), MethodType.Constructor,
        typeof(RulesetCharacter), typeof(RulesetInvocation), typeof(int), typeof(int))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RulesetEffectSpell_Constructor3_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetEffectSpell __instance)
        {
            __instance.RemainingRounds = __instance.EffectDescription.ComputeRoundsDuration(__instance.EffectLevel);
        }
    }

    //PATCH: correct device spell duration and store the cast-time saving throw DC and attack bonus.
    [HarmonyPatch(typeof(RulesetEffectSpell), MethodType.Constructor,
        typeof(RulesetCharacter), typeof(RulesetItemDevice), typeof(SpellDefinition), typeof(int))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RulesetEffectSpell_Constructor4_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetEffectSpell __instance, RulesetCharacter caster)
        {
            __instance.RemainingRounds = __instance.EffectDescription.ComputeRoundsDuration(__instance.EffectLevel);
            DeviceSpellSnapshot.Capture(__instance, caster);
        }
    }
}
