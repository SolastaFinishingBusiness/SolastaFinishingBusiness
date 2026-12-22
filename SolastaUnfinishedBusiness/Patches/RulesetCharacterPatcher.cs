using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Api.LanguageExtensions;
using SolastaUnfinishedBusiness.Behaviors;
using SolastaUnfinishedBusiness.Behaviors.Specific;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.Interfaces;
using SolastaUnfinishedBusiness.Models;
using SolastaUnfinishedBusiness.Subclasses;
using SolastaUnfinishedBusiness.Validators;
using UnityEngine;
using static RuleDefinitions;
using static FeatureDefinitionAttributeModifier;
using static ActionDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.CharacterClassDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionAttributeModifiers;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionPowers;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionMagicAffinitys;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.SpellDefinitions;
using MirrorImage = SolastaUnfinishedBusiness.Behaviors.Specific.MirrorImage;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class RulesetCharacterPatcher
{
    // helper to get infusions modifiers from items
    private static void EnumerateFeaturesFromItems<T>(
        RulesetCharacter __instance,
        List<FeatureDefinition> featuresToBrowse,
        Dictionary<FeatureDefinition, FeatureOrigin> featuresOrigin) where T : class
    {
        __instance.EnumerateFeaturesToBrowse<T>(featuresToBrowse, featuresOrigin);
        if (__instance is not RulesetCharacterHero hero)
        {
            return;
        }

        foreach (var definition in hero.CharacterInventory.InventorySlotsByName
                     .Select(keyValuePair => keyValuePair.Value)
                     .Where(slot => slot.EquipedItem != null && !slot.Disabled && !slot.ConfigSlot)
                     .Select(slot => slot.EquipedItem)
                     .SelectMany(equipedItem => equipedItem.DynamicItemProperties
                         .Select(dynamicItemProperty => dynamicItemProperty.FeatureDefinition)
                         .Where(definition => definition && definition is T)))
        {
            featuresToBrowse.Add(definition);

            if (featuresOrigin.ContainsKey(definition))
            {
                continue;
            }

            featuresOrigin.Add(
                definition,
                new FeatureOrigin(
                    FeatureSourceType.CharacterFeature, definition.Name, null, definition.ParseSpecialFeatureTags()));
        }

        //PATCH: allow ISpellCastingAffinityProvider to be validated with IsCharacterValidHandler
        featuresToBrowse.RemoveAll(x =>
            !__instance.IsValid(x.GetAllSubFeaturesOfType<IsCharacterValidHandler>()));
    }

    private static void EnumerateFeatureDefinitionRegeneration(
        RulesetCharacter __instance,
        List<FeatureDefinition> featuresToBrowse,
        Dictionary<FeatureDefinition, FeatureOrigin> featuresOrigin)
    {
        __instance.EnumerateFeaturesToBrowse<FeatureDefinitionRegeneration>(featuresToBrowse, featuresOrigin);
        featuresToBrowse.RemoveAll(x =>
            !__instance.IsValid(x.GetAllSubFeaturesOfType<IsCharacterValidHandler>()));
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.RefreshSizeParams))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RefreshSizeParams_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance)
        {
            //PATCH: fix medium creatures with height 60+ inches (elves, humans and orcs mostly) being considered 1 tile taller
            var size = __instance.SizeDefinition;
            //skip for non-medium creatures, since I didn't find any non-medium creatures that have this problem
            if (size.Name != DatabaseHelper.CharacterSizeDefinitions.Medium.Name) { return; }

            __instance.SizeParams = new RulesetActor.SizeParameters
            {
                minExtent = size.MinExtent, maxExtent = size.MaxExtent
            };
        }
    }

    //PATCH: supports Prone condition to correctly interact with reach attacks
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.ComputeAttackModifier))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ComputeAttackModifier_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(
            RulesetCharacter __instance,
            RulesetCharacter defender,
            RulesetAttackMode attackMode,
            ActionModifier attackModifier,
            bool isWithin5Feet,
            bool isAllyWithin5Feet,
            bool rangedAttack,
            int defenderSustainedAttacks,
            bool defenderAlreadyAttackedByAttackerThisTurn,
            float distance)
        {
            ComputeAttackModifier(__instance, defender, attackMode, attackModifier, isWithin5Feet,
                rangedAttack, defenderSustainedAttacks, defenderAlreadyAttackedByAttackerThisTurn, distance);

            return false;
        }

        private static void ComputeAttackModifier(
            RulesetCharacter __instance,
            RulesetCharacter defender,
            RulesetAttackMode attackMode,
            ActionModifier attackModifier,
            bool isWithin5Feet,
            // bool isAllyWithin5Feet,
            bool rangedAttack,
            int defenderSustainedAttacks,
            bool defenderAlreadyAttackedByAttackerThisTurn,
            float distance)
        {
            var implementationService = ServiceRepository.GetService<IRulesetImplementationService>();

            __instance.EnumerateFeaturesToBrowse<ICombatAffinityProvider>(
                __instance.FeaturesToBrowse, __instance.FeaturesOrigin);

            foreach (var featureDefinition in __instance.FeaturesToBrowse)
            {
                var affinityProvider = featureDefinition as ICombatAffinityProvider;

                var contextParams = new RulesetImplementationDefinitions.SituationalContextParams(
                    affinityProvider!.SituationalContext,
                    __instance,
                    defender,
                    implementationService.FindSourceIdOfFeature(__instance, featureDefinition),
                    affinityProvider.RequiredCondition,
                    attackModifier.Proximity == AttackProximity.Range,
                    null);

                if (implementationService.IsSituationalContextValid(contextParams))
                {
                    affinityProvider.ComputeAttackModifier(__instance, defender, attackMode, attackModifier,
                        __instance.FeaturesOrigin[featureDefinition], 0, distance);
                }
            }

            foreach (var rulesetCondition in __instance.ConditionsByCategory
                         .SelectMany(x => x.Value)
                         .Where(x => x.ConditionDefinition.UsesBardicInspirationDie()))
            {
                foreach (var feature in rulesetCondition.ConditionDefinition.Features)
                {
                    if (feature is ICombatAffinityProvider affinityProvider)
                    {
                        affinityProvider.ComputeAttackModifier(__instance, defender, attackMode, attackModifier,
                            __instance.FeaturesOrigin[feature], rulesetCondition.BardicInspirationRoll, distance);
                    }
                }
            }

            defender.EnumerateFeaturesToBrowse<ICombatAffinityProvider>(
                __instance.FeaturesToBrowse, __instance.FeaturesOrigin);

            foreach (var featureDefinition in __instance.FeaturesToBrowse)
            {
                var affinityProvider = featureDefinition as ICombatAffinityProvider;

                // BEGIN PATCH: replace rangedAttack with !isWithin5Feet
                if (!((affinityProvider!.SituationalContext == SituationalContext.AttackerAwayFromTarget) &
                      !isWithin5Feet) &&
                    affinityProvider.SituationalContext == SituationalContext.AttackerAwayFromTarget)
                {
                    continue;
                }

                var contextParams = new RulesetImplementationDefinitions.SituationalContextParams(
                    affinityProvider.SituationalContext, __instance, defender,
                    implementationService.FindSourceIdOfFeature(__instance, featureDefinition),
                    affinityProvider.RequiredCondition, rangedAttack, null);

                if (implementationService.IsSituationalContextValid(contextParams) ||
                    (affinityProvider.SituationalContext == SituationalContext.AttackerNextToTarget) &
                    isWithin5Feet)
                {
                    affinityProvider.ComputeDefenseModifier(defender, __instance, defenderSustainedAttacks,
                        defenderAlreadyAttackedByAttackerThisTurn, attackModifier,
                        __instance.FeaturesOrigin[featureDefinition], distance);
                }
            }

            foreach (var affinity in defender.GetSubFeaturesByType<CombatAffinityOnMyAttacker>()
                         .Select(x => x.Affinity))
            {
                var contextParams = new RulesetImplementationDefinitions.SituationalContextParams(
                    affinity!.SituationalContext,
                    __instance,
                    defender,
                    implementationService.FindSourceIdOfFeature(defender, affinity),
                    affinity.RequiredCondition,
                    attackModifier.Proximity == AttackProximity.Range,
                    null);

                if (!implementationService.IsSituationalContextValid(contextParams)) { continue; }

                var origin = new FeatureOrigin(FeatureSourceType.CharacterFeature, affinity.name, affinity,
                    affinity.ParseSpecialFeatureTags());
                affinity.ComputeAttackModifier(__instance, defender, attackMode, attackModifier,
                    origin, 0, distance);
            }

            var flag = attackModifier.AttacktoHitTrends.Any(attackToHitTrend =>
                attackToHitTrend.sourceType == FeatureSourceType.Difficulty);

            if (flag)
            {
                return;
            }

            var gameSettingsService = ServiceRepository.GetService<IGameSettingsService>();

            if (gameSettingsService != null &&
                gameSettingsService.AttackRollAllyModifier != 0 &&
                __instance.Side == Side.Ally)
            {
                attackModifier.AttackRollModifier += gameSettingsService.AttackRollAllyModifier;
                attackModifier.AttacktoHitTrends.Add(
                    new TrendInfo(gameSettingsService.AttackRollAllyModifier, FeatureSourceType.Difficulty,
                        string.Empty, null));
            }
            else
            {
                if (gameSettingsService == null ||
                    gameSettingsService.AttackRollEnemyModifier == 0 ||
                    __instance.Side != Side.Enemy)
                {
                    return;
                }

                attackModifier.AttackRollModifier += gameSettingsService.AttackRollEnemyModifier;
                attackModifier.AttacktoHitTrends.Add(
                    new TrendInfo(gameSettingsService.AttackRollEnemyModifier, FeatureSourceType.Difficulty,
                        string.Empty, null));
            }
        }
    }

    //PATCH: supports `EnableFighterIndomitableSaving2024`
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.UseIndomitableResistance))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class UseIndomitableResistance_Patch
    {
        [UsedImplicitly]
        public static void Prefix(RulesetCharacter __instance)
        {
            if (!Main.Settings.EnableFighterIndomitableSaving2024)
            {
                return;
            }

            __instance.InflictCondition(
                Tabletop2024Context.ConditionIndomitableSaving.Name,
                DurationType.Round,
                1,
                TurnOccurenceType.StartOfTurn,
                AttributeDefinitions.TagEffect,
                __instance.Guid,
                __instance.CurrentFaction.Name,
                1,
                Tabletop2024Context.ConditionIndomitableSaving.Name,
                0,
                0,
                0);
        }
    }

    //PATCH: can only cast counter spell if self can perceive caster when lighting rules are enabled
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.CanCastCounterSpell))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CanCastCounterSpell_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance, ref bool __result)
        {
            if (!__result || !Main.Settings.UseOfficialLightingObscurementAndVisionRules)
            {
                return;
            }

            var glc = GameLocationCharacter.GetFromActor(__instance);

            __result = glc.CanPerceiveTarget(GameLocationBattleManagerPatcher.HandleSpellCast_Patch.Caster);
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.IsWieldingMonkWeapon))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class IsWieldingMonkWeapon_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance, ref bool __result)
        {
            //PATCH: count wild-shaped heroes with monk classes as wielding monk weapons
            if (__instance is not RulesetCharacterMonster ||
                __instance.OriginalFormCharacter is not RulesetCharacterHero hero)
            {
                return;
            }

            __result = hero.GetClassLevel(Monk) > 0;
        }
    }

    //BUGFIX: Charmed by Hypnotic Pattern isn't marking isIncapacitated as true as it parent is charmed
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.RefreshConditionFlags))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RefreshConditionFlags_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance)
        {
            if (!__instance.IsIncapacitated && __instance.HasConditionOfCategoryAndType(
                    AttributeDefinitions.TagEffect,
                    DatabaseHelper.ConditionDefinitions.ConditionCharmedByHypnoticPattern.Name))
            {
                __instance.isIncapacitated = true;
            }
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.FindFirstRetargetableEffect))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class FindFirstRetargetableEffect_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance, ref RulesetEffect __result)
        {
            //PATCH: allow effects retarget even if they have conditions applied to self
            if (__result != null)
            {
                return;
            }

            var effects = __instance.EnumerateActiveEffectsActivatedByMe();
            foreach (var effect in effects)
            {
                if (!effect.EffectDescription.RetargetAfterDeath)
                {
                    continue;
                }

                if (!effect.SourceDefinition.HasSubFeatureOfType<ForceRetargetAvailability>())
                {
                    continue;
                }

                __result = effect;
                return;
            }
        }
    }

#if false
    //BUGFIX: ensure that we always get a proper encounter id on overriding faction scenarios
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.OnConditionAdded))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnConditionAdded_Patch
    {
        //ClericCombatDecisions
        //FighterCombatDecisions
        //PaladinCombatDecisions
        //RogueCombatDecisions
        // CasterCombatDecisions
        // OffensiveCasterCombatDecisions
        // DefaultMeleeWithBackupRangeDecisions
        // DefaultRangeWithBackupMeleeDecisions
        // DefaultSupportCasterWithBackupAttacksDecisions
        public static void Prefix(RulesetCharacter __instance, RulesetCondition activeCondition)
        {
            if (!activeCondition.ConditionDefinition.IsOverridingFaction(activeCondition.SourceFactionName, out _))
            {
                return;
            }

            var rulesetCaster = EffectHelpers.GetCharacterByGuid(activeCondition.SourceGuid);
            var caster = GameLocationCharacter.GetFromActor(rulesetCaster);
            var character = GameLocationCharacter.GetFromActor(__instance);

            if (character.BehaviourPackage == null)
            {
                var package = DefaultMeleeWithBackupRangeDecisions;

                switch (__instance)
                {
                    case RulesetCharacterHero rulesetHero when rulesetHero.ClassesHistory.Contains(Cleric):
                        package = ClericCombatDecisions;
                        break;
                    case RulesetCharacterHero rulesetHero when rulesetHero.ClassesHistory.Contains(Fighter):
                        package = FighterCombatDecisions;
                        break;
                    case RulesetCharacterHero rulesetHero when rulesetHero.ClassesHistory.Contains(Paladin):
                        package = PaladinCombatDecisions;
                        break;
                    case RulesetCharacterHero rulesetHero when rulesetHero.ClassesHistory.Contains(Rogue):
                        package = RogueCombatDecisions;
                        break;
                    case RulesetCharacterHero rulesetHero when rulesetHero.ClassesHistory.Contains(Druid):
                        package = CasterCombatDecisions;
                        break;
                    case RulesetCharacterHero rulesetHero:
                    {
                        if (rulesetHero.ClassesHistory.Contains(InventorClass.Class) ||
                            rulesetHero.ClassesHistory.Contains(Bard) ||
                            rulesetHero.ClassesHistory.Contains(Sorcerer) ||
                            rulesetHero.ClassesHistory.Contains(Warlock) ||
                            rulesetHero.ClassesHistory.Contains(Wizard))
                        {
                            package = OffensiveCasterCombatDecisions;
                        }

                        break;
                    }
                    case RulesetCharacterMonster rulesetMonster:
                    {
                        if (rulesetMonster.MonsterDefinition.Features.Any(x => x is FeatureDefinitionCastSpell))
                        {
                            package = DefaultSupportCasterWithBackupAttacksDecisions;
                        }

                        if (rulesetMonster.MonsterDefinition.AttackIterations.Any(x =>
                                x.MonsterAttackDefinition.Proximity == AttackProximity.Range))
                        {
                            package = DefaultRangeWithBackupMeleeDecisions;
                        }

                        break;
                    }
                }

                character.BehaviourPackage = new GameLocationBehaviourPackage
                {
                    BattleStartBehavior =
                        GameLocationBehaviourPackage.BattleStartBehaviorType.RaisesAlarm,
                    DecisionPackageDefinition = package,
                    EncounterId = caster.BehaviourPackage?.EncounterId ?? 0
                };
            }

            character.BehaviourPackage.EncounterId = caster.BehaviourPackage?.EncounterId ?? 0;
        }
    }
