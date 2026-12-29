using System;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Subclasses;
using SolastaUnfinishedBusiness.Subclasses.Builders;

namespace SolastaUnfinishedBusiness.Models;

internal static partial class MultiplayerSessionContext
{
    // Some switches add entries or update a previous-value cache. Only run those whose inputs
    // changed. Apply the same transitions on join, on the ordered command and on room exit.
    private static void ApplySharedChanges(Settings before)
    {
        var after = Main.Settings;
        ApplySelections(before, after);

        // Racial grants must be rebuilt before assigning the final source of ability scores.
        if (before.EnableFlexibleRaces != after.EnableFlexibleRaces)
        {
            FlexibleRacesContext.SwitchFlexibleRaces();
        }
        if (before.EnableAlternateHuman != after.EnableAlternateHuman ||
            before.TotalFeatsGrantedFirstLevel != after.TotalFeatsGrantedFirstLevel)
        {
            FeatsContext.SwitchFirstLevelTotalFeats();
        }
        // Changing the level-one feat count rebuilds Alternate Human's ASI pool too.
        if (before.EnableBackgroundASI != after.EnableBackgroundASI ||
            before.TotalFeatsGrantedFirstLevel != after.TotalFeatsGrantedFirstLevel ||
            before.EnableAlternateHuman != after.EnableAlternateHuman ||
            before.EnableFlexibleRaces != after.EnableFlexibleRaces)
        {
            Tabletop2024Context.SwitchBackgroundASI();
        }
        if (before.EnableBackgroundBonusFeats != after.EnableBackgroundBonusFeats)
        {
            Tabletop2024Context.SwitchBackgroundBonusFeats();
        }
        else if (before.AddOriginFeatsToAutoLearn != after.AddOriginFeatsToAutoLearn)
        {
            Tabletop2024Context.SwitchAddOriginFeatsToAutoLearn();
        }

        if (before.EnableFeatsAtEveryFourLevels != after.EnableFeatsAtEveryFourLevels)
        {
            FeatsContext.SwitchEveryFourLevelsFeats();
        }
        if (before.EnableFeatsAtEveryFourLevelsMiddle != after.EnableFeatsAtEveryFourLevelsMiddle)
        {
            FeatsContext.SwitchEveryFourLevelsFeats(true);
        }

        // The master switch sets all three subordinate rules itself.
        if (before.UseOfficialLightingObscurementAndVisionRules != after.UseOfficialLightingObscurementAndVisionRules)
        {
            LightingAndObscurementContext.SwitchOfficialObscurementRules();
        }
        else
        {
            Change(before.OfficialObscurementRulesTweakMonsters, after.OfficialObscurementRulesTweakMonsters,
                LightingAndObscurementContext.SwitchMonstersOnObscurementRules);
            Change(before.OfficialObscurementRulesHeavilyObscuredAsProjectileBlocker,
                after.OfficialObscurementRulesHeavilyObscuredAsProjectileBlocker,
                LightingAndObscurementContext.SwitchHeavilyObscuredOnObscurementRules);
            Change(before.OfficialObscurementRulesMagicalDarknessAsProjectileBlocker,
                after.OfficialObscurementRulesMagicalDarknessAsProjectileBlocker,
                LightingAndObscurementContext.SwitchMagicalDarknessOnObscurementRules);
        }

        if (before.UseWeaponMasterySystem != after.UseWeaponMasterySystem)
        {
            Tabletop2024Context.SwitchWeaponMastery();
        }
        if (!after.UseWeaponMasterySystem && before.UseWeaponMasterySystem ||
            before.UseWeaponMasterySystem == after.UseWeaponMasterySystem &&
            before.UseWeaponMasteryMonkWayOfBlade != after.UseWeaponMasteryMonkWayOfBlade)
        {
            Tabletop2024Context.SwitchWayOfBladeWeaponMastery();
        }

        Change(before.RecipeCost, after.RecipeCost, CraftingContext.UpdateRecipeCost);

        Change(before.EnableBarbarianBrutalStrike2024, after.EnableBarbarianBrutalStrike2024,
            Tabletop2024Context.SwitchBarbarianBrutalStrike);
        Change(before.EnableBarbarianInstinctivePounce2024, after.EnableBarbarianInstinctivePounce2024,
            Tabletop2024Context.SwitchBarbarianInstinctivePounce);
        Change(before.EnableBarbarianReckless2024, after.EnableBarbarianReckless2024,
            Tabletop2024Context.SwitchBarbarianReckless);
        Change(before.EnableBarbarianRage2024, after.EnableBarbarianRage2024,
            Tabletop2024Context.SwitchBarbarianRage);
        Change(before.EnableBarbarianRelentlessRage2024, after.EnableBarbarianRelentlessRage2024,
            Tabletop2024Context.SwitchBarbarianRelentlessRage);
        Change(before.EnableBarbarianPersistentRage2024, after.EnableBarbarianPersistentRage2024,
            Tabletop2024Context.SwitchBarbarianPersistentRage);
        Change(before.EnableBardCounterCharm2024, after.EnableBardCounterCharm2024,
            Tabletop2024Context.SwitchBardCounterCharm);
        Change(before.EnableBardExpertiseOneLevelBefore2024, after.EnableBardExpertiseOneLevelBefore2024,
            Tabletop2024Context.SwitchBardExpertiseOneLevelBefore);
        Change(before.EnableBardicInspiration2024, after.EnableBardicInspiration2024,
            Tabletop2024Context.SwitchBardBardicInspiration);
        Change(before.RemoveBardSongOfRest2024, after.RemoveBardSongOfRest2024,
            Tabletop2024Context.SwitchBardSongOfRest);
        Change(before.EnableBardMagicalSecrets2024, after.EnableBardMagicalSecrets2024,
            Tabletop2024Context.SwitchBardBardMagicalSecrets);
        Change(before.EnableBardSuperiorInspiration2024, after.EnableBardSuperiorInspiration2024,
            Tabletop2024Context.SwitchBardSuperiorInspiration);
        Change(before.EnableBardWordsOfCreation2024, after.EnableBardWordsOfCreation2024,
            Tabletop2024Context.SwitchBardWordsOfCreation);
        Change(before.EnableClericBlessedStrikes2024, after.EnableClericBlessedStrikes2024,
            Tabletop2024Context.SwitchClericBlessedStrikes);
        Change(before.EnableClericDivineOrder2024, after.EnableClericDivineOrder2024,
            Tabletop2024Context.SwitchClericDivineOrder);
        Change(before.EnableClericToLearnDomainAtLevel3, after.EnableClericToLearnDomainAtLevel3,
            Tabletop2024Context.SwitchClericDomainLearningLevel);
        Change(before.EnableClericSearUndead2024, after.EnableClericSearUndead2024,
            Tabletop2024Context.SwitchClericSearUndead);
        Change(before.EnableDruidArchDruid2024, after.EnableDruidArchDruid2024,
            Tabletop2024Context.SwitchDruidArchDruid);
        Change(before.EnableDruidElementalFury2024, after.EnableDruidElementalFury2024,
            Tabletop2024Context.SwitchDruidElementalFury);
        Change(before.EnableDruidMetalArmor2024, after.EnableDruidMetalArmor2024,
            Tabletop2024Context.SwitchDruidMetalArmor);
        Change(before.EnableDruidPrimalOrder2024, after.EnableDruidPrimalOrder2024,
            Tabletop2024Context.SwitchDruidPrimalOrder);
        Change(before.EnableDruidWeaponProficiency2024, after.EnableDruidWeaponProficiency2024,
            Tabletop2024Context.SwitchDruidWeaponProficiency);
        Change(before.EnableDruidWildResurgence2024, after.EnableDruidWildResurgence2024,
            Tabletop2024Context.SwitchDruidWildResurgence);
        Change(before.EnableDruidWildshape2024, after.EnableDruidWildshape2024,
            Tabletop2024Context.SwitchDruidWildshape);
        Change(before.EnableDruidToLearnCircleAtLevel3, after.EnableDruidToLearnCircleAtLevel3,
            Tabletop2024Context.SwitchDruidCircleLearningLevel);
        Change(before.EnableFighterIndomitableSaving2024, after.EnableFighterIndomitableSaving2024,
            Tabletop2024Context.SwitchFighterIndomitableSaving);
        Change(before.EnableFighterStudiedAttacks2024, after.EnableFighterStudiedAttacks2024,
            Tabletop2024Context.SwitchFighterStudiedAttacks);
        Change(before.EnableFighterTacticalMaster2024, after.EnableFighterTacticalMaster2024,
            Tabletop2024Context.SwitchFighterTacticalMaster);
        Change(before.EnableFighterTacticalProgression2024, after.EnableFighterTacticalProgression2024,
            Tabletop2024Context.SwitchFighterTacticalProgression);
        Change(before.EnableFighterSecondWind2024, after.EnableFighterSecondWind2024,
            Tabletop2024Context.SwitchFighterSecondWind);
        Change(before.EnableFighterSkillOptions2024, after.EnableFighterSkillOptions2024,
            Tabletop2024Context.SwitchFighterSkillOptions);
        Change(before.EnablePotionsBonusAction2024, after.EnablePotionsBonusAction2024,
            Tabletop2024Context.SwitchPotionsBonusAction);
        Change(before.EnablePoisonsBonusAction2024, after.EnablePoisonsBonusAction2024,
            Tabletop2024Context.SwitchPoisonsBonusAction);
        Change(before.EnableMonkDeflectAttacks2024, after.EnableMonkDeflectAttacks2024,
            Tabletop2024Context.SwitchMonkDeflectAttacks);
        Change(before.EnableMonkFocus2024, after.EnableMonkFocus2024,
            Tabletop2024Context.SwitchMonkFocus);
        Change(before.EnableMonkMartialArts2024, after.EnableMonkMartialArts2024,
            Tabletop2024Context.SwitchMonkMartialArts);
        Change(before.EnableMonkHeightenedFocus2024, after.EnableMonkHeightenedFocus2024,
            Tabletop2024Context.SwitchMonkHeightenedFocus);
        Change(before.EnableMonkSelfRestoration2024, after.EnableMonkSelfRestoration2024,
            Tabletop2024Context.SwitchMonkSelfRestoration);
        Change(before.EnableMonkSuperiorDefense2024, after.EnableMonkSuperiorDefense2024,
            Tabletop2024Context.SwitchMonkSuperiorDefense);
        Change(before.EnableMonkUncannyMetabolism2024, after.EnableMonkUncannyMetabolism2024,
            Tabletop2024Context.SwitchMonkUncannyMetabolism);
        Change(before.EnableMonkStunningStrike2024, after.EnableMonkStunningStrike2024,
            Tabletop2024Context.SwitchMonkStunningStrike);
        Change(before.EnableMonkBodyAndMind2024, after.EnableMonkBodyAndMind2024,
            Tabletop2024Context.SwitchMonkBodyAndMind);
        Change(before.EnablePaladinAbjureFoes2024, after.EnablePaladinAbjureFoes2024,
            Tabletop2024Context.SwitchPaladinAbjureFoes);
        Change(before.EnablePaladinLayOnHands2024, after.EnablePaladinLayOnHands2024,
            Tabletop2024Context.SwitchPaladinLayOnHand);
        Change(before.EnablePaladinRestoringTouch2024, after.EnablePaladinRestoringTouch2024,
            Tabletop2024Context.SwitchPaladinRestoringTouch);
        Change(before.EnablePaladinAnyFightingStyle2024, after.EnablePaladinAnyFightingStyle2024,
            Tabletop2024Context.SwitchPaladinAnyFightingStyle);
        Change(before.EnableRangerDeftExplorer2024, after.EnableRangerDeftExplorer2024,
            Tabletop2024Context.SwitchRangerDeftExplorer);
        Change(before.EnableRangerExpertise2024, after.EnableRangerExpertise2024,
            Tabletop2024Context.SwitchRangerExpertise);
        Change(before.EnableRangerFeralSenses2024, after.EnableRangerFeralSenses2024,
            Tabletop2024Context.SwitchRangerFeralSenses);
        Change(before.EnableRangerFoeSlayers2024, after.EnableRangerFoeSlayers2024,
            Tabletop2024Context.SwitchRangerFoeSlayers);
        Change(before.EnableRangerNatureShroud2024, after.EnableRangerNatureShroud2024,
            Tabletop2024Context.SwitchRangerNatureShroud);
        Change(before.EnableRangerPreciseHunter2024, after.EnableRangerPreciseHunter2024,
            Tabletop2024Context.SwitchRangerPreciseHunter);
        if (before.EnableRangerRelentlessHunter2024 != after.EnableRangerRelentlessHunter2024 ||
            before.EnableRangerRelentlessHunter2024AsNoConcentration != after.EnableRangerRelentlessHunter2024AsNoConcentration)
        {
            Tabletop2024Context.SwitchRangerRelentlessHunter();
        }
        Change(before.EnableRangerRoving2024, after.EnableRangerRoving2024,
            Tabletop2024Context.SwitchRangerRoving);
        Change(before.EnableRangerTireless2024, after.EnableRangerTireless2024,
            Tabletop2024Context.SwitchRangerTireless);
        Change(before.RemoveRangerPrimevalAwareness2024, after.RemoveRangerPrimevalAwareness2024,
            Tabletop2024Context.SwitchRangerPrimevalAwareness);
        Change(before.EnableRangerAnyFightingStyle2024, after.EnableRangerAnyFightingStyle2024,
            Tabletop2024Context.SwitchRangerAnyFightingStyle);
        Change(before.EnableRogueReliableTalent2024, after.EnableRogueReliableTalent2024,
            Tabletop2024Context.SwitchRogueReliableTalent);
        Change(before.EnableRogueSlipperyMind2024, after.EnableRogueSlipperyMind2024,
            Tabletop2024Context.SwitchRogueSlipperyMind);
        Change(before.EnableRogueSteadyAim2024, after.EnableRogueSteadyAim2024,
            Tabletop2024Context.SwitchRogueSteadyAim);
        Change(before.RemoveRogueBlindSense2024, after.RemoveRogueBlindSense2024,
            Tabletop2024Context.SwitchRogueBlindSense);
        Change(before.EnableRogueCunningStrike2024, after.EnableRogueCunningStrike2024,
            Tabletop2024Context.SwitchRogueCunningStrike);
        Change(before.EnableSorcererArcaneApotheosis2024, after.EnableSorcererArcaneApotheosis2024,
            Tabletop2024Context.SwitchSorcererArcaneApotheosis);
        Change(before.EnableSorcererMetamagic2024, after.EnableSorcererMetamagic2024,
            Tabletop2024Context.SwitchSorcererMetamagic);
        Change(before.EnableSorcererOrigin2024, after.EnableSorcererOrigin2024,
            Tabletop2024Context.SwitchSorcererOriginLearningLevel);
        Change(before.EnableSorcererInnateSorcery2024, after.EnableSorcererInnateSorcery2024,
            Tabletop2024Context.SwitchSorcererInnateSorcery);
        Change(before.EnableSorcererSorcerousRestoration2024, after.EnableSorcererSorcerousRestoration2024,
            Tabletop2024Context.SwitchSorcererSorcerousRestorationAtLevel5);
        Change(before.EnableSorcererDraconicBloodlineAC2024, after.EnableSorcererDraconicBloodlineAC2024,
            Tabletop2024Context.SwitchSorcererDraconicBloodlineAC);
        Change(before.EnableRitualOnAllCasters2024, after.EnableRitualOnAllCasters2024,
            Tabletop2024Context.SwitchOneDndSpellRitualOnAllCasters);
        Change(before.EnableOneDndBarkskinSpell, after.EnableOneDndBarkskinSpell,
            Tabletop2024Context.SwitchOneDndSpellBarkskin);
        Change(before.EnableOneDndChillTouchCantrip, after.EnableOneDndChillTouchCantrip,
            Tabletop2024Context.SwitchOneDndCantripChillTouch);
        Change(before.EnableOneDndBladeWardCantrip, after.EnableOneDndBladeWardCantrip,
            Tabletop2024Context.SwitchOneDndCantripBladeWard);
        Change(before.EnableOneDndDivineFavorSpell, after.EnableOneDndDivineFavorSpell,
            Tabletop2024Context.SwitchOneDndSpellDivineFavor);
        Change(before.EnableOneDndLesserRestorationSpell, after.EnableOneDndLesserRestorationSpell,
            Tabletop2024Context.SwitchOneDndSpellLesserRestoration);
        Change(before.EnableOneDndSpareTheDyingSpell, after.EnableOneDndSpareTheDyingSpell,
            Tabletop2024Context.SwitchOneDndSpellSpareTheDying);
        Change(before.EnableOneDndSpiderClimbSpell, after.EnableOneDndSpiderClimbSpell,
            Tabletop2024Context.SwitchOneDndSpellSpiderClimb);
        Change(before.EnableOneDndStoneSkinSpell, after.EnableOneDndStoneSkinSpell,
            Tabletop2024Context.SwitchOneDndSpellStoneSkin);
        Change(before.EnableOneDndGuidanceSpell, after.EnableOneDndGuidanceSpell,
            Tabletop2024Context.SwitchOneDndSpellGuidance);
        Change(before.EnableOneDndHideousLaughterSpell, after.EnableOneDndHideousLaughterSpell,
            Tabletop2024Context.SwitchOneDndSpellHideousLaughter);
        Change(before.EnableOneDndHuntersMarkSpell, after.EnableOneDndHuntersMarkSpell,
            Tabletop2024Context.SwitchOneDndSpellHuntersMark);
        Change(before.EnableOneDndMagicWeaponSpell, after.EnableOneDndMagicWeaponSpell,
            Tabletop2024Context.SwitchOneDndSpellMagicWeapon);
        Change(before.EnableOneDndPowerWordStunSpell, after.EnableOneDndPowerWordStunSpell,
            Tabletop2024Context.SwitchOneDndSpellPowerWordStun);
        Change(before.EnablePreparedSpellsTables2024, after.EnablePreparedSpellsTables2024,
            Tabletop2024Context.SwitchOneDndPreparedSpellsTables);
        Change(before.EnableOneDndWitchBoltSpell, after.EnableOneDndWitchBoltSpell,
            Tabletop2024Context.SwitchOneDndSpellWitchBolt);
        Change(before.EnableOneDndHealingSpellsUpgrade, after.EnableOneDndHealingSpellsUpgrade,
            Tabletop2024Context.SwitchOneDndHealingSpellsUpgrade);
        Change(before.EnableOneDndDamagingSpellsUpgrade, after.EnableOneDndDamagingSpellsUpgrade,
            Tabletop2024Context.SwitchOneDndDamagingSpellsUpgrade);
        Change(before.EnableWarlockMagicalCunningAndImprovedEldritchMaster2024, after.EnableWarlockMagicalCunningAndImprovedEldritchMaster2024,
            Tabletop2024Context.SwitchWarlockMagicalCunningAndImprovedEldritchMaster);
        Change(before.EnableWarlockToLearnPatronAtLevel3, after.EnableWarlockToLearnPatronAtLevel3,
            Tabletop2024Context.SwitchWarlockPatronLearningLevel);
        Change(before.EnableWarlockInvocationProgression2024, after.EnableWarlockInvocationProgression2024,
            Tabletop2024Context.SwitchWarlockInvocationsProgression);
        Change(before.EnableWizardToLearnSchoolAtLevel3, after.EnableWizardToLearnSchoolAtLevel3,
            Tabletop2024Context.SwitchWizardSchoolOfMagicLearningLevel);
        // Rebuild the school-specific features after moving the school choice. Both Savant
        // variants and the earlier Evocation feature use the final school entry level.
        Change(before.SwapAbjurationSavant, after.SwapAbjurationSavant,
            WizardAbjuration.SwapSavantAndSavant2024);
        Change(before.SwapEvocationSavant, after.SwapEvocationSavant,
            WizardEvocation.SwapSavantAndSavant2024);
        Change(before.SwapEvocationPotentCantripAndSculptSpell, after.SwapEvocationPotentCantripAndSculptSpell,
            WizardEvocation.SwapEvocationPotentCantripAndSculptSpell);
        Change(before.EnableBg3AbjurationArcaneWard, after.EnableBg3AbjurationArcaneWard,
            WizardAbjuration.ApplyArcaneWardDefinition);
        Change(before.EnableWizardToLearnScholarAtLevel2, after.EnableWizardToLearnScholarAtLevel2,
            Tabletop2024Context.SwitchWizardScholar);
        Change(before.EnableWizardMemorizeSpell2024, after.EnableWizardMemorizeSpell2024,
            Tabletop2024Context.SwitchWizardMemorizeSpell);

        Change(before.EnableBardScimitarSpecialization, after.EnableBardScimitarSpecialization,
            ClassesContext.SwitchBardScimitarSpecialization);
        Change(before.EnableBarbarianFightingStyle, after.EnableBarbarianFightingStyle,
            ClassesContext.SwitchBarbarianFightingStyle);
        Change(before.EnableMonkAbundantKi, after.EnableMonkAbundantKi,
            ClassesContext.SwitchMonkAbundantKi);
        Change(before.EnableMonkFightingStyle, after.EnableMonkFightingStyle,
            ClassesContext.SwitchMonkFightingStyle);
        Change(before.EnableMonkImprovedUnarmoredMovement, after.EnableMonkImprovedUnarmoredMovement,
            ClassesContext.SwitchMonkImprovedUnarmoredMovement);
        Change(before.EnableMonkHandwrapsOnGauntletSlot, after.EnableMonkHandwrapsOnGauntletSlot,
            ClassesContext.SwitchMonkHandwrapsGauntletSlot);
        Change(before.EnableMonkKatanaSpecialization, after.EnableMonkKatanaSpecialization,
            ClassesContext.SwitchMonkKatanaSpecialization);
        Change(before.EnableRogueFightingStyle, after.EnableRogueFightingStyle,
            ClassesContext.SwitchRogueFightingStyle);
        Change(before.EnableRogueScimitarSpecialization, after.EnableRogueScimitarSpecialization,
            ClassesContext.SwitchRogueScimitarSpecialization);
        Change(before.EnableSorcererMagicalGuidance, after.EnableSorcererMagicalGuidance,
            ClassesContext.SwitchSorcererMagicalGuidance);

        Change(before.AllowClubsToBeThrown, after.AllowClubsToBeThrown,
            CustomItemsContext.SwitchAllowClubsToBeThrown);
        Change(before.AllowAnyClassToWearSylvanArmor, after.AllowAnyClassToWearSylvanArmor,
            CustomItemsContext.SwitchUniversalSylvanArmorAndLightbringer);
        Change(before.MakeAllMagicStaveArcaneFoci, after.MakeAllMagicStaveArcaneFoci,
            CustomItemsContext.SwitchMagicStaffFoci);

        Change(before.EnablesAsiAndFeat, after.EnablesAsiAndFeat,
            FeatsContext.SwitchAsiAndFeat);

        Change(before.EnableFlexibleBackgrounds, after.EnableFlexibleBackgrounds,
            FlexibleBackgroundsContext.SwitchFlexibleBackgrounds);

        Change(before.SetBeltOfDwarvenKindBeardChances, after.SetBeltOfDwarvenKindBeardChances,
            ItemCraftingMerchantContext.SwitchSetBeltOfDwarvenKindBeardChances);
        Change(before.EnableAdditionalFociInDungeonMaker, after.EnableAdditionalFociInDungeonMaker,
            ItemCraftingMerchantContext.SwitchFociItemsDungeonMaker);
        Change(before.AllowAnyClassToUseArcaneShieldstaff, after.AllowAnyClassToUseArcaneShieldstaff,
            ItemCraftingMerchantContext.SwitchAttuneArcaneShieldstaff);
        Change(before.RestockAntiquarians, after.RestockAntiquarians,
            ItemCraftingMerchantContext.SwitchRestockAntiquarian);
        Change(before.RestockArcaneum, after.RestockArcaneum,
            ItemCraftingMerchantContext.SwitchRestockArcaneum);
        Change(before.RestockCircleOfDanantar, after.RestockCircleOfDanantar,
            ItemCraftingMerchantContext.SwitchRestockCircleOfDanantar);
        Change(before.RestockTowerOfKnowledge, after.RestockTowerOfKnowledge,
            ItemCraftingMerchantContext.SwitchRestockTowerOfKnowledge);
        Change(before.EnableStackableArtItems, after.EnableStackableArtItems,
            ItemCraftingMerchantContext.SwitchStackableArtItems);
        Change(before.EnableStackableAxesAndDaggers, after.EnableStackableAxesAndDaggers,
            ItemCraftingMerchantContext.SwitchStackableAxesAndDaggers);
        if (before.EnableVersatileAmmunitionSlots != after.EnableVersatileAmmunitionSlots ||
            before.EnableVersatileOffHandSlot != after.EnableVersatileOffHandSlot)
        {
            ItemCraftingMerchantContext.SwitchVersatileInventorySlots();
        }

        Change(before.EnableLevelDownAction, after.EnableLevelDownAction,
            LevelDownContext.SwitchLevelDown);

        Change(before.AddDarknessPerceptiveToDarkRaces, after.AddDarknessPerceptiveToDarkRaces,
            RacesContext.SwitchDarknessPerceptive);
        Change(before.ChangeDragonbornElementalBreathUsages, after.ChangeDragonbornElementalBreathUsages,
            RacesContext.SwitchDragonbornElementalBreathUsages);

        Change(before.EnableSmiteSpells2024, after.EnableSmiteSpells2024,
            SmiteSpells2024Context.ApplySmiteDefinitions);

        Change(before.AllowTargetingSelectionWhenCastingChainLightningSpell, after.AllowTargetingSelectionWhenCastingChainLightningSpell,
            SpellsContext.SwitchAllowTargetingSelectionWhenCastingChainLightningSpell);
        Change(before.RemoveHumanoidFilterOnHideousLaughter, after.RemoveHumanoidFilterOnHideousLaughter,
            SpellsContext.SwitchFilterOnHideousLaughter);
        Change(before.RemoveRecurringEffectOnEntangle, after.RemoveRecurringEffectOnEntangle,
            SpellsContext.SwitchRecurringEffectOnEntangle);
        Change(before.ChangeSleetStormToCube, after.ChangeSleetStormToCube,
            SpellsContext.SwitchChangeSleetStormToCube);
        Change(before.UseHeightOneCylinderEffect, after.UseHeightOneCylinderEffect,
            SpellsContext.SwitchUseHeightOneCylinderEffect);
        Change(before.AllowBladeCantripsToUseReach, after.AllowBladeCantripsToUseReach,
            SpellsContext.SwitchAllowBladeCantripsToUseReach);
        Change(before.AllowHasteCasting, after.AllowHasteCasting,
            SpellsContext.SwitchHastedCasing);
        Change(before.AddBleedingToLesserRestoration, after.AddBleedingToLesserRestoration,
            SpellsContext.SwitchAddBleedingToLesserRestoration);

        Change(before.RemoveSchoolRestrictionsFromShadowCaster, after.RemoveSchoolRestrictionsFromShadowCaster,
            SubclassesContext.SwitchSchoolRestrictionsFromShadowCaster);
        Change(before.RemoveSchoolRestrictionsFromSpellBlade, after.RemoveSchoolRestrictionsFromSpellBlade,
            SubclassesContext.SwitchSchoolRestrictionsFromSpellBlade);

        Change(before.FullyControlConjurations, after.FullyControlConjurations,
            Tabletop2014Context.SwitchFullyControlConjurations);
        Change(before.FixEldritchBlastRange, after.FixEldritchBlastRange,
            Tabletop2014Context.SwitchEldritchBlastRange);
        Change(before.EnableBardHealingBalladOnLongRest, after.EnableBardHealingBalladOnLongRest,
            Tabletop2014Context.SwitchBardHealingBalladOnLongRest);
        Change(before.FixRingOfRegenerationHealRate, after.FixRingOfRegenerationHealRate,
            Tabletop2014Context.SwitchRingOfRegenerationHealRate);
        Change(before.UseOfficialFoodRationsWeight, after.UseOfficialFoodRationsWeight,
            Tabletop2014Context.SwitchOfficialFoodRationsWeight);
        Change(before.EnableGrappleAction, after.EnableGrappleAction,
            Tabletop2014Context.SwitchGrappleAction);
        Change(before.EnableProneAction, after.EnableProneAction,
            Tabletop2014Context.SwitchProneAction);
        Change(before.EnableHelpAction, after.EnableHelpAction,
            Tabletop2014Context.SwitchHelpPower);
        if (before.EnablePullPushOnVerticalDirection != after.EnablePullPushOnVerticalDirection ||
            before.ModifyGravitySlam != after.ModifyGravitySlam)
        {
            Tabletop2014Context.ApplyGravitySlamDefinition();
        }

        Change(before.EnableSurprisedToEnforceDisadvantage, after.EnableSurprisedToEnforceDisadvantage,
            Tabletop2024Context.SwitchSurprisedEnforceDisadvantage);
        Change(before.EnableMartialChampion2024, after.EnableMartialChampion2024,
            Tabletop2024Context.SwitchMartialChampion);

        Change(before.EnableRespecAction, after.EnableRespecAction,
            ToolsContext.SwitchRespec);

        if (before.InfusionSlotsReturnOnLongRestOnly != after.InfusionSlotsReturnOnLongRestOnly ||
            before.InfusionsOnlyOnNonMagicalItems != after.InfusionsOnlyOnNonMagicalItems)
        {
            InventorInfusions.SwitchInfusionTargetRule();
        }

        Change(before.WildSurgeDieRollThreshold, after.WildSurgeDieRollThreshold,
            SorcerousWildMagic.SwitchWildSurgeChanceDieThreshold);

        // Spell selections and school changes must both be final before filtering the Wizard
        // list. A single Save can change a spell's membership and move it to another school.
        SpellsContext.RefreshShockArcanistSchools();
        WizardAbjuration.RefreshSavantSpells();
        WizardEvocation.RefreshSavantSpells();
        // These subclasses raise the level of spells by their school, so they follow the final schools too.
        CollegeOfLife.RefreshHeightenedSpells();
        SorcerousFieldManipulator.RefreshHeightenedSpells();

        // Local display failures must not prevent the remaining shared rule switches.
        MultiplayerContext.Guarded("refreshing room displays", () => RefreshRoomDisplays(before, after));
    }

    private static void RefreshRoomDisplays(Settings before, Settings after)
    {
        // The texts of the weapon mastery choices and relearn powers name the customized mastery.
        Tabletop2024Context.RefreshWeaponMasteryDescriptions();

        // The menu's spell lists were filtered by the settings it showed before: a client's previous host copy, or a
        // host's draft that ends with the room. A draft still being edited keeps its own filters, also an offline one
        // the menu returns to when the room is left. MenuDraft.Shared isn't read here, as it would start a draft where
        // there is none.
        SpellsContext.RecalculateDisplayedSpells((EditingHostSettings ? _hostDraft : ExistingOfflineDraft) ?? after);
        RefreshDisplays(before, after);
    }

    // Brings what is already on screen in line with display settings that are otherwise only read when their screen
    // is next opened or redrawn. Each computer shows something else, so nothing here may change a character or any
    // other game state: in particular no RefreshAll on the selected hero, who differs between the computers.
    private static void RefreshDisplays(Settings before, Settings after)
    {
        Change(before.EnableInventoryFilteringAndSorting, after.EnableInventoryFilteringAndSorting,
            InventoryManagementContext.RefreshControlsVisibility);

        if (before.GridSelectedColor != after.GridSelectedColor ||
            before.MovementGridWidthModifier != after.MovementGridWidthModifier ||
            before.OutlineGridWidthModifier != after.OutlineGridWidthModifier ||
            before.OutlineGridWidthSpeed != after.OutlineGridWidthSpeed)
        {
            CampaignsContext.UpdateMovementGrid();
        }

        Change(before.EnableStatsOnHeroTooltip, after.EnableStatsOnHeroTooltip, HeroMapCard.Refresh);

        // The character panel only unbinds the monster panel while the setting is on, so one still shown has to be
        // unbound here. Turned on, it appears when a controlled monster is next selected.
        if (before.ShowButtonWithControlledMonsterInfo && !after.ShowButtonWithControlledMonsterInfo)
        {
            CustomCharacterStatsPanel.MaybeInstance?.Unbind();
        }

        // The voices free for other speakers are those not assigned to a hero. Recomputed every time, as the
        // assignments are a dictionary, which Change would compare by reference.
        SpeechContext.UpdateAvailableVoices();

        // Only marked here: ReapplyDefinitionSwitches, which follows, redraws the character control panel. That
        // redraw also covers the Arcane Ward counter on the portrait, worked out from its setting each time.
        // Both settings decide who has the smite toggle: with the 2024 smite spells, any hero who has one ready does.
        if (before.AddPaladinSmiteToggle != after.AddPaladinSmiteToggle ||
            before.EnableSmiteSpells2024 != after.EnableSmiteSpells2024)
        {
            CampaignsContext.GameHud.MarkActionPanelsForRedraw();
        }
    }