#endif

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.OnConditionRemoved))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnConditionRemoved_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance, RulesetCondition activeCondition)
        {
            ProcessConditionsMatchingInterruptionSourceRageStop(__instance, activeCondition);

            //PATCH: support 'EnableCharactersOnFireToEmitLight'
            RulesContext.RemoveLightSourceIfNeeded(__instance, activeCondition);

            //PATCH: a creature no longer blinded rolls again the close-range Perception checks it failed
            PerceptionContext.OnConditionRemoved(__instance, activeCondition);

            //PATCH: notifies custom condition features that condition is removed 
            var definition = activeCondition.ConditionDefinition;

            definition.GetAllSubFeaturesOfType<IOnConditionAddedOrRemoved>()
                .Do(c => c.OnConditionRemoved(__instance, activeCondition));

            definition.Features
                .SelectMany(f => f.GetAllSubFeaturesOfType<IOnConditionAddedOrRemoved>())
                .Do(c => c.OnConditionRemoved(__instance, activeCondition));

            //PATCH: a condition that lengthened the grapple range (the Path of the Beast tail) can
            // leave a held creature out of range when it ends; the hold then ends too. The game calls this after
            // taking the condition off the list (RulesetActor.RemoveConditionOfCategory), so the range is already
            // the new one.
            GrappleContext.ValidateGrapple(__instance);
        }

        // ReSharper disable once SuggestBaseTypeForParameter
        private static void ProcessConditionsMatchingInterruptionSourceRageStop(
            RulesetCharacter sourceCharacter,
            RulesetCondition activeCondition)
        {
            if (!activeCondition.ConditionDefinition.IsSubtypeOf(ConditionRaging))
            {
                return;
            }

            var characterService = ServiceRepository.GetService<IGameLocationCharacterService>();

            List<RulesetCharacter> allCharacters = [];
            if (characterService != null)
            {
                allCharacters.AddRange(characterService.AllValidEntities
                    .Select(x => x.RulesetActor)
                    .OfType<RulesetCharacter>());
            }
            else
            {
                var party = ServiceRepository.GetService<IGameService>().Game.GameCampaign.Party;

                allCharacters.AddRange(party.CharactersList
                    .Select(x => x.RulesetCharacter));

                //Not sure if we need to check guests - most likely these things are hero-only
                allCharacters.AddRange(party.GuestCharactersList
                    .Select(x => x.RulesetCharacter));
            }

            foreach (var targetRulesetCharacter in allCharacters)
            {
                // need ToArray to avoid enumerator issues with RemoveCondition
                foreach (var rulesetCondition in targetRulesetCharacter.ConditionsByCategory
                             .SelectMany(x => x.Value)
                             .Where(x =>
                                 x.ConditionDefinition.SpecialInterruptions.Contains(
                                     (ConditionInterruption)ExtraConditionInterruption.SourceRageStop) &&
                                 x.SourceGuid == sourceCharacter.Guid)
                             .ToArray())
                {
                    targetRulesetCharacter.RemoveCondition(rulesetCondition);

                    if (targetRulesetCharacter.Guid != rulesetCondition.SourceGuid)
                    {
                        continue;
                    }

                    foreach (var effect in targetRulesetCharacter.PowersUsedByMe
                                 .Where(x => x.Name == rulesetCondition.EffectDefinitionName)
                                 .ToArray())
                    {
                        targetRulesetCharacter.TerminatePower(effect);
                    }
                }
            }
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.GetMaxUsesOfPower))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GetMaxUsesOfPower_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance, ref int __result, RulesetUsablePower usablePower)
        {
            //PATCH: Channel Divinity's maximum follows the current options, per pool (#68)
            Tabletop2024Context.ModifyChannelDivinityUses(__instance, usablePower, ref __result, false);

            __result += __instance.GetSubFeaturesByType<IModifyPowerPoolAmount>()
                .Where(m => m.PowerPool == usablePower.PowerDefinition)
                .Sum(m => m.PoolChangeAmount(__instance));
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.SerializeElements))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SerializeElements_Patch
    {
        // Handed to the game's two subscription loops when writing: they then have nothing to subscribe to. Never added
        // to: a foreach only reads them.
        private static readonly List<RulesetEffectSpell> NoSpells = [];
        private static readonly List<RulesetEffectPower> NoPowers = [];

        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance, IElementsSerializer serializer)
        {
            //PATCH: allow marking  some powers to read their uses attribute on load even if uses determination is not AbilityBonusPlusFixed
            //used for BG3 mode toggle in Abjuration wizard's Arcane Ward
            ForceUsesAttributeDeserialization.Process(__instance, serializer);

            // development builds only: lets a test read how many "effect ended" handlers each active effect has
            if (serializer.Mode == Serializer.SerializationMode.Write)
            {
                ObjectIdDiagnosticsContext.RecordEffectHandlers(__instance);
            }
        }

        //PATCH: writing a save no longer adds "effect ended" handlers (object-ID desyncs, cause 1)
        // The game ends this method with one loop per list that adds ActiveSpellTerminatedSelf or
        // ActivePowerTerminatedSelf to every active effect. It's meant for loading, where the effects are new objects
        // with no handlers, but it sits outside the method's Mode checks, so it also runs on every write. Nothing removes
        // the extras: an effect that ends runs its handler 1 + (saves since it started) times, and each run calls
        // RefreshAll. A quick save writes on one computer only, so that computer then refreshes the hero more often and,
        // through the light condition, uses more object IDs than the others.
        // Effects that start in play subscribe in AddActiveSpell/AddActivePower, and reading is unchanged, so every effect
        // still has exactly one handler. Saves hold no handlers, so their contents don't change.
        // Only the two list reads change, so the rest of the method (and any other patch on it) stays as it is. If the
        // game's code doesn't look as expected nothing is changed: the old behaviour stays, and the log says so.
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var spellsGetter =
                AccessTools.PropertyGetter(typeof(RulesetCharacter), nameof(RulesetCharacter.SpellsCastByMe));
            var powersGetter =
                AccessTools.PropertyGetter(typeof(RulesetCharacter), nameof(RulesetCharacter.PowersUsedByMe));
            var spellHandler = AccessTools.Method(typeof(RulesetCharacter), "ActiveSpellTerminatedSelf");
            var powerHandler = AccessTools.Method(typeof(RulesetCharacter), "ActivePowerTerminatedSelf");
            var spellRead = code.FindIndex(x => x.Calls(spellsGetter));
            var powerRead = code.FindIndex(x => x.Calls(powersGetter));
            var spellLoop = code.FindIndex(x => x.opcode == OpCodes.Ldftn && Equals(x.operand, spellHandler));
            var powerLoop = code.FindIndex(x => x.opcode == OpCodes.Ldftn && Equals(x.operand, powerHandler));

            // each list is read through its property exactly once, right before its own loop
            var expected =
                spellRead >= 0 && code.Count(x => x.Calls(spellsGetter)) == 1 &&
                powerRead >= 0 && code.Count(x => x.Calls(powersGetter)) == 1 &&
                spellRead < spellLoop && spellLoop < powerRead && powerRead < powerLoop &&
                // nothing jumps to these reads, so nothing can skip the argument inserted before them
                code[spellRead].labels.Count == 0 && code[spellRead].blocks.Count == 0 &&
                code[powerRead].labels.Count == 0 && code[powerRead].blocks.Count == 0;

            if (!expected)
            {
                ObjectIdDiagnosticsContext.SaveHandlerPatchResult(false,
                    $"unexpected code: reads {spellRead}, {powerRead}; loops {spellLoop}, {powerLoop}");

                return code;
            }

            var spellsToSubscribe = new Func<RulesetCharacter, IElementsSerializer, List<RulesetEffectSpell>>(
                SpellsToSubscribe).Method;
            var powersToSubscribe = new Func<RulesetCharacter, IElementsSerializer, List<RulesetEffectPower>>(
                PowersToSubscribe).Method;

            // later index first, so the earlier one stays valid. The character is already on the stack.
            code[powerRead] = new CodeInstruction(OpCodes.Call, powersToSubscribe);
            code.Insert(powerRead, new CodeInstruction(OpCodes.Ldarg_1));
            code[spellRead] = new CodeInstruction(OpCodes.Call, spellsToSubscribe);
            code.Insert(spellRead, new CodeInstruction(OpCodes.Ldarg_1));

            ObjectIdDiagnosticsContext.SaveHandlerPatchResult(true, "applied");

            return code;
        }

        private static List<RulesetEffectSpell> SpellsToSubscribe(
            RulesetCharacter character, IElementsSerializer serializer)
        {
            return serializer.Mode == Serializer.SerializationMode.Write ? NoSpells : character.SpellsCastByMe;
        }

        private static List<RulesetEffectPower> PowersToSubscribe(
            RulesetCharacter character, IElementsSerializer serializer)
        {
            return serializer.Mode == Serializer.SerializationMode.Write ? NoPowers : character.PowersUsedByMe;
        }
    }

    //PATCH: correctly syncs powers used during WS back to original hero
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.SetupFromSubstituteCharacter))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SetupFromSubstituteCharacter_Patch
    {
        [UsedImplicitly]
        public static void Prefix(RulesetCharacter __instance, RulesetActor substituteActor)
        {
            if (substituteActor is not RulesetCharacterMonster monster)
            {
                return;
            }

            foreach (var usablePower in monster.UsablePowers)
            {
                var heroUsablePower =
                    __instance.UsablePowers.FirstOrDefault(x => x.PowerDefinition == usablePower.PowerDefinition);

                if (heroUsablePower != null)
                {
                    heroUsablePower.remainingUses = usablePower.remainingUses;
                }
            }

            //PATCH: the spell points pool comes back from the form at 0 or above
            SpellPointsContext.CopyPoolBetweenForms(monster, __instance);
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.GetAbilityScoreOfPower))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GetAbilityScoreOfPower_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance,
            ref string __result,
            FeatureDefinitionPower featureDefinitionPower)
        {
            //PATCH: allow powers have magic attack bonus based on spell attack
            if (featureDefinitionPower.AttackHitComputation !=
                (PowerAttackHitComputation)ExtraPowerAttackHitComputation.SpellAttack)
            {
                return;
            }

            var user = __instance;

            // __instance is required by Artillerist which has powers tied to caster
            var summoner = user.GetMySummoner();

            if (summoner != null)
            {
                user = summoner.RulesetCharacter;
            }

            var repertoire = user.GetClassSpellRepertoire(user.FindClassHoldingFeature(featureDefinitionPower));

            if (repertoire == null)
            {
                return;
            }

            __result = repertoire.SpellCastingAbility;
        }
    }

    //PATCH: spells a Wizard can cast free at their own level count as usable without a slot left
    [HarmonyPatch(typeof(RulesetCharacter), "EnumerateUsableSpells")]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class EnumerateUsableSpells_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance)
        {
            SpellPointsContext.AddFreeCastSpells(__instance, __instance.UsableSpells);

            //PATCH: a hero's spell that no spell list can pay for is not usable (a list that can't upcast, with a
            // use left only above the spell's level), so no reaction prompt opens for it
            if (__instance is RulesetCharacterHero hero)
            {
                ReactionChoiceContext.RemoveUnpayable(hero, __instance.UsableSpells);

                //PATCH: a spell only a Sorcerer's made slot above the list's highest level can pay for is usable too
                // (the game's scan stops at the list's highest level, IL_021b-0267), so reactions such as Shield or
                // Counterspell are offered with only that slot left
                ReactionChoiceContext.AddMadeSlotSpells(hero, __instance.UsableSpells);
            }
        }
    }

    //PATCH: a revive spell's remaining uses are the casts the hero can pay for, one after another
    // The game adds up the slots left at every level from the spell's up to the list's highest (IL_0031-0066), so a
    // multiclass caster's single pact slot counts once at each level it is mirrored at, a made slot above the
    // highest level isn't counted, and the points pool counts as one use per level. The sum (before the material
    // component cap at IL_0164-0167) is replaced by SpellPointsContext.CountPayableCasts. While the game decides
    // whether a dead hero is past saving (HasDeadCriticalCharacter, which counts each revive option's uses as it
    // assigns them, IL_0247-028e), the casts already assigned to the caster's other revive spells are taken off
    // first, so two revive spells can't both count on the same last slot.
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.ComputeReviveOptionRemainingUses))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ComputeReviveOptionRemainingUses_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var codes = instructions.ToList();
            var min = typeof(Mathf).GetMethod(nameof(Mathf.Min), [typeof(int), typeof(int)]);
            var payable = new Func<int, RulesetCharacter, SpellDefinition, int>(PayableReviveCasts).Method;

            // the spell branch ends with ldloc.3 (the slot sum), ldloc.s V_4 (the component cap), Mathf.Min
            for (var i = 2; i < codes.Count; i++)
            {
                if (!codes[i].Calls(min) || codes[i - 2].opcode != OpCodes.Ldloc_3)
                {
                    continue;
                }

                codes.InsertRange(i - 1, [
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldloc_0), // the revive option's spell
                    new CodeInstruction(OpCodes.Call, payable)
                ]);

                return codes;
            }

            Main.Error("Harmony patch RulesetCharacter.ComputeReviveOptionRemainingUses: slot sum not found");

            return codes;
        }

        private static int PayableReviveCasts(int slotSum, RulesetCharacter caster, SpellDefinition spell)
        {
            if (caster is not RulesetCharacterHero hero || !spell)
            {
                return slotSum;
            }

            var earlierCasts = new List<SpellDefinition>();

            if (HasDeadCriticalCharacter_Patch.Running &&
                ServiceRepository.GetService<IGameLocationCharacterService>() is GameLocationCharacterManager manager)
            {
                foreach (var option in caster.ReviveOptionsCache)
                {
                    if (option.device == null && option.magicEffect is SpellDefinition other && other != spell &&
                        manager.usedReviveOptionsCache.TryGetValue(option, out var used))
                    {
                        earlierCasts.AddRange(Enumerable.Repeat(other, used));
                    }
                }
            }

            return SpellPointsContext.CountPayableCasts(hero, spell, earlierCasts);
        }
    }

    [HarmonyPatch(typeof(GameLocationCharacterManager), nameof(GameLocationCharacterManager.HasDeadCriticalCharacter))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class HasDeadCriticalCharacter_Patch
    {
        // set while the game counts revive uses for its "past saving" check (see ComputeReviveOptionRemainingUses_Patch)
        internal static bool Running { get; private set; }

        [UsedImplicitly]
        public static void Prefix()
        {
            Running = true;
        }

        [UsedImplicitly]
        public static void Finalizer()
        {
            Running = false;
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.GetLowestSlotLevelAndRepertoireToCastSpell))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GetLowestSlotLevelAndRepertoireToCastSpell_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance,
            SpellDefinition spellDefinitionToCast,
            ref int __result,
            ref RulesetSpellRepertoire matchingRepertoire)
        {
            //PATCH: a spell a Wizard can cast free at its own level is cast at that level through the list that
            // makes it free. The game looks for the lowest level with a slot left (IL_00f4-012e) and keeps the
            // first list that has one, so it can find no slot, only a higher one, or a slot of the spell's own
            // level in an earlier list (a Sorcerer / Wizard with the spell in both): in each case the free cast
            // is the answer. This method picks the list by itself; a list a caller chose is never passed in.
            if (spellDefinitionToCast.spellLevel > 0)
            {
                var freeCastList = SpellPointsContext.GetFreeCastList(__instance, spellDefinitionToCast);

                if (freeCastList != null)
                {
                    matchingRepertoire = freeCastList;
                    __result = spellDefinitionToCast.SpellLevel;

                    return;
                }

                //PATCH: a spell the game found no slot for (it scans up to each list's highest level) is paid by a
                // Sorcerer's made slot above that level when there is one: the first list in the hero's order with
                // the spell ready and a legal level. Without it Counterspell's check reads level 0
                // (HandleSpellCast IL_0830-0839) and a reaction spell's effect is built at level 0.
                if ((__result <= 0 || matchingRepertoire == null) && __instance.GetOriginalHero() is { } hero)
                {
                    foreach (var repertoire in hero.SpellRepertoires)
                    {
                        if (!SharedSpellsContext.CountsMadeSlots(hero, repertoire) ||
                            !ReactionChoiceContext.TryLowestLegalLevel(
                                hero, repertoire, spellDefinitionToCast, out var slotLevel))
                        {
                            continue;
                        }

                        matchingRepertoire = repertoire;
                        __result = slotLevel;

                        break;
                    }
                }

                return;
            }

            //PATCH: game doesn't consider cantrips gained from BonusCantrips feature
            //because of __instance issue Inventor can't use Light cantrip from quick-cast button on UI
            //__instance patch tries to find requested cantrip in repertoire's ExtraSpellsByTag
            if (spellDefinitionToCast.spellLevel != 0 || matchingRepertoire != null)
            {
                return;
            }

            foreach (var repertoire in __instance.SpellRepertoires
                         .Where(repertoire => repertoire.ExtraSpellsByTag
                             .Any(x => x.Value.Contains(spellDefinitionToCast))))
            {
                matchingRepertoire = repertoire;
                __result = 0;

                break;
            }
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.IsComponentSomaticValid))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class IsComponentSomaticValid_Patch
    {
        [UsedImplicitly]
        public static void Postfix(
            RulesetCharacter __instance, ref bool __result, SpellDefinition spellDefinition, ref string failure)
        {
            //PATCH: Validates if casters have the other hand free if grappling
            GrappleContext.ValidateIfCastingValid(__instance,
                spellDefinition, ref __result, ref failure, GrappleContext.SpellValidationType.Somatic);

#if false
            //PATCH: Allows valid Somatic component if specific material component is held in main hand or off-hand slots
            // allows casting somatic spells with full hands if one of the hands holds material component for the spell
            ValidateIfMaterialInHand(__instance, spellDefinition, ref __result, ref failure);
#endif

            //PATCH: Allows valid Somatic component if Inventor has infused item in main hand or off-hand slots
            // allows casting somatic spells with full hands if one of the hands holds item infused by the caster
            ValidateIfInfusedInHand(__instance, ref __result, ref failure);
        }

#if false
        //TODO: move to separate file
        private static void ValidateIfMaterialInHand(
            RulesetCharacter caster, SpellDefinition spellDefinition, ref bool result, ref string failure)
        {
            if (result || spellDefinition.MaterialComponentType != MaterialComponentType.Specific)
            {
                return;
            }

            var materialTag = spellDefinition.SpecificMaterialComponentTag;
            var mainHand = caster.GetMainWeapon();
            var offHand = caster.GetOffhandWeapon();
            var tagsMap = new Dictionary<string, TagsDefinitions.Criticity>();

            mainHand?.FillTags(tagsMap, caster, true);
            offHand?.FillTags(tagsMap, caster, true);

            if (!tagsMap.ContainsKey(materialTag))
            {
                return;
            }

            result = true;
            failure = string.Empty;
        }
#endif

        //TODO: move to separate file
        private static void ValidateIfInfusedInHand(
            RulesetCharacter caster, ref bool result, ref string failure)
        {
            if (result)
            {
                return;
            }

            var mainHand = caster.GetMainWeapon();
            var offHand = caster.GetOffhandWeapon();

            if (!caster.HoldsMyInfusion(mainHand) && !caster.HoldsMyInfusion(offHand))
            {
                return;
            }

            result = true;
            failure = string.Empty;
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.IsComponentMaterialValid))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class IsComponentMaterialValid_Patch
    {
        [UsedImplicitly]
        public static void Postfix(
            RulesetCharacter __instance,
            ref bool __result,
            SpellDefinition spellDefinition,
            ref string failure)
        {
            //PATCH: Allow spells to satisfy material components by using stack of equal or greater value
            StackedMaterialComponent.IsComponentMaterialValid(__instance, spellDefinition, ref failure, ref __result);

            //PATCH: Validates if casters have the other hand free if grappling
            GrappleContext.ValidateIfCastingValid(
                __instance, spellDefinition, ref __result, ref failure, GrappleContext.SpellValidationType.Material);

            //PATCH: Allows spells to satisfy specific material components by actual active tags on an item that are not directly defined in ItemDefinition (like "Melee")
            //Used mostly for melee cantrips requiring melee weapon to cast
            ValidateSpecificComponentsByTags(__instance, spellDefinition, ref __result, ref failure);

            //PATCH: Allows spells to satisfy mundane material components if Inventor has infused item equipped
            //Used mostly for melee cantrips requiring melee weapon to cast
            ValidateInfusedFocus(__instance, spellDefinition, ref __result, ref failure);
        }

        //TODO: move to separate file
        private static void ValidateSpecificComponentsByTags(
            RulesetCharacter caster,
            SpellDefinition spell,
            ref bool result,
            ref string failure)
        {
            if (spell.MaterialComponentType != MaterialComponentType.Specific) { return; }

            var onlyCurrentlyEquipped = false;
            var materialTag = spell.SpecificMaterialComponentTag;
            var requiredCost = spell.SpecificMaterialComponentCostGp;

            if (materialTag == TagsDefinitions.WeaponTagMelee)
            {
                onlyCurrentlyEquipped = true;
                result = false;
                failure = Gui.Format(SpellAndPowersDefinitions.FailureFlagMaterialComponentMissingSpecific,
                    Gui.FormatTag(materialTag), Gui.FormatCostGp(requiredCost));
            }

            if (result) { return; }

            var items = new List<RulesetItem>();
            caster.CharacterInventory.EnumerateAllItems(items, !onlyCurrentlyEquipped, onlyCurrentlyEquipped);

            var tagsMap = new Dictionary<string, TagsDefinitions.Criticity>();

            foreach (var rulesetItem in items)
            {
                tagsMap.Clear();
                rulesetItem.FillTags(tagsMap, caster, true);

                var itemItemDefinition = rulesetItem.ItemDefinition;
                var costInGold = EquipmentDefinitions.GetApproximateCostInGold(itemItemDefinition.Costs);

                if (!tagsMap.ContainsKey(materialTag) || costInGold < requiredCost)
                {
                    continue;
                }

                result = true;
                failure = string.Empty;
            }
        }

        //TODO: move to separate file
        private static void ValidateInfusedFocus(
            RulesetCharacter caster,
            SpellDefinition spell,
            ref bool result,
            ref string failure)
        {
            if (result || spell.MaterialComponentType != MaterialComponentType.Mundane)
            {
                return;
            }

            var items = new List<RulesetItem>();

            caster.CharacterInventory.EnumerateAllItems(items);

            if (!items.Any(caster.HoldsMyInfusion))
            {
                return;
            }

            result = true;
            failure = string.Empty;
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.SpendSpellMaterialComponentAsNeeded))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SpendSpellMaterialComponentAsNeeded_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(RulesetCharacter __instance, RulesetEffectSpell activeSpell)
        {
            //PATCH: Modify original code to spend enough of a stack to meet component cost
            return StackedMaterialComponent.SpendSpellMaterialComponentAsNeeded(__instance, activeSpell);
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.IsValidReadyCantrip))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class IsValidReadyCantrip_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance, ref bool __result,
            SpellDefinition cantrip)
        {
            //PATCH: Modifies validity of ready cantrip action to include attack cantrips even if they don't have damage forms
            //makes melee cantrips valid for ready action
            if (__result)
            {
                return;
            }

            var effect = PowerBundle.ModifySpellEffect(cantrip, __instance);
            var hasDamage = effect.HasFormOfType(EffectForm.EffectFormType.Damage);
            var hasAttack = cantrip.HasSubFeatureOfType<AttackAfterMagicEffect>();
            var notGadgets = effect.TargetFilteringMethod != TargetFilteringMethod.GadgetOnly;
            var componentsValid = __instance.AreSpellComponentsValid(cantrip);

            __result = (hasDamage || hasAttack) && notGadgets && componentsValid;
        }
    }


    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.IsSubjectToAttackOfOpportunity))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class IsSubjectToAttackOfOpportunity_Patch
    {
        // ReSharper disable once RedundantAssignment
        [UsedImplicitly]
        public static void Postfix(
            RulesetCharacter __instance, ref bool __result, RulesetCharacter attacker, float distance)
        {
            //PATCH: allows custom exceptions for attack of opportunity triggering
            //Mostly for Sentinel feat
            __result = AttacksOfOpportunity.IsSubjectToAttackOfOpportunity(__instance, attacker, __result, distance);
            
            //PATCH: Swashbuckler Panache prevents AoO against allies
            if (__result && attacker.TryGetConditionOfCategoryAndType(
                AttributeDefinitions.TagEffect,
                "ConditionRoguishSwashbucklerPanache",
                out var panacheCondition))
            {
                var source = EffectHelpers.GetCharacterByGuid(panacheCondition.SourceGuid);
                if (source != null && __instance != source && __instance.Side == source.Side)
                {
                    __result = false;
                }
            }
        }
    }

    //PATCH: ensures that the wildshape heroes or heroes under rage cannot cast any spells (Multiclass)
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.CanCastSpells))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CanCastSpells_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance, ref bool __result)
        {
            // wildshape
            if (__instance.OriginalFormCharacter is RulesetCharacterHero hero && hero != __instance &&
                hero.classesAndLevels.TryGetValue(Druid, out var level) &&
                level < 18)
            {
                __result = false;
            }

            // raging
            if (__instance.HasConditionOfTypeOrSubType(ConditionRaging))
            {
                __result = false;
            }
        }
    }

    //PATCH: ensures that the wildshape hero has access to spell repertoires for calculating slot related features (Multiclass)
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.SpellRepertoires), MethodType.Getter)]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SpellRepertoires_Getter_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance, ref List<RulesetSpellRepertoire> __result)
        {
            if (__instance.OriginalFormCharacter is RulesetCharacterHero hero && hero != __instance)
            {
                __result = hero.SpellRepertoires;
            }
        }
    }

    //PATCH: Flexible Casting's new slot is a condition the game inflicts here, from a command every computer runs;
    //for a hero using spell points it becomes points as soon as the game is done with it
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.CreateSpellSlot))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CreateSpellSlot_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance)
        {
            SpellPointsContext.ConvertBonusSlotsCarried(__instance);
        }
    }

    //PATCH: ensures that original character sorcery point pool is in sync with substitute (Multiclass)
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.CreateSorceryPoints))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CreateSorceryPoints_Patch
    {
        //PATCH: Flexible Casting's conversion carries the Shift state the player confirmed it with (registered
        //by the modal, sent with the slot level in multiplayer); the slot the game spends inside is decided with it.
        //The finalizer closes the scope even when the conversion throws.
        //PATCH: a conversion sent to spend a pact slot (PactChoiceContext.TakePactConversion) spends a pact slot
        //whatever Shift or the setting say; with no pact slot left the whole conversion is refused: nothing is spent
        //or gained, here or for the original hero below, and the Shift state registered for it is taken, so it
        //can't choose the payer of a later spend.
        [UsedImplicitly]
        public static bool Prefix(RulesetCharacter __instance, out (bool Scoped, bool Pact, bool Refused) __state)
        {
            var pact = PactChoiceContext.TakePactConversion();

            if (pact && !SharedSpellsContext.HasPactSlotLeft(__instance.GetOriginalHero()))
            {
                SpellPointsContext.TakeShift(__instance);
                __state = (false, true, true);

                return false;
            }

            SpellPointsContext.BeginShiftSpend(__instance);

            if (pact)
            {
                SpellPointsContext.BeginPactOnlySpend();
            }

            __state = (true, pact, false);

            return true;
        }

        [UsedImplicitly]
        public static void Finalizer((bool Scoped, bool Pact, bool Refused) __state)
        {
            if (!__state.Scoped)
            {
                return;
            }

            if (__state.Pact)
            {
                SpellPointsContext.EndPactOnlySpend();
            }

            SpellPointsContext.EndShiftSpend();
        }

        [UsedImplicitly]
        public static void Postfix(
            RulesetCharacter __instance, int slotLevel, RulesetSpellRepertoire repertoire,
            (bool Scoped, bool Pact, bool Refused) __state)
        {
            if (__state.Refused ||
                __instance.OriginalFormCharacter is not RulesetCharacterHero hero || hero == __instance)
            {
                return;
            }

            // The form and its hero share the spell list (SpellRepertoires_Getter_Patch), so the slot is already
            // spent once by the game's call on the form. Only the sorcery points are counted per character: the
            // hero's count is lowered here the way RulesetCharacter.CreateSorceryPoints lowers the form's, without
            // calling it again, which would spend a second slot from the same list.
            hero.usedSorceryPoints = Math.Max(0, hero.usedSorceryPoints - slotLevel);
            hero.SorceryPointsAltered?.Invoke(hero, hero.RemainingSorceryPoints, null);
        }
    }

    //PATCH: ensures that original character sorcery point pool is in sync with substitute (Multiclass)
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.GainSorceryPoints))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GainSorceryPoints_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance, int sorceryPointsGain)
        {
            if (__instance.OriginalFormCharacter is RulesetCharacterHero hero && hero != __instance)
            {
                hero.GainSorceryPoints(sorceryPointsGain);
            }
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.ActivePowerTerminatedSelf))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ActivePowerTerminatedSelf_Patch
    {
        [UsedImplicitly]
        public static void Prefix(RulesetCharacter __instance, RulesetEffect activeEffect)
        {
            //PATCH: fixes aura powers breaking on location change - root cause is UB changes that make auto-powers refresh on RefreshAll to allow for validation on those powers 
            __instance.autoActivatingPower = true;
        }

        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance, RulesetEffect activeEffect)
        {
            //PATCH: fixes aura powers breaking on location change - root cause is UB changes that make auto-powers refresh on RefreshAll to allow for validation on those powers 
            __instance.autoActivatingPower = false;
        }
    }


    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.UpdatePermanentPowersAsNeeded))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class UpdatePermanentPowersAsNeeded_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(RulesetCharacter __instance)
        {
            //PATCH: allow power use validators to work on permanent (aura) powers
            DoUpdatePermanentPowersAsNeeded(__instance);
            return false;
        }

        private static void DoUpdatePermanentPowersAsNeeded(RulesetCharacter character)
        {
            if (character.Guid == 0UL || character.autoActivatingPower) { return; }

            //PATCH: fixes aura powers breaking on location change - root cause is UB changes that make auto-powers refresh on RefreshAll to allow for validation on those powers 
            if (!ServiceRepository.GetService<IGameLocationService>().LocationIsReady) { return; }

            foreach (var usablePower in character.UsablePowers)
            {
                bool valid;
                if (character.autoActivatingPower) { break; }

                if (usablePower.PowerDefinition.ActivationTime == ActivationTime.Permanent)
                {
                    valid = character.CanUsePower(usablePower.PowerDefinition, false);
                }
                else if (usablePower.PowerDefinition.ActivationTime == ActivationTime.PermanentUnlessIncapacitated)
                {
                    valid = !character.IsIncapacitated && character.CanUsePower(usablePower.PowerDefinition, false);
                }
                else
                {
                    continue;
                }

                var powerIsActive = character.IsPowerActive(usablePower);

                if (!powerIsActive && valid)
                {
                    character.AutoactivatePower(usablePower);
                }
                else if (powerIsActive && !valid)
                {
                    character.TerminatePower(character.GetActivePowerFromUsablePower(usablePower));
                }
            }
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.UsePower))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class UsePower_Patch
    {
        //PATCH: before the game counts a Channel Divinity power's use, the hero's counts are brought up to date with
        // the rules in force (#158); does nothing for any other power
        [UsedImplicitly]
        public static void Prefix(RulesetCharacter __instance, RulesetUsablePower usablePower)
        {
            Tabletop2024Context.PrepareChannelDivinityUse(__instance, usablePower);
        }

        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance, RulesetUsablePower usablePower)
        {
            if (__instance.OriginalFormCharacter is RulesetCharacterHero hero && hero != __instance)
            {
                // ReSharper disable once SwitchStatementMissingSomeEnumCasesNoDefault
                switch (usablePower.PowerDefinition.RechargeRate)
                {
                    //PATCH: ensures that original character rage pool is in sync with substitute (Multiclass)
                    case RechargeRate.RagePoints:
                        hero.SpendRagePoint();

                        break;
                    //PATCH: ensures that original character ki pool is in sync with substitute (Multiclass)
                    case RechargeRate.KiPoints:
                        hero.ForceKiPointConsumption(usablePower.PowerDefinition.CostPerUse);

                        break;
                }
            }

            //PATCH: a Channel Divinity use of a class on the 2024 rules goes to that class's own pool (#68), and a
            // use made by a hero's wild shape is counted on the hero, not on the form (#158)
            Tabletop2024Context.MoveChannelDivinityUse(__instance, usablePower);

            //PATCH: update usage for power pools 
            __instance.UpdateUsageForPower(usablePower, usablePower.PowerDefinition.CostPerUse);

            //PATCH: support for counting uses of power in the UsedSpecialFeatures dictionary of the GameLocationCharacter
            CountPowerUseInSpecialFeatures.Count(__instance, usablePower);
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.RecoverMissingSlots))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RecoverMissingSlots_Patch
    {
        //PATCH: This is what the game's RecoverSpellSlots command runs on every computer. A recovery through a spell
        // list the spell points pool pays for credits the level the command carries under a reserved key, which
        // is taken out of the dictionary before the game reads it; the slot counts of that list are left alone
        // (RulesetSpellRepertoirePatcher.RecoverMissingSlots_Patch).
        [UsedImplicitly]
        public static void Prefix(RulesetSpellRepertoire spellRepertoire, Dictionary<int, int> recoveredSlots)
        {
            SpellPointsContext.CreditRecovery(spellRepertoire, recoveredSlots);
        }
    }
    
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.RefreshAttributeModifiersFromConditions))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RefreshAttributeModifiersFromConditions_Patch
    {
        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            //PATCH: support for validation of attribute modifications applied through conditions
            //Replaces first `IsInst` operator with custom validator

            var validate = new Func<
                FeatureDefinition,
                RulesetCharacter,
                FeatureDefinition
            >(ValidateFeatureApplication.ValidateAttributeModifier).Method;

            return instructions.ReplaceCode(instruction => instruction.opcode == OpCodes.Isinst,
                -1, "RulesetCharacter.RefreshAttributeModifiersFromConditions",
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Call, validate));
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.RollAttack))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RollAttack_Patch
    {
#if false
        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            //PATCH: support for Mirror Image - replaces target's AC with 10 + DEX bonus if we targeting mirror image
            var currentValueMethod = typeof(RulesetAttribute).GetMethod("get_CurrentValue");
            var mirrorImageLogicGetACMethod =
                new Func<RulesetAttribute, RulesetActor, List<TrendInfo>, int>(MirrorImageLogic.GetAC).Method;
            var tryModifyCritThresholdMethod = new Func<
                RulesetAttribute, // attribute, 
                RulesetCharacter, // me, 
                RulesetCharacter, // target, 
                BaseDefinition, // attackMethod,
                int //result
            >(TryModifyCritThreshold).Method;

            return instructions
                .ReplaceCall(currentValueMethod,
                    1, "RulesetCharacter.RollAttack.AC",
                    new CodeInstruction(OpCodes.Ldarg_2),
                    new CodeInstruction(OpCodes.Ldarg, 4),
                    new CodeInstruction(OpCodes.Call, mirrorImageLogicGetACMethod))
                //technically second occurence of __instance getter, but first one is replaced on previous call
                .ReplaceCall(currentValueMethod, 1, "RulesetCharacter.RollAttack.CritThreshold",
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldarg_2),
                    new CodeInstruction(OpCodes.Ldarg_3),
                    new CodeInstruction(OpCodes.Call, tryModifyCritThresholdMethod));
        }
#endif

        private static int TryModifyCritThreshold(
            RulesetAttribute attribute, RulesetCharacter me, RulesetCharacter target, BaseDefinition attackMethod)
        {
            var current = attribute.CurrentValue;

            //target was a gadget, skip
            if (target is null) { return current; }

            me.GetSubFeaturesByType<IModifyAttackCriticalThreshold>().ForEach(m =>
                current = m.GetCriticalThreshold(current, me, target, attackMethod));

            return current;
        }

        [UsedImplicitly]
        public static bool Prefix(
            [NotNull] RulesetCharacter __instance,
            out int __result,
            int toHitBonus,
            RulesetActor target,
            BaseDefinition attackMethod,
            List<TrendInfo> toHitTrends,
            bool ignoreAdvantage,
            List<TrendInfo> advantageTrends,
            bool rangeAttack,
            bool opportunity,
            int rollModifier,
            out RollOutcome outcome,
            out int successDelta,
            int predefinedRoll,
            bool testMode,
            ReactionCounterAttackType reactionCounterAttackType = ReactionCounterAttackType.None)
        {
            if (!testMode & opportunity && __instance.AttackOfOpportunity != null)
            {
                __instance.AttackOfOpportunity(__instance, target);
            }

            var firstRoll = predefinedRoll;
            var secondRoll = predefinedRoll;
            var advantageType = ComputeAdvantage(advantageTrends);

            if (ignoreAdvantage)
            {
                advantageType = AdvantageType.None;
                advantageTrends = [];
            }

            var rawRoll = predefinedRoll <= 0
                ? __instance.RollDie(DieType.D20, RollContext.AttackRoll, false, advantageType,
                    out firstRoll, out secondRoll)
                : predefinedRoll;

            successDelta = 0;

            var service = ServiceRepository.GetService<IGameSettingsService>();
            var disableEnemyCrits = __instance.Side == Side.Enemy && service is { DisableEnemyCrits: true };
            var marginCriticalHit = false;
            var automaticCriticalBeforeMargin = false;
            int attackRoll;

            if (rawRoll == DiceMaxValue[8] && !disableEnemyCrits)
            {
                attackRoll = rawRoll;
                outcome = RollOutcome.CriticalSuccess;
            }
            else if (rawRoll == DiceMinValue[8])
            {
                attackRoll = rawRoll;
                outcome = RollOutcome.CriticalFailure;
            }
            else
            {
                attackRoll = rawRoll + toHitBonus + rollModifier;
                successDelta = attackRoll - target.GetAttribute(AttributeDefinitions.ArmorClass).CurrentValue;

                if (successDelta >= 0)
                {
                    var currentValue = DiceMaxValue[8];

                    if (__instance.TryGetAttribute("CriticalThreshold", out var rulesetAttribute))
                    {
                        //PATCH: support `IModifyAttackCriticalThreshold`
                        // currentValue = rulesetAttribute.CurrentValue;
                        currentValue = TryModifyCritThreshold(
                            rulesetAttribute, __instance, target as RulesetCharacter, attackMethod);
                        // END PATCH
                    }

                    outcome = rawRoll < currentValue || disableEnemyCrits
                        ? RollOutcome.Success
                        : RollOutcome.CriticalSuccess;
                }
                else
                {
                    outcome = RollOutcome.Failure;
                }

                // a total that beats the target's AC by 10 or more is a critical hit, one that falls 10 or more short
                // is a critical miss
                if (Main.Settings.EnableCriticalHitsMissesAt10)
                {
                    if (successDelta >= 10 && !disableEnemyCrits)
                    {
                        // only a plain hit turned critical by the margin is marked for the combat log; a hit that
                        // is critical anyway on this target (a paralyzed creature attacked from next to it) isn't,
                        // and keeps the game's automatic critical line below
                        automaticCriticalBeforeMargin = outcome == RollOutcome.Success &&
                                                        target is RulesetCharacter automaticTarget &&
                                                        automaticTarget.IsCriticalAutomaticOnMe(__instance);
                        marginCriticalHit = outcome == RollOutcome.Success && !automaticCriticalBeforeMargin;
                        outcome = RollOutcome.CriticalSuccess;
                    }
                    else if (successDelta <= -10)
                    {
                        outcome = RollOutcome.CriticalFailure;
                    }
                }
            }

            var isCriticalAutomaticOnMe = automaticCriticalBeforeMargin;

            if (target is RulesetCharacter character
                && outcome == RollOutcome.Success
                && character.IsCriticalAutomaticOnMe(__instance))
            {
                outcome = RollOutcome.CriticalSuccess;
                isCriticalAutomaticOnMe = true;
            }

            if (outcome == RollOutcome.CriticalSuccess
                && target is RulesetCharacter rulesetCharacter
                && rulesetCharacter.IsImmuneToCriticalHits())
            {
                outcome = RollOutcome.Success;
            }

            switch (testMode)
            {
                case true when __instance.AttackInitiated != null:
                    __instance.AttackInitiated(
                        __instance, firstRoll, secondRoll, toHitBonus + rollModifier, advantageType);
                    break;
                case false when __instance.AttackRolled != null:
                {
                    foreach (var toHitTrend in toHitTrends)
                    {
                        if (toHitTrend.dieFlag == TrendInfoDieFlag.None
                            || toHitTrend.value <= 0
                            || toHitTrend.dieType <= DieType.D1)
                        {
                            continue;
                        }

                        var additionalAttackDieRolled =
                            __instance.AdditionalAttackDieRolled;

                        additionalAttackDieRolled?.Invoke(__instance, toHitTrend);
                    }

                    // a hit that is no longer critical (a target immune to critical hits) isn't marked
                    var rolledOutcome = outcome;

                    AttackOutcomeRules.InvokeAttackRolled(
                        marginCriticalHit && outcome == RollOutcome.CriticalSuccess,
                        () => __instance.AttackRolled(
                            __instance, target, attackMethod, rolledOutcome, attackRoll, rawRoll,
                            toHitBonus + rollModifier, toHitTrends, advantageTrends, opportunity,
                            reactionCounterAttackType));
                    __instance.AccountAttack(outcome);

                    if (isCriticalAutomaticOnMe)
                    {
                        var automaticCritical = __instance.AttackAutomaticCritical;

                        automaticCritical?.Invoke(target);
                    }

                    break;
                }
            }

            if (!testMode && target.IncomingAttackRolled != null)
            {
                target.IncomingAttackRolled(
                    __instance, target, attackMethod, rangeAttack, outcome, attackRoll,
                    rawRoll, toHitBonus + rollModifier, toHitTrends, advantageTrends);
            }

            __result = rawRoll;

            return false;
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.RollAttackMode))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RollAttackMode_Patch
    {
        [UsedImplicitly]
        public static void Prefix(
            [NotNull] RulesetCharacter __instance,
            RulesetAttackMode attackMode,
            RulesetActor target,
            List<TrendInfo> toHitTrends,
            bool testMode)
        {
            //PATCH: support for Mirror Image - checks if we have Mirror Images, rolls for it and adds proper to hit trend to mark __instance roll
            MirrorImage.AttackRollPrefix(__instance, target, toHitTrends, testMode);

            //PATCH: support Elven Precision - sets up flag if __instance physical attack is valid 
            ElvenPrecision.PhysicalAttackRollPrefix(__instance, attackMode);
        }

        [UsedImplicitly]
        public static void Postfix(
            RulesetAttackMode attackMode,
            RulesetActor target,
            List<TrendInfo> toHitTrends,
            ref RollOutcome outcome,
            ref int successDelta,
            bool testMode)
        {
            //PATCH: support for Mirror Image - checks if we have Mirror Images, and makes attack miss target and removes 1 image if it was hit
            MirrorImage.AttackRollPostfix(attackMode, target, toHitTrends,
                ref outcome,
                ref successDelta,
                testMode);

            //PATCH: support for Elven Precision - reset flag after physical attack is finished
            ElvenPrecision.Active = false;
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.RollMagicAttack))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RollMagicAttack_Patch
    {
        internal static RulesetEffect CurrentMagicEffect;

        [UsedImplicitly]
        public static void Prefix(
            [NotNull] RulesetCharacter __instance,
            RulesetEffect activeEffect,
            RulesetActor target,
            List<TrendInfo> toHitTrends,
            bool testMode)
        {
            CurrentMagicEffect = activeEffect;

            //PATCH: support for Mirror Image - checks if we have Mirror Images, rolls for it and adds proper to hit trend to mark __instance roll
            MirrorImage.AttackRollPrefix(__instance, target, toHitTrends, testMode);

            //PATCH: support Elven Precision - sets up flag if __instance physical attack is valid 
            ElvenPrecision.MagicAttackRollPrefix(__instance, activeEffect);
        }

        [UsedImplicitly]
        public static void Postfix(
            RulesetActor target,
            List<TrendInfo> toHitTrends,
            ref RollOutcome outcome,
            ref int successDelta,
            bool testMode)
        {
            //PATCH: support for Mirror Image - checks if we have Mirror Images, and makes attack miss target and removes 1 image if it was hit
            MirrorImage.AttackRollPostfix(null, target, toHitTrends, ref outcome, ref successDelta, testMode);

            //PATCH: support for Elven Precision - reset flag after magic attack is finished
            ElvenPrecision.Active = false;
            CurrentMagicEffect = null;
        }
    }

    //PATCH: IModifyAbilityCheck
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.RollAbilityCheck))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RollAbilityCheck_Patch
    {
        [UsedImplicitly]
        public static void Prefix(
            [NotNull] RulesetCharacter __instance,
            int baseBonus,
            string abilityScoreName,
            string proficiencyName,
            List<TrendInfo> modifierTrends,
            List<TrendInfo> advantageTrends,
            ref int rollModifier,
            ref int minRoll)
        {
            foreach (var modifyAbilityCheck in __instance.GetSubFeaturesByType<IModifyAbilityCheck>())
            {
                modifyAbilityCheck.MinRoll(
                    __instance, baseBonus, abilityScoreName, proficiencyName,
                    advantageTrends, modifierTrends, ref rollModifier, ref minRoll);
            }
        }
    }