    private static void Change<T>(T previous, T current, Action apply)
    {
        if (!EqualityComparer<T>.Default.Equals(previous, current))
        {
            apply();
        }
    }

    // The menu helpers also change visibility, spell lists and cached choices. Replaying
    // membership differences in definition-name order avoids depending on localized labels.
    private static void ApplySelections(Settings before, Settings after)
    {
        Select(BackgroundsContext.Backgrounds, before.BackgroundEnabled, after.BackgroundEnabled, BackgroundsContext.Switch);
        Select(RacesContext.Races, before.RaceEnabled, after.RaceEnabled, RacesContext.Switch);
        Select(RacesContext.Subraces, before.SubraceEnabled, after.SubraceEnabled, RacesContext.SwitchSubrace);
        Select(FeatsContext.Feats, before.FeatEnabled, after.FeatEnabled, FeatsContext.SwitchFeat);
        Select(FeatsContext.FeatGroups, before.FeatGroupEnabled, after.FeatGroupEnabled, FeatsContext.SwitchFeatGroup);
        Select(FightingStyleContext.FightingStyles, before.FightingStyleEnabled, after.FightingStyleEnabled,
            FightingStyleContext.Switch);
        Select(InvocationsContext.Invocations, before.InvocationEnabled, after.InvocationEnabled,
            InvocationsContext.SwitchInvocation);
        Select(MetamagicContext.Metamagic, before.MetamagicEnabled, after.MetamagicEnabled,
            MetamagicContext.SwitchMetamagic);

        foreach (var entry in SubclassesContext.KlassListContextTab.OrderBy(x => x.Key.Name, StringComparer.Ordinal))
        {
            var name = entry.Key.Name;
            if (before.KlassListSubclassEnabled.TryGetValue(name, out var oldList) &&
                after.KlassListSubclassEnabled.TryGetValue(name, out var newList))
            {
                Select(entry.Value.AllSubClasses, oldList, newList, entry.Value.Switch);
            }
        }

        foreach (var entry in SpellsContext.SpellListContextTab.OrderBy(x => x.Key.Name, StringComparer.Ordinal))
        {
            var name = entry.Key.Name;
            if (before.SpellListSpellEnabled.TryGetValue(name, out var oldList) &&
                after.SpellListSpellEnabled.TryGetValue(name, out var newList))
            {
                Select(SpellsContext.Spells, oldList, newList,
                    (spell, active) => entry.Value.ApplySelection(spell, active, false));
            }
        }

        foreach (var item in CustomizedWeaponTypesContext.AvailableTransforms.Keys.OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            before.WeaponTweakedTypes.TryGetValue(item.Name, out var oldIndex);
            after.WeaponTweakedTypes.TryGetValue(item.Name, out var newIndex);
            if (oldIndex != newIndex)
            {
                // SetTransform compares against the stored index before applying the model.
                after.WeaponTweakedTypes[item.Name] = oldIndex;
                CustomizedWeaponTypesContext.SetTransform(item, newIndex);
            }
        }
    }

    private static void Select<T>(IEnumerable<T> definitions, List<string> before, List<string> after,
        Action<T, bool> apply) where T : BaseDefinition
    {
        if (before.SequenceEqual(after))
        {
            return;
        }

        var changed = new HashSet<string>(before, StringComparer.Ordinal);
        changed.SymmetricExceptWith(after);
        foreach (var definition in definitions.Where(x => changed.Contains(x.Name))
                     .OrderBy(x => x.Name, StringComparer.Ordinal))
        {
            apply(definition, after.Contains(definition.Name));
        }
    }
}