#if false
    //PATCH: IModifyAbilityCheck
    // this is now handled inside ITryAlterOutcomeAttributeCheck
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.ResolveContestCheck))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ResolveContestCheck_Patch
    {
        [UsedImplicitly]
        public static int ExtendedRollDie(
            [NotNull] RulesetCharacter rulesetCharacter,
            DieType dieType,
            RollContext rollContext,
            bool isProficient,
            AdvantageType advantageType,
            out int firstRoll,
            out int secondRoll,
            bool enumerateFeatures,
            bool canRerollDice,
            string skill,
            int baseBonus,
            int rollModifier,
            string abilityScoreName,
            string proficiencyName,
            List<TrendInfo> advantageTrends,
            List<TrendInfo> modifierTrends)
        {
            var minRoll = 0;

            foreach (var modifyAbilityCheck in rulesetCharacter.GetSubFeaturesByType<IModifyAbilityCheck>())
            {
                modifyAbilityCheck.MinRoll(
                    rulesetCharacter, baseBonus, abilityScoreName, proficiencyName,
                    advantageTrends, modifierTrends, ref rollModifier, ref minRoll);
            }

            var roll = rulesetCharacter.RollDie(
                dieType, rollContext, isProficient, advantageType,
                out firstRoll, out secondRoll, enumerateFeatures, canRerollDice, skill);

            return Math.Max(minRoll, roll);
        }

        //
        // there are 2 calls to RollDie on __instance method
        // we replace them to allow us to compare the die result vs. the minRoll value from any IModifyAbilityCheck feature
        //
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var rollDieMethod = typeof(RulesetActor).GetMethod("RollDie");
            var extendedRollDieMethod = typeof(ResolveContestCheck_Patch).GetMethod("ExtendedRollDie");

            return instructions
                // first call to roll die checks the initiator
                .ReplaceCall(rollDieMethod,
                    1, "RulesetCharacter.ResolveContestCheck.RollDie1",
                    new CodeInstruction(OpCodes.Ldarg, 1), // baseBonus
                    new CodeInstruction(OpCodes.Ldarg, 2), // rollModifier
                    new CodeInstruction(OpCodes.Ldarg, 3), // abilityScoreName
                    new CodeInstruction(OpCodes.Ldarg, 4), // proficiencyName
                    new CodeInstruction(OpCodes.Ldarg, 5), // advantageTrends
                    new CodeInstruction(OpCodes.Ldarg, 6), // modifierTrends
                    new CodeInstruction(OpCodes.Call, extendedRollDieMethod))
                // second call to roll die checks the opponent
                .ReplaceCall(
                    rollDieMethod, // in fact __instance is 2nd occurence on game code but as we replaced on previous step we set to 1
                    1, "RulesetCharacter.ResolveContestCheck.RollDie2",
                    new CodeInstruction(OpCodes.Ldarg, 7), // opponentBaseBonus
                    new CodeInstruction(OpCodes.Ldarg, 8), // opponentRollModifier
                    new CodeInstruction(OpCodes.Ldarg, 9), // opponentAbilityScoreName
                    new CodeInstruction(OpCodes.Ldarg, 10), // opponentProficiencyName
                    new CodeInstruction(OpCodes.Ldarg, 11), // opponentAdvantageTrends
                    new CodeInstruction(OpCodes.Ldarg, 12), // opponentModifierTrends
                    new CodeInstruction(OpCodes.Call, extendedRollDieMethod));
        }
    }
#endif

    //PATCH: logic to correctly calculate spell slots under MC (Multiclass)
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.RefreshSpellRepertoires))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RefreshSpellRepertoires_Patch
    {
        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            //PATCH: make ISpellCastingAffinityProvider from dynamic item properties apply to repertoires
            var codes = instructions.ReplaceEnumerateFeaturesToBrowse<ISpellCastingAffinityProvider>(
                "RulesetCharacter.RefreshSpellRepertoires",
                EnumerateFeaturesFromItems<ISpellCastingAffinityProvider>).ToList();

            //PATCH: each spell list's ComputeSpellSlots (IL_0059-0060: ldloc.1 repertoire, ldarg.0, get_FeaturesToBrowse)
            // gets SharedSpellsContext.FeaturesForSlotsOf(this, repertoire) instead of the whole feature list, so a
            // slot made by a Sorcerer adds no use to a racial or feat list
            var getFeatures = typeof(RulesetActor).GetProperty(nameof(RulesetActor.FeaturesToBrowse))!.GetGetMethod();
            var computeSlots = typeof(RulesetSpellRepertoire).GetMethod(nameof(RulesetSpellRepertoire.ComputeSpellSlots));
            var featuresForSlots = new Func<RulesetActor, RulesetSpellRepertoire, List<FeatureDefinition>>(
                SharedSpellsContext.FeaturesForSlotsOf).Method;
            var replaced = false;

            for (var i = 2; i + 1 < codes.Count; i++)
            {
                if (!codes[i].Calls(getFeatures) || !codes[i + 1].Calls(computeSlots) || !codes[i - 2].IsLdloc())
                {
                    continue;
                }

                var repertoireLoad =
                    new CodeInstruction(codes[i - 2].opcode, codes[i - 2].operand).MoveLabelsFrom(codes[i]);

                codes[i] = new CodeInstruction(OpCodes.Call, featuresForSlots);
                codes.Insert(i, repertoireLoad);
                replaced = true;

                break;
            }

            if (!replaced)
            {
                Main.Error("Harmony patch RulesetCharacter.RefreshSpellRepertoires: ComputeSpellSlots call not found");
            }

            return codes;
        }

        [UsedImplicitly]
        public static void Prefix(RulesetCharacter __instance)
        {
            var hero = __instance.GetOriginalHero();

            if (hero != null)
            {
                SpellPointsContext.BindRepertoires(hero);
            }
        }

        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance)
        {
            if (__instance is not RulesetCharacterHero hero)
            {
                return;
            }

            if (!SharedSpellsContext.IsMulticaster(hero))
            {
                return;
            }

            var slots = new Dictionary<int, int>();

            // adds features slots
            foreach (var additionalSlot in hero.FeaturesToBrowse
                         .OfType<FeatureDefinitionMagicAffinity>()
                         // special Warlock case so we should discard it here
                         .Where(x => x != MagicAffinityChitinousBoonAdditionalSpellSlot)
                         .OfType<ISpellCastingAffinityProvider>()
                         .SelectMany(x => x.AdditionalSlots))
            {
                slots.TryAdd(additionalSlot.SlotLevel, 0);
                slots[additionalSlot.SlotLevel] += additionalSlot.SlotsNumber;
            }

            // adds spell slots
            var sharedCasterLevel = SharedSpellsContext.GetSharedCasterLevel(hero);
            var sharedSpellLevel = SharedSpellsContext.GetSharedSpellLevel(hero);

            for (var i = 1; i <= sharedSpellLevel; i++)
            {
                slots.TryAdd(i, 0);
                slots[i] += hero.IsSpellPointsEnabled()
                    ? SpellPointsContext.SpellPointsFullCastingSlots[sharedCasterLevel - 1].Slots[i - 1]
                    : SharedSpellsContext.FullCastingSlots[sharedCasterLevel - 1].Slots[i - 1];
            }

            var warlockSpellLevel = SharedSpellsContext.GetWarlockSpellLevel(hero);

            for (var i = 1; i <= warlockSpellLevel; i++)
            {
                slots.TryAdd(i, 0);
                slots[i] += SharedSpellsContext.GetWarlockMaxSlots(hero);
            }

            // reassign slots back to the spell lists that share them; a racial list and a class list with no
            // caster progression keep the slots the game computed for them
            foreach (var spellRepertoire in SharedSpellsContext.GetSharedSpellLists(hero))
            {
                spellRepertoire.spellsSlotCapacities = slots.DeepCopy();
                spellRepertoire.RepertoireRefreshed?.Invoke(spellRepertoire);
            }
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.CanCastSpellOfActionType))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CanCastSpellOfActionType_Patch
    {
        [UsedImplicitly]
        public static void Postfix(
            RulesetCharacter __instance,
            ref bool __result,
            ActionType actionType,
            bool canOnlyUseCantrips)
        {
            if (__result) { return; }

            //PATCH: a spell a Wizard can cast free at its own level (Spell Mastery, an unused Signature Spell)
            // needs no slot, so it keeps the Cast Spell action of its casting time available. The game asks for a
            // slot of the spell's level or above (IL_005c-0066). Not when only cantrips may be cast.
            if (!canOnlyUseCantrips && SpellPointsContext.HasFreeCastOfActionType(__instance, actionType))
            {
                __result = true;

                return;
            }

            if (actionType != ActionType.Bonus) { return; }

            if (__instance.GetOriginalHero() is not { } hero) { return; }

            if (!canOnlyUseCantrips && hero.HasSmites())
            {
                __result = true;
            }
            else if (hero.HasAnyFeature(PatronEldritchSurge.FeatureBlastReload))
            {
                __result = true;
            }
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.RepayPowerUse))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RepayPowerUse_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance, RulesetUsablePower usablePower)
        {
            if (__instance.OriginalFormCharacter is RulesetCharacterHero hero && hero != __instance)
            {
                // ReSharper disable once SwitchStatementMissingSomeEnumCasesNoDefault
                switch (usablePower.PowerDefinition.RechargeRate)
                {
                    //PATCH: ensures that original character rage pool is in sync with substitute (Multiclass)
                    case RechargeRate.RagePoints:
                        hero.UsedRagePoints -= usablePower.PowerDefinition.CostPerUse;

                        if (hero.UsedRagePoints < 0)
                        {
                            hero.UsedRagePoints = 0;
                        }

                        break;
                    //PATCH: ensures that original character ki pool is in sync with substitute (Multiclass)
                    case RechargeRate.KiPoints:
                        hero.UsedKiPoints -= usablePower.PowerDefinition.CostPerUse;

                        if (hero.UsedKiPoints < 0)
                        {
                            hero.UsedKiPoints = 0;
                        }

                        break;
                }
            }

            //PATCH: update usage for power pools
            __instance.UpdateUsageForPower(usablePower, -usablePower.PowerDefinition.CostPerUse);
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.GrantPowers))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GrantPowers_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance)
        {
            //PATCH: update usage for power pools
            PowerBundle.RechargeLinkedPowers(__instance, RestType.LongRest);
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.ApplyRest))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ApplyRest_Patch
    {
        // Binding a Pact of the Chain familiar recovers on a short or long rest: the game's ApplyRest resets the
        // shared Bind Chain count on every rest (IL_0155-0171), and the recharge label
        // (Rules/&RateBindChainFormatTitle in the translations) says so.
        //PATCH: notes before the rest whether it gives spell points back, for the list of what the rest recovers
        // (SPELL_POINTS). A real rest has already refilled the pool by the time the postfix runs.
        //PATCH: Channel Divinity counts follow the rules in force during the rest (#158): a real rest commits the
        // hero's conversion first; a simulated rest shows the game the shared count the hero would have, for the
        // length of the call only (Tabletop2024Context.BeginChannelDivinityRest). The state object, a
        // ChannelDivinityRules.RestScope (passed as object, the type being internal), is shared by the prefix, the
        // postfix and the finalizer of one call.
        [UsedImplicitly]
        public static void Prefix(RulesetCharacter __instance, RestType restType, bool simulate, out object __state)
        {
            //PATCH: class corrections of a real long rest run first, so a power they give is refilled by the rest
            HeroUpdateContext.OnApplyRest(__instance, restType, simulate);

            var scope = new ChannelDivinityRules.RestScope
            {
                RecoversPoints = SpellPointsContext.RestRecoversPoints(__instance, restType)
            };

            __state = scope;
            Tabletop2024Context.BeginChannelDivinityRest(__instance, simulate, scope);

            //PATCH: marks a simulated rest's start for the diagnostics (RestPreviewContext)
            RestPreviewContext.Begin(__instance, restType, simulate);
        }

        // Only matters when the game's ApplyRest threw during a simulated rest: the postfix didn't run, so the
        // stored shared Channel Divinity count is put back here. After a postfix that ran there is nothing to do.
        [UsedImplicitly]
        // Also marks a simulated rest's end for the diagnostics; here rather than in the postfix, which returns early
        // for a long rest.
        public static Exception Finalizer(Exception __exception, RulesetCharacter __instance, RestType restType,
            bool simulate, object __state)
        {
            Tabletop2024Context.RestoreChannelDivinityShared(__instance, __state as ChannelDivinityRules.RestScope);
            RestPreviewContext.End(__instance, restType, simulate);

            return __exception;
        }

        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance, RestType restType, bool simulate, object __state)
        {
            // null only if the prefix didn't run
            var scope = __state as ChannelDivinityRules.RestScope;
            var recoversPoints = scope is { RecoversPoints: true };

            //PATCH: first of all the shared Channel Divinity count a simulated rest's prefix replaced is put back,
            // so everything below reads the stored value
            Tabletop2024Context.RestoreChannelDivinityShared(__instance, scope);

            //PATCH: update usage for power pools
            if (!simulate)
            {
                PowerBundle.RechargeLinkedPowers(__instance, restType);
            }

            //PATCH: a long rest gives back free infusion slots only, active infusions keep theirs
            InfusionTrackingContext.OnRest(__instance, restType, simulate);

            // The player isn't recharging the shared pool features, just the pool.
            // Hide the features that use the pool from the UI.
            // The spell points variant's once-per-rest powers are bookkeeping with nothing to show either. This
            // only edits the list of what the rest recovers, so it is the same for a simulated rest.
            foreach (var feature in __instance.RecoveredFeatures
                         .Where(f => f is FeatureDefinitionPowerSharedPool ||
                                     SpellPointsContext.IsHiddenRestRecharge(f))
                         .ToArray())
            {
                __instance.RecoveredFeatures.Remove(feature);
            }

            //PATCH: the spell points pool is listed exactly when the rest gives points back (SPELL_POINTS).
            // The game lists a power when its remaining uses are below the maximum stored on the usable power
            // (RulesetCharacter.ApplyRest IL_0048-006b). For the pool that stored value is the power's fixed uses,
            // 0: the pool's size comes from the hero's caster levels (GetMaxUsesOfPower). So the game by itself
            // doesn't list the pool when points are spent. The entry is made here from the pool's real size, and
            // one the game adds from a stored maximum that isn't that size is taken out, so a hero with no pool
            // (a lone Warlock) is never told spell points come back. Like the edit above, this only touches the
            // list the rest screens read.
            var listsPool = __instance.RecoveredFeatures.Contains(SpellPointsContext.PowerSpellPoints);

            if (listsPool && !recoversPoints)
            {
                __instance.RecoveredFeatures.Remove(SpellPointsContext.PowerSpellPoints);
            }
            else if (!listsPool && recoversPoints)
            {
                __instance.RecoveredFeatures.Add(SpellPointsContext.PowerSpellPoints);
            }

            //PATCH: the list shows no untitled features, and one entry for all the spell slots the rest recovers
            RestRecoveryListContext.Tidy(__instance);

            //PATCH: support for invocations that recharge on short rest (like Fey Teleportation feat)
            if (!simulate)
            {
                foreach (var invocation in __instance.Invocations
                             .Where(invocation =>
                                 invocation.InvocationDefinition.HasSubFeatureOfType<RechargeInvocationOnShortRest>()))
                {
                    invocation.Recharge();
                }
            }

            //PATCH: Channel Divinity pools of classes on the 2024 rules: one use back on a short rest, all on a long
            // rest; the game's own shared pool (2014 classes) is reset by the game on any rest (#68). Also clears a
            // shared count the game left, and drops the game's row when the shared pool has no uses (#158). After
            // the list is tidied, so the rows the game added are still told apart from the ones added here.
            Tabletop2024Context.RestChannelDivinityPools(__instance, restType, simulate, scope);

            //TODO: time to make this an interface to support scenarios like below
            if (restType != RestType.ShortRest)
            {
                return;
            }

            //PATCH: support for Barbarians to regain one rage point at short rests
            if (Main.Settings.EnableBarbarianRage2024 &&
                __instance.GetClassLevel(Barbarian) >= 1 &&
                __instance.UsedRagePoints > 0)
            {
                if (!simulate)
                {
                    __instance.UsedRagePoints--;
                }

                __instance.recoveredFeatures.Add(__instance.FeaturesByType<FeatureDefinitionAttributeModifier>()
                    .FirstOrDefault(attributeModifier =>
                        attributeModifier.ModifiedAttribute == AttributeDefinitions.RagePoints));
            }

            //PATCH: support for Fighters to regain one second wind usage at short rests
            if (Main.Settings.EnableFighterSecondWind2024 && __instance.GetClassLevel(Fighter) >= 1)
            {
                var usablePower = PowerProvider.Get(PowerFighterSecondWind, __instance);
                var maxUses = __instance.GetMaxUsesOfPower(usablePower);
                var remainingUses = __instance.GetRemainingUsesOfPower(usablePower);

                if (remainingUses < maxUses)
                {
                    if (!simulate)
                    {
                        usablePower.remainingUses++; // cannot call RepayUse() here as a dynamic pool
                    }

                    __instance.recoveredFeatures.Add(PowerFighterSecondWind);
                }
            }

            //PATCH: support for Druids to regain one wildshape usage at short rests
            // ReSharper disable once InvertIf
            if (Main.Settings.EnableDruidWildshape2024 && __instance.GetClassLevel(Druid) >= 2)
            {
                var usablePower = PowerProvider.Get(PowerDruidWildShape, __instance);
                var maxUses = __instance.GetMaxUsesOfPower(usablePower);
                var remainingUses = __instance.GetRemainingUsesOfPower(usablePower);
                var recover = remainingUses < maxUses;

                if (recover && !simulate)
                {
                    usablePower.remainingUses++; // cannot call RepayUse() here as a dynamic pool
                }

                //recover one Starry Form use
                if (!simulate && __instance.GetSubclassLevel(Druid, CircleOfTheCosmos.Name) >= 3)
                {
                    usablePower = PowerProvider.Get(CircleOfTheCosmos.PowerStarryForm, __instance);
                    maxUses = __instance.GetMaxUsesOfPower(usablePower);
                    remainingUses = __instance.GetRemainingUsesOfPower(usablePower);
                    if (remainingUses < maxUses) { usablePower.remainingUses++; }
                }

                if (recover)
                {
                    __instance.recoveredFeatures.Add(PowerDruidWildShape);
                }
            }
        }

        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            //PATCH: Makes powers that have their max usage extended by pool modifiers show up correctly during rest
            //replace calls to MaxUses getter to custom method that accounts for extended power usage
            var bind = typeof(RulesetUsablePower).GetMethod("get_MaxUses",
                BindingFlags.Public | BindingFlags.Instance);
            var maxUses =
                new Func<RulesetUsablePower, RulesetCharacter, int>(GetMaxUsesOfPower).Method;
            var restoreAllSpellSlotsMethod = typeof(RulesetSpellRepertoire).GetMethod("RestoreAllSpellSlots");
            var myRestoreAllSpellSlotsMethod =
                new Action<RulesetSpellRepertoire, RulesetCharacter, RestType>(RestoreAllSpellSlots).Method;

            //PATCH: a simulated rest (the rest screen's recovery list) doesn't recharge invocations: the game's call
            // to RulesetInvocation.Recharge for long rest invocations (IL_00b1) isn't guarded by simulate
            // (RestPreviewContext)
            var rechargeInvocationMethod = typeof(RulesetInvocation).GetMethod("Recharge");
            var myRechargeInvocationMethod =
                new Action<RulesetInvocation, bool>(RestPreviewContext.RechargeInvocation).Method;

            return instructions
                .ReplaceCalls(bind,
                    "RulesetCharacter.ApplyRest.MaxUses",
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Call, maxUses))
                .ReplaceCalls(restoreAllSpellSlotsMethod,
                    "RulesetCharacter.ApplyRest.RestoreAllSpellSlots",
                    new CodeInstruction(OpCodes.Ldarg_0),
                    new CodeInstruction(OpCodes.Ldarg_1),
                    new CodeInstruction(OpCodes.Call, myRestoreAllSpellSlotsMethod))
                .ReplaceCalls(rechargeInvocationMethod,
                    "RulesetCharacter.ApplyRest.RechargeInvocation",
                    new CodeInstruction(OpCodes.Ldarg_2),
                    new CodeInstruction(OpCodes.Call, myRechargeInvocationMethod));
        }

        private static int GetMaxUsesOfPower(
            [NotNull] RulesetUsablePower poolPower,
            [NotNull] RulesetCharacter character)
        {
            return character.GetMaxUsesOfPower(poolPower);
        }

        private static void RestoreAllSpellSlots(
            RulesetSpellRepertoire __instance,
            RulesetCharacter rulesetCharacter,
            RestType restType)
        {
            if (restType == RestType.LongRest)
            {
                rulesetCharacter.RestoreAllSpellSlots();

                return;
            }

            // A short rest. The game calls this for each spell list whose slots recharge on a short rest
            // (RulesetCharacter.ApplyRest IL_0431-045d), and only that list is restored: a racial list or another
            // class's list that recharges on a long rest keeps what it has used.
            if (rulesetCharacter is not RulesetCharacterHero hero
                || !SharedSpellsContext.IsMulticaster(hero)
                || __instance != SharedSpellsContext.GetWarlockSpellRepertoire(hero))
            {
                __instance.RestoreAllSpellSlots();

                return;
            }

            // The Warlock's list of a multiclass caster also holds the shared slots, which a short rest doesn't
            // give back: only the pact slots spent are taken off, in every list that shares them.
            SharedSpellsContext.RestorePactSlots(hero, SharedSpellsContext.GetWarlockUsedSlots(hero));
        }
    }

    //PATCH: a simulated long rest (the rest screen's recovery list) changes nothing: the game's ApplyLongRest still
    // removes permanent temporary hit points, resets the knockout immunity count and ends every condition with a
    // LongRest special interruption when simulate is set (IL_0028-006c), and adds nothing to the recovery list
    // (RestPreviewContext). Skipping it also covers RulesetCharacterHero.ApplyLongRest's base call.
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.ApplyLongRest))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ApplyLongRest_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(bool simulate)
        {
            return !RestPreviewContext.Guarded(simulate);
        }
    }

    //PATCH: a simulated short rest changes nothing: the game's ApplyShortRest ends every condition with a ShortRest
    // special interruption whether or not simulate is set (IL_0000-0004), and does nothing else (RestPreviewContext).
    // Skipping it also covers the base calls of the hero's and the monster's overrides.
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.ApplyShortRest))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ApplyShortRest_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(bool simulate)
        {
            return !RestPreviewContext.Guarded(simulate);
        }
    }

    //PATCH: ensures auto prepared spells from subclass are considered on level up
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.ComputeAutopreparedSpells))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ComputeAutopreparedSpells_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(
            [NotNull] RulesetCharacter __instance, [NotNull] RulesetSpellRepertoire spellRepertoire)
        {
            //BEGIN PATCH
            var spellcastingClass = spellRepertoire.SpellCastingClass;

            if (!spellcastingClass && spellRepertoire.SpellCastingSubclass)
            {
                spellcastingClass = LevelUpHelper.GetClassForSubclass(spellRepertoire.SpellCastingSubclass);
            }
            //END PATCH

            // __instance includes all the logic for the base function
            spellRepertoire.AutoPreparedSpells.Clear();
            __instance.EnumerateFeaturesToBrowse<FeatureDefinitionAutoPreparedSpells>(__instance.FeaturesToBrowse);

            var features = __instance.FeaturesToBrowse.OfType<FeatureDefinitionAutoPreparedSpells>();

            foreach (var autoPreparedSpells in features)
            {
                var matcher = autoPreparedSpells.GetFirstSubFeatureOfType<RepertoireValidForAutoPreparedFeature>();
                bool matches;

                if (matcher == null)
                {
                    matches = autoPreparedSpells.SpellcastingClass == spellcastingClass;
                }
                else
                {
                    matches = matcher(spellRepertoire, __instance);
                }

                if (!matches)
                {
                    continue;
                }

                var classLevel = __instance.GetSpellcastingLevel(spellRepertoire);

                foreach (var preparedSpellsGroup in autoPreparedSpells.AutoPreparedSpellsGroups
                             .Where(preparedSpellsGroup => preparedSpellsGroup.ClassLevel <= classLevel))
                {
                    spellRepertoire.AutoPreparedSpells.AddRange(preparedSpellsGroup.SpellsList);
                    spellRepertoire.AutoPreparedTag = autoPreparedSpells.AutoPreparedTag;
                }
            }

            return false;
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.RollInitiative))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RollInitiative_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(RulesetCharacter __instance, out int __result, int forcedInitiative)
        {
            //PATCH: allows summons to have forced initiative of a summoner
            if (__instance.HasSubFeatureOfType<ForceInitiativeToSummoner>())
            {
                var summoner = __instance.GetMySummoner();

                if (summoner != null)
                {
                    forcedInitiative = summoner.lastInitiative;
                }
            }
            else if (Main.Settings.EnemiesAlwaysRollInitiative &&
                     __instance.Side == Side.Enemy)
            {
                forcedInitiative = -1;
            }

            __result = RollInitiative(__instance, forcedInitiative);

            return false;
        }

        private static int RollInitiative(RulesetCharacter __instance, int forcedInitiative)
        {
            int resultRoll;

            if (forcedInitiative <= 0)
            {
                var advantageValue = 0;

                //PATCH: supports AddDexModifierToEnemiesInitiativeRoll
                var currentValue =
                    Main.Settings.AddDexModifierToEnemiesInitiativeRoll &&
                    __instance is RulesetCharacterMonster
                        ? AttributeDefinitions.ComputeAbilityScoreModifier(
                            __instance.TryGetAttributeValue(AttributeDefinitions.Dexterity))
                        : __instance.GetAttribute(AttributeDefinitions.Initiative).CurrentValue;

                __instance.RefreshInitiative(ref advantageValue);

                var advantageType = advantageValue switch
                {
                    > 0 => AdvantageType.Advantage,
                    < 0 => AdvantageType.Disadvantage,
                    _ => AdvantageType.None
                };

                var rollDie = __instance.RollDie(
                    DieType.D20, RollContext.InitiativeRoll, false, advantageType,
                    out var firstRoll, out var secondRoll);

                resultRoll = Mathf.Clamp(rollDie + currentValue, 1, int.MaxValue);

                __instance.LastInitiativeRoll = rollDie;
                __instance.LastInitiativeModifier = currentValue;

                var initiativeRolled = __instance.InitiativeRolled;

                initiativeRolled?.Invoke(__instance, resultRoll, advantageType, firstRoll, currentValue, secondRoll);
            }
            else
            {
                resultRoll = forcedInitiative;
            }

            return resultRoll;
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.RefreshJumpRules))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RefreshJumpRules_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance)
        {
            try
            {
                if (Main.Settings.ModifyJumpRulesForArmorAndEncumberance)
                {
                    //adjust for encumbrance
                    __instance.ComputeEncumbranceThresholds(out _, out _, out float maxEncumbrance);
                    var carriedWeight = __instance.CharacterInventory.ComputeCarriedWeight();
                    __instance.maxJumpRange = 1 + (int)Math.Floor(__instance.maxJumpRange * (1 - carriedWeight / maxEncumbrance));

                }
            }
            catch //error happens inside computeencumrancethreshholds, we can't override maxjumprange using encumberance
            { }
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.RefreshUsablePower))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RefreshUsablePower_Patch
    {
        [UsedImplicitly]
        public static void Prefix(RulesetCharacter __instance,
            RulesetUsablePower usablePower,
            ref RulesetSpellRepertoire classSpellRepertoire)
        {
            //PATCH: MC: try getting proper class repertoire for the power
            var powerOriginClass = usablePower.OriginClass;

            //Only try to get repertoire for powers that have origin class
            if (!powerOriginClass)
            {
                return;
            }

            var repertoire = __instance.GetClassSpellRepertoire(powerOriginClass);

            if (repertoire != null)
            {
                classSpellRepertoire = repertoire;
            }
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.RefreshUsableDeviceFunctions))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RefreshUsableDeviceFunctions_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var isFunctionAvailable = typeof(RulesetItemDevice).GetMethod("IsFunctionAvailable");
            var customMethod = typeof(RefreshUsableDeviceFunctions_Patch).GetMethod("IsFunctionAvailable");

            return instructions.ReplaceCalls(isFunctionAvailable,
                "RulesetCharacter.RefreshUsableDeviceFunctions",
                new CodeInstruction(OpCodes.Call, customMethod));
        }

        [UsedImplicitly]
        public static bool IsFunctionAvailable(RulesetItemDevice device,
            RulesetDeviceFunction function,
            RulesetCharacter character,
            bool inCombat,
            bool usedMainSpell,
            bool usedBonusSpell,
            bool ignoreActivationTimeChecks,
            out string failureFlag)
        {
            //PATCH: allow PowerVisibilityModifier to make power device functions visible even if not valid
            //used to make Grenadier's grenade functions not be be hidden when you have not enough charges
            var result = device.IsFunctionAvailable(function, character, inCombat, usedMainSpell, usedBonusSpell,
                ignoreActivationTimeChecks, out failureFlag);

            if (result || function.DeviceFunctionDescription.type != DeviceFunctionDescription.FunctionType.Power)
            {
                return result;
            }

            var power = function.DeviceFunctionDescription.FeatureDefinitionPower;

            if (ModifyPowerVisibility.IsPowerHidden(character, power, ActionType.Main)
                || !character.CanUsePower(power, false))
            {
                return false;
            }

            failureFlag = string.Empty;

            return true;
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.ComputeSaveDC))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ComputeSaveDC_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(RulesetCharacter __instance, RulesetSpellRepertoire spellRepertoire, ref int __result)
        {
            //PATCH: fixes crash when using some custom spell scrolls
            if (spellRepertoire != null) { return true; }

            __result = 8 + __instance.TryGetProficiencyBonus();

            return false;
        }
    }

    //PATCH: supports `IModifyScribeCostAndDuration`
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.ComputeScribeCosts))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ComputeScribeCosts_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(RulesetCharacter __instance, SpellDefinition spellDefinition, int[] costs)
        {
            EquipmentDefinitions.ComputeStandardScribeCosts(spellDefinition, costs);

            foreach (var definitionMagicAffinity in __instance.FeaturesByType<FeatureDefinitionMagicAffinity>())
            {
                var costMultiplier = definitionMagicAffinity.ScribeCostMultiplier;

                foreach (var modifyScribeCostAndDuration in definitionMagicAffinity
                             .GetAllSubFeaturesOfType<IModifyScribeCostAndDuration>())
                {
                    modifyScribeCostAndDuration.ModifyScribeCostMultiplier(
                        __instance, spellDefinition, ref costMultiplier);
                }

                for (var index = 0; index < 5; ++index)
                {
                    costs[index] = Mathf.RoundToInt(costMultiplier * costs[index]);
                }
            }

            return false;
        }
    }

    //BUGFIX: vanilla was incorrectly multiplying by ScribeCostMultiplier
    //PATCH: supports `IModifyScribeCostAndDuration`
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.ComputeScribeDurationSeconds))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ComputeScribeDurationSeconds_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(RulesetCharacter __instance, out int __result, SpellDefinition spellDefinition)
        {
            var scribeDurationSeconds = EquipmentDefinitions.ComputeStandardScribeDurationSeconds(spellDefinition);

            foreach (var definitionMagicAffinity in __instance.FeaturesByType<FeatureDefinitionMagicAffinity>())
            {
                var durationMultiplier = definitionMagicAffinity.ScribeDurationMultiplier;

                foreach (var modifyScribeCostAndDuration in definitionMagicAffinity
                             .GetAllSubFeaturesOfType<IModifyScribeCostAndDuration>())
                {
                    modifyScribeCostAndDuration.ModifyScribeDurationMultiplier(
                        __instance, spellDefinition, ref durationMultiplier);
                }

                scribeDurationSeconds = Mathf.RoundToInt(durationMultiplier * scribeDurationSeconds);
            }

            __result = scribeDurationSeconds;

            return false;
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.ComputeSpeedAddition))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ComputeSpeedAddition_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance, IMovementAffinityProvider provider,
            ref int __result)
        {
            if (provider is not FeatureDefinition feature)
            {
                return;
            }

            var modifier = feature.GetFirstSubFeatureOfType<IModifyMovementSpeedAddition>();

            if (modifier != null)
            {
                __result += modifier.ModifySpeedAddition(__instance, provider);
            }
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.RefreshEffectsForRealTimeLapse))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RefreshEffectsForRealTimeLapse_Patch
    {
        [UsedImplicitly]
        public static void Prefix(RulesetCharacter __instance, int roundsNumber)
        {
            //PATCH: fix Ice Storm not ending sometimes on Battle End
            //Noticed on Ice Storm spell, but it may affect other spells or even powers
            //caused by RemainingRounds being decremented on battle end in GameLocationCharacter.RefreshEffectsForBattleRoundEnd, without termination - not sure why
            //and then this method terminates only spells that RemainingRounds > 0, so set it to 1 in order to make them terminate
            //This method also has same RemainingRounds > 0 check for powers - maybe they need same treatment?
            //Or maybe there's reason for this check and broken part is somewhere else?
            foreach (var spell in __instance.SpellsCastByMe
                         .Where(spell => roundsNumber > 0 && spell.RemainingRounds == 0))
            {
                spell.RemainingRounds = 1;
            }
        }
    }

    //PATCH: implement IPreventRemoveConcentrationOnPowerUse
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.TerminateSpell))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class TerminateSpell_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(RulesetCharacter __instance)
        {
            return !CharacterActionExtensions
                .ShouldKeepConcentrationOnPowerUseOrSpend(__instance); // abort if should keep
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.SustainDamage))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SustainDamage_Patch
    {
        [UsedImplicitly]
        public static void Prefix(
            RulesetCharacter __instance,
            ref int totalDamageRaw,
            string damageType,
            bool criticalSuccess,
            ulong sourceGuid,
            RollInfo rollInfo)
        {
            //PATCH: support for `ModifySustainedDamageHandler` sub-feature
            ModifySustainedDamage.ModifyDamage(
                __instance, ref totalDamageRaw, damageType, criticalSuccess, sourceGuid, rollInfo);
        }

        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var setCurrentHitPointsMethod = typeof(RulesetActor).GetProperty("CurrentHitPoints")!.SetMethod;
            var mySetCurrentHitPointsMethod =
                new Action<RulesetActor, int, bool, IDamageAffinityProvider>(MySetCurrentHitPoints).Method;

            // In the game's SustainDamage, local 8 is "a knockout was prevented" and local 9 the damage affinity
            // that prevented it (any knockout-preventing feature, not only Relentless Rage).
            return instructions
                .ReplaceCalls(setCurrentHitPointsMethod,
                    "RulesetCharacter.SustainDamage.set_CurrentHitPoints",
                    new CodeInstruction(OpCodes.Ldloc, 8), // knockout prevented
                    new CodeInstruction(OpCodes.Ldloc, 9), // the affinity that prevented it
                    new CodeInstruction(OpCodes.Call, mySetCurrentHitPointsMethod));
        }

        // 2024 Relentless Rage: when Relentless Rage (the Barbarian's level 11 feature) keeps the Barbarian up, they
        // drop to twice their Barbarian level in hit points instead of 1. Other knockout preventions keep the game's 1.
        private static void MySetCurrentHitPoints(
            RulesetActor actor, int currentHitPoints, bool success, IDamageAffinityProvider preventedBy)
        {
            if (!Main.Settings.EnableBarbarianRelentlessRage2024 || actor is not RulesetCharacter rulesetCharacter ||
                !success || !ReferenceEquals(preventedBy,
                    Api.DatabaseHelper.FeatureDefinitionDamageAffinitys.DamageAffinityBarbarianRelentlessRage))
            {
                actor.CurrentHitPoints = currentHitPoints;

                return;
            }

            var barbarianLevels = rulesetCharacter.GetClassLevel(Barbarian);

            if (barbarianLevels == 0)
            {
                actor.CurrentHitPoints = currentHitPoints;

                return;
            }

            actor.CurrentHitPoints = success ? rulesetCharacter.GetClassLevel(Barbarian) * 2 : currentHitPoints;
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.TerminateAllSpellsAndEffects))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class TerminateAllSpellsAndEffects_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(RulesetCharacter __instance)
        {
            //PATCH: fixed possibility of collection being modified while iterated upon
            TerminateAllSpellsAndEffects(__instance);
            return false;
        }

        private static void TerminateAllSpellsAndEffects(RulesetCharacter character)
        {
            var spellsTopTerminate = character.SpellsCastByMe.ToList();
            character.spellsCastByMe.Clear();

            var powersToTerminate = character.powersUsedByMe.ToList();
            character.powersUsedByMe.Clear();

            foreach (var activeSpell in spellsTopTerminate)
            {
                character.TerminateSpell(activeSpell, false);
            }

            foreach (var activePower in powersToTerminate)
            {
                character.TerminatePower(activePower, false);
            }
        }
    }

    //PATCH: implement IPreventRemoveConcentrationOnPowerUse
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.TerminatePower))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class TerminatePower_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(RulesetCharacter __instance)
        {
            return !CharacterActionExtensions
                .ShouldKeepConcentrationOnPowerUseOrSpend(__instance); // abort if should keep
        }

        //PATCH: an ended infusion frees its slot (at once, or at the next long rest with the tabletop setting)
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance, RulesetEffectPower activePower, bool __runOriginal)
        {
            if (__runOriginal)
            {
                InfusionTrackingContext.OnPowerTerminated(__instance, activePower);
            }
        }
    }

    //PATCH: with every infusion slot taken, infusing stays possible by replacing an infusion
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.GetRemainingUsesOfPower))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GetRemainingUsesOfPower_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance, RulesetUsablePower usablePower, ref int __result)
        {
            //PATCH: Channel Divinity's remaining uses come from the power's pool and the current maximum (#68)
            Tabletop2024Context.ModifyChannelDivinityUses(__instance, usablePower, ref __result, true);

            InfusionTrackingContext.AllowReplacingWhenFull(__instance, usablePower, ref __result);
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.PostLoad))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class PostLoad_Patch
    {
        [UsedImplicitly]
        public static void Postfix(RulesetCharacter __instance)
        {
            //PATCH: a shape-changed form saved with its copy of the spell points pool below 0 gets it back at 0
            if (__instance is RulesetCharacterMonster monster)
            {
                SpellPointsContext.RepairFormPool(monster);
            }

            if (__instance is not RulesetCharacterHero hero)
            {
                return;
            }

            //PATCH: supports Weapon Mastery to ensure only one custom behavior per hero
            if (hero.HasAnyFeature(Tabletop2024Context.PowerWeaponMasteryRelearnPool))
            {
                hero.ActiveFeatures[AttributeDefinitions.TagRace]
                    .TryAdd(Tabletop2024Context.FeatureWeaponMasteryBehavior);
            }

            //PATCH: support for 2024 Smite spells
            Tabletop2024Context.UpdatePaladinSmite(hero);

            //PATCH: Artificers made before Active Infusions existed get the power
            InfusionTrackingContext.GrantActiveInfusionsIfMissing(hero);

            // The spell points mode and the repair of missing usable powers run after the hero's own PostLoad
            // (RulesetCharacterHeroPatcher.PostLoad_Patch), which still completes the hero's spell lists.
            var featureDefinitionPowers = hero.ActiveFeatures
                .SelectMany(k => k.Value)
                .OfType<FeatureDefinitionPower>()
                .ToArray();

            //BUGFIX: fix Sorcerer Child of the Rift missing PowerSorcererChildRiftRiftwalkDamage at 14th
            if (hero.ClassesHistory.Count >= 14 &&
                featureDefinitionPowers.Any(x => x == PowerSorcererChildRiftRiftwalk) &&
                hero.UsablePowers.All(x =>
                    x.PowerDefinition != PowerSorcererChildRiftRiftwalkLandingDamage))
            {
                var tag = AttributeDefinitions.GetClassTag(Sorcerer, 14);
                var usablePower =
                    new RulesetUsablePower(PowerSorcererChildRiftRiftwalkLandingDamage, null, Sorcerer);

                usablePower.Recharge();

                hero.ActiveFeatures[tag].Add(PowerSorcererChildRiftRiftwalkLandingDamage);
                hero.UsablePowers.Add(usablePower);
            }

            hero.RefreshAll();
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.RollConcentrationCheck))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RollConcentrationCheck_Patch
    {
        private static int GetModifier(
            RulesetCharacter __instance,
            ActionModifier effectModifier,
            string damageType,
            string abilityScoreName)
        {
            var accountedProviders = new List<ISavingThrowAffinityProvider>();
            var savingThrowBonus =
                __instance.ComputeBaseSavingThrowBonus(abilityScoreName, effectModifier.SavingThrowModifierTrends);

            __instance.ComputeSavingThrowModifier(
                abilityScoreName, EffectForm.EffectFormType.Damage, string.Empty,
                string.Empty, damageType, string.Empty, string.Empty, effectModifier, accountedProviders);

            return savingThrowBonus + effectModifier.GetSavingThrowModifier(abilityScoreName);
        }

        private static void RollConcentrationCheck(
            RulesetCharacter __instance,
            int saveDC,
            string damageType,
            out RollOutcome outcome)
        {
            var effectModifier = new ActionModifier();
            var modifier = GetModifier(__instance, effectModifier, damageType, AttributeDefinitions.Constitution);

            foreach (var rollSavingCheckInitiated in __instance.GetSubFeaturesByType<IRollSavingCheckInitiated>())
            {
                rollSavingCheckInitiated
                    .OnRollSavingCheckInitiated(__instance, saveDC, damageType, ref effectModifier, ref modifier);
            }

            outcome = RollOutcome.Neutral;

            __instance.EnumerateFeaturesToBrowse<ISpellCastingAffinityProvider>(
                __instance.FeaturesToBrowse, __instance.FeaturesOrigin);

            // supports mind sharpener infusion
            if (__instance.CharacterInventory != null &&
                __instance.CharacterInventory.InventorySlotsByName
                    .TryGetValue(EquipmentDefinitions.SlotTypeTorso, out var inventorySlot))
            {
                var equipedItem = inventorySlot.EquipedItem;

                if (equipedItem != null)
                {
                    foreach (var featureDefinition in equipedItem.DynamicItemProperties
                                 .Select(x => x.FeatureDefinition)
                                 .OfType<ISpellCastingAffinityProvider>()
                                 .OfType<FeatureDefinition>())
                    {
                        var featureOrigin = new FeatureOrigin(FeatureSourceType.CharacterFeature,
                            featureDefinition.Name, featureDefinition, string.Empty);

                        __instance.FeaturesToBrowse.Add(featureDefinition);
                        __instance.FeaturesOrigin.Add(featureDefinition, featureOrigin);
                    }
                }
            }

            foreach (var key in __instance.FeaturesToBrowse)
            {
                var affinityProvider = key as ISpellCastingAffinityProvider;

                if (affinityProvider is { ConcentrationAffinity: ConcentrationAffinity.CannotConcentrate })
                {
                    outcome = RollOutcome.Failure;
                    break;
                }

                if (affinityProvider is
                    { ConcentrationAffinity: ConcentrationAffinity.Advantage or ConcentrationAffinity.Disadvantage })
                {
                    effectModifier.SavingThrowAdvantageTrends.Add(
                        new TrendInfo(
                            affinityProvider.ConcentrationAffinity == ConcentrationAffinity.Advantage ? 1 : -1,
                            __instance.FeaturesOrigin[key].sourceType, __instance.FeaturesOrigin[key].sourceName,
                            __instance.FeaturesOrigin[key].source));
                }
            }

            if (outcome == RollOutcome.Failure)
            {
                return;
            }

            var rawRoll = __instance.RollDie(DieType.D20, RollContext.ConcentrationCheck, false,
                ComputeAdvantage(effectModifier.SavingThrowAdvantageTrends), out _, out _);

            var totalRoll = rawRoll + modifier;

            outcome = totalRoll < saveDC ? RollOutcome.Failure : RollOutcome.Success;

            __instance.ConcentrationCheckRolled?.Invoke(__instance, outcome, totalRoll, rawRoll, modifier, saveDC,
                effectModifier.SavingThrowModifierTrends, effectModifier.SavingThrowAdvantageTrends);
        }

        [UsedImplicitly]
        public static bool Prefix(
            RulesetCharacter __instance,
            int saveDC,
            string damageType,
            out RollOutcome outcome)
        {
            // A concentration save keeps concentration after the damage is settled; it isn't a save against that
            // damage, so bonuses tied to a damage type (Dwarven Resilience against poison, for one) don't apply to it.
            // Concentration-specific bonuses (magic affinities' concentration advantage, IRollSavingCheckInitiated)
            // still do.
            //PATCH: supports `CapConcentrationSaveDc30`: the 2024 rules cap a concentration save's DC at 30
            if (Main.Settings.CapConcentrationSaveDc30)
            {
                saveDC = Math.Min(saveDC, 30);
            }

            RollConcentrationCheck(__instance, saveDC, string.Empty, out outcome);

            return false;
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.RollConcentrationCheckFromDamage))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RollConcentrationCheckFromDamage_Patch
    {
        //PATCH: allow modifiers from items to be considered on concentration checks
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            //PATCH: make FeatureDefinitionMagicAffinity from dynamic item properties apply to repertoires
            return instructions.ReplaceEnumerateFeaturesToBrowse<FeatureDefinitionMagicAffinity>(
                "RulesetCharacter.RollConcentrationCheckFromDamage",
                EnumerateFeaturesFromItems<FeatureDefinitionMagicAffinity>);
        }
    }

    //PATCH: allow FeatureDefinitionRegeneration to be validated with IsCharacterValidHandler
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.ComputeActiveRegenerationFeatures))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class FindBestRegenerationFeature_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            //PATCH: make ISpellCastingAffinityProvider from dynamic item properties apply to repertoires
            return instructions.ReplaceEnumerateFeaturesToBrowse<FeatureDefinitionRegeneration>(
                "RulesetCharacter.FindBestRegenerationFeature", EnumerateFeatureDefinitionRegeneration);
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter),
        nameof(RulesetCharacter.CanAttackOutcomeFromAlterationMagicalEffectFail))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CanAttackOutcomeFromAlterationMagicalEffectFail_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(
            RulesetCharacter __instance,
            out bool __result,
            List<EffectForm> effectForms,
            int totalAttack)
        {
            __result = CanAttackOutcomeFromAlterationMagicalEffectFail(__instance, effectForms, totalAttack);

            return false;
        }

        //PATCH: allow AddProficiencyBonus to be considered on attribute modifiers used on reaction attacks
        private static bool CanAttackOutcomeFromAlterationMagicalEffectFail(
            RulesetCharacter __instance,
            // ReSharper disable once ParameterTypeCanBeEnumerable.Local
            List<EffectForm> effectForms,
            int totalAttack)
        {
            foreach (var feature in effectForms
                         .Where(effectForm => effectForm.FormType == EffectForm.EffectFormType.Condition &&
                                              effectForm.ConditionForm.Operation ==
                                              ConditionForm.ConditionOperation.Add).SelectMany(effectForm =>
                             effectForm.ConditionForm.ConditionDefinition.Features))
            {
                if (feature is not FeatureDefinitionAttributeModifier
                    {
                        ModifiedAttribute: AttributeDefinitions.ArmorClass
                    } attributeModifier ||
                    (attributeModifier.ModifierOperation != AttributeModifierOperation.Additive &&
                     attributeModifier.ModifierOperation != AttributeModifierOperation.AddProficiencyBonus))
                {
                    continue;
                }

                var currentValue = __instance.RefreshArmorClass(dryRun: true, dryRunFeature: feature).CurrentValue;

                __instance.GetAttribute(AttributeDefinitions.ArmorClass).ReleaseCopy();

                if (currentValue <= totalAttack)
                {
                    continue;
                }

                return true;
            }

            return false;
        }
    }

    //PATCH: Support College of Valiance level 6 feature that won't spend a die on a failure
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.RollBardicInspirationDie))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RollBardicInspirationDie_Patch
    {
        // __instance is standard game code except for the BEGIN/END patch area
        [UsedImplicitly]
        public static bool Prefix(
            RulesetCharacter __instance,
            out int __result,
            RulesetCondition sourceCondition,
            int successDelta,
            bool forceMaxValue = false,
            bool advantage = false)
        {
            var secondRoll = -1;
            var firstRoll = DiceMaxValue[(int)sourceCondition.BardicInspirationDie];

            if (!forceMaxValue)
            {
                RollDie(sourceCondition.BardicInspirationDie,
                    advantage ? AdvantageType.Advantage : AdvantageType.None,
                    out firstRoll, out secondRoll);
            }

            __result = Mathf.Max(firstRoll, secondRoll);

            var success = __result >= Mathf.Abs(successDelta);

            __instance.BardicInspirationDieUsed?.Invoke(
                __instance, sourceCondition.BardicInspirationDie, firstRoll, secondRoll, success, advantage);

            __instance.ProcessConditionsMatchingInterruption(ConditionInterruption.BardicInspirationUsed);

            //BEGIN PATCH
            if (!success && CollegeOfValiance.IsValianceLevel6(sourceCondition.SourceGuid))
            {
                return false;
            }
            //END PATCH

            __instance.RemoveCondition(sourceCondition);

            return false;
        }
    }

    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.FindClassHoldingFeature))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class FindClassHoldingFeature_Patch
    {
        [UsedImplicitly]
        public static void Postfix(
            RulesetCharacter __instance,
            FeatureDefinition featureDefinition,
            ref CharacterClassDefinition __result)
        {
            var gameLocationCharacter = __instance.GetMySummoner();
            var rulesetCharacter = gameLocationCharacter?.RulesetCharacter ?? __instance;

            //PATCH: replaces feature holding class with one provided by custom interface
            //used for features that are not granted directly through class but need to scale with class levels
            var classHolder = featureDefinition.GetFirstSubFeatureOfType<ClassHolder>()?.Class;

            if (!classHolder)
            {
                return;
            }

            // Only override if the character actually has levels in the class, to prevent errors
            var levels = rulesetCharacter.GetClassLevel(classHolder);

            if (levels > 0)
            {
                __result = classHolder;
            }
        }
    }

    //PATCH: implements a better algorithm on SpendSpellSlot to support more than 1 affinity that preserves slot roll
    [HarmonyPatch(typeof(RulesetCharacter), nameof(RulesetCharacter.SpendSpellSlot))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class SpendSpellSlot_Patch
    {
        // spell casts that use a repertoire (for its save DC and attack bonus) but spend no slot from it
        internal static readonly ConditionalWeakTable<RulesetEffectSpell, object> CastsWithoutSlot = new();

        [UsedImplicitly]
        public static bool Prefix(RulesetCharacter __instance, RulesetEffectSpell activeSpell)
        {
            //PATCH: The Shift state registered for this cast is taken here, whatever ends up paying, so a cast
            //that spends no slot (marked free, slot kept by the roll, a free cast) can't leave it for a later one.
            var shift = SpellPointsContext.TakeShift(__instance);

            // a cast marked as spending no slot pays nothing and rolls nothing
            if (SpellPointsContext.GetExplicitPayment(__instance, activeSpell) ==
                SpellPointsContext.ExplicitPayment.FreeCast)
            {
                __instance.AccountUsedMagicAndPower(activeSpell.SlotLevel);

                return false;
            }

            FeatureDefinition preserveSlotThresholdFeature = null;
            var preserveSlotThreshold = int.MaxValue;

            var effectLevel = activeSpell.EffectLevel;

            if (effectLevel > 0)
            {
                foreach (var featureDefinition in __instance
                             .FeaturesByType<ISpellCastingAffinityProvider>()
                             .Where(featureDefinition =>
                                 featureDefinition.PreserveSlotRoll &&
                                 featureDefinition.PreserveSlotLevelCap >= effectLevel))
                {
                    preserveSlotThreshold =
                        Math.Min(preserveSlotThreshold, featureDefinition.PreserveSlotThreshold);
                    preserveSlotThresholdFeature = (FeatureDefinition)featureDefinition;
                }

                var rolledValue = 0;

                if (preserveSlotThreshold != int.MaxValue)
                {
                    rolledValue = RollDie(DieType.D20, AdvantageType.None, out _, out _);
                }

                if (rolledValue >= preserveSlotThreshold)
                {
                    var caster = GameLocationCharacter.GetFromActor(__instance);

                    if (caster != null)
                    {
                        EffectHelpers.StartVisualEffect(
                            caster, caster, LesserRestoration, EffectHelpers.EffectType.Caster);
                    }

                    __instance.SpellSlotPreserved?.Invoke(__instance, preserveSlotThresholdFeature, rolledValue);
                }
                else
                {
                    //PATCH: the cast is paid by what SpellPointsContext says pays for it. The question is asked
                    //only here, after the roll to keep the slot failed, so a kept slot uses up no free cast.
                    switch (SpellPointsContext.GetExplicitPayment(__instance, activeSpell))
                    {
                        //PATCH: supports Wizard Spell Mastery and Signature Spells
                        case SpellPointsContext.ExplicitPayment.SpellMastery:
                            Level20Context.WizardSpellMastery.UseFreeCast(__instance);

                            return false;
                        case SpellPointsContext.ExplicitPayment.SignatureSpells:
                            Level20Context.WizardSignatureSpells.UseFreeCast(__instance, activeSpell);

                            return false;
                        // the spell list pays: with its own slots, a pact slot, shared slots or spell points
                        case SpellPointsContext.ExplicitPayment.None:
                            //PATCH: a cast of the explicit pact slot choice spends a pact slot, whatever Shift, the
                            // "pact slots first" setting or the payer rule say; with none left it spends nothing (the
                            // payment check refuses such a cast before it starts)
                            if (PactChoiceContext.IsPactCast(activeSpell))
                            {
                                if (__instance.GetOriginalHero() is { } pactHero &&
                                    SharedSpellsContext.HasPactSlotLeft(pactHero))
                                {
                                    SpellPointsContext.BeginPactOnlySpend();

                                    try
                                    {
                                        SpellPointsContext.SpendSlotForCast(activeSpell, shift);
                                    }
                                    finally
                                    {
                                        SpellPointsContext.EndPactOnlySpend();
                                    }
                                }

                                break;
                            }

                            SpellPointsContext.SpendSlotForCast(activeSpell, shift);

                            break;
                        // An item, an invocation and Mystic Arcanum are spent by the game before it calls this
                        // method (CharacterActionCastSpell.SpendMagicEffectUses, RulesetCharacter.CastSpell), and
                        // a spell without a spell list has no slot to spend.
                    }
                }
            }

            __instance.AccountUsedMagicAndPower(activeSpell.SlotLevel);

            return false;
        }
    }
}
