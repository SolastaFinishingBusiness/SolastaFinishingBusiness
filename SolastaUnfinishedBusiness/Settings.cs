using System;
using System.Collections.Generic;
using System.Xml.Serialization;
using SolastaUnfinishedBusiness.Api.Infrastructure;
using SolastaUnfinishedBusiness.Displays;
using SolastaUnfinishedBusiness.Models;
using SolastaUnfinishedBusiness.Models.TranslationServices;
using UnityModManagerNet;

namespace SolastaUnfinishedBusiness;

public sealed class Core;

public enum TagType
{
    QoL,
    T2014,
    T2024,
    Roleplay
}

[AttributeUsage(AttributeTargets.Property)]
public class Tag : Attribute
{
    public TagType Type { get; set; }
}

[Serializable]
[XmlRoot(ElementName = "Settings")]
public class Settings : UnityModManager.ModSettings
{
    //
    // UI Saved State
    //

    public int DisplayModMessage { get; set; }
    public int EnableDiagsDump { get; set; }
    public int SelectedTab { get; set; }

    //
    // SETTINGS UI TOGGLES
    //

    public bool DisplayMultiplayerToggle { get; set; }
    public bool DisplayTabletop2024 { get; set; }
    public bool DisplayTabletopToggle { get; set; }
    public bool DisplayRacesToggle { get; set; }
    public bool DisplaySubracesToggle { get; set; }
    public bool DisplayBackgroundsToggle { get; set; }
    public bool DisplayFeatsToggle { get; set; }
    public bool DisplayFeatGroupsToggle { get; set; }
    public bool DisplayFightingStylesToggle { get; set; }
    public bool DisplayInvocationsToggle { get; set; }
    public bool DisplayMetamagicToggle { get; set; }
    public bool DisplayItemsGeneralToggle { get; set; }
    public bool DisplayCraftingToggle { get; set; }
    public bool DisplayItemsToggle { get; set; }
    public bool DisplayBackgroundsAndRacesGeneralToggle { get; set; }
    public bool DisplayProficienciesGeneralToggle { get; set; }
    public bool DisplaySpellsGeneralToggle { get; set; }
    public bool DisplaySubClassesGeneralToggle { get; set; }
    public SerializableDictionary<string, bool> DisplayKlassToggle { get; set; } = [];
    public SerializableDictionary<string, bool> DisplaySpellListsToggle { get; set; } = [];

    //
    // SETTINGS HIDDEN ON UI
    //

    public List<string> DefaultPartyHeroes { get; } = [];
    public bool EnableCtrlClickOnlySwapsMainHand { get; set; } = true;
    public bool EnableDisplaySorceryPointBoxSorcererOnly { get; set; } = true;
    public bool EnableLevelUpFeaturesSelection { get; set; } = true;
    public bool EnableSameWidthFeatSelection { get; set; } = true;
    public bool EnableSameWidthInvocationSelection { get; set; } = true;
    public bool EnableSortingFightingStyles { get; set; } = true;
    public bool EnableSortingSubclasses { get; set; } = true;
    public bool FixAsianLanguagesTextWrap { get; set; } = true;
    public bool KeepCharactersPanelOpenAndHeroSelectedAfterLevelUp { get; set; } = true;
    public bool DisableStreamlinedMultiLevelUp { get; set; } = true;

    //
    // Gameplay - General
    //

    public bool EnablePcgRandom { get; set; }
    public bool EnableCustomPortraits { get; set; } = true;
    public bool DisableMultilineSpellOffering { get; set; }
    public bool CastingPanelSlotsRowAtBottom { get; set; } = true;
    public bool DisableUnofficialTranslations { get; set; } = true; 
    public bool WideScreenBattleUI { get; set; } = true;
    [Tag(Type = TagType.T2024)] public bool Use2024Feats { get; set; }

    //
    // Gameplay - Rules
    //

    public bool EnableEpicPointsAndArray { get; set; }
    [Tag(Type = TagType.T2014)] public bool EnableLevel20 { get; set; }
    [Tag(Type = TagType.T2014)] public bool EnableMulticlass { get; set; }
    public int MaxAllowedClasses { get; set; } = MulticlassContext.DefaultClasses;
    public bool DisplayAllKnownSpellsDuringLevelUp { get; set; }
    public bool DisplayPactSlotsOnSpellSelectionPanel { get; set; }
    public bool EnableMinInOutAttributes { get; set; }
    public bool AlwaysSpendPactSlotsFirst { get; set; }
    [Tag(Type = TagType.QoL)] public bool EnableActionSwitching { get; set; }
    [Tag(Type = TagType.T2014)] public bool DontEndTurnAfterReady { get; set; }
    [Tag(Type = TagType.T2014)] public bool EnableProneAction { get; set; }
    [Tag(Type = TagType.T2014)] public bool EnableGrappleAction { get; set; }
    [Tag(Type = TagType.T2014)] public bool EnableHelpAction { get; set; }
    public bool EnableRespecAction { get; set; }
    public bool EnableLevelDownAction { get; set; } = true;
    [Tag(Type = TagType.T2014)] public bool InfusionsOnlyOnNonMagicalItems { get; set; }
    [Tag(Type = TagType.T2014)] public bool InfusionSlotsReturnOnLongRestOnly { get; set; }
    [Tag(Type = TagType.T2014)] public bool EnableUnarmedMainAttackAction { get; set; }
    public bool EnableUnlimitedInventoryActions { get; set; }
    [Tag(Type = TagType.T2014)] public bool UseOfficialAdvantageDisadvantageRules { get; set; }
    public bool UseAlternateSpellPointsSystem { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableSmiteSpells2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool UseWeaponMasterySystem { get; set; }
    [Tag(Type = TagType.T2024)] public bool UseWeaponMasterySystemAddWeaponTag { get; set; }
    public bool UseWeaponMasteryMonkWayOfBlade { get; set; }
    public bool UseWeaponMasterySystemAddCleaveDamage { get; set; }
    public bool UseWeaponMasterySystemFlurryTriggersMastery { get; set; }
    public bool UseWeaponMasterySystemNickExtraAttackTriggersMastery { get; set; }
    public bool UseWeaponMasterySystemNickDualFlurry { get; set; }
    public bool UseWeaponMasterySystemPushSave { get; set; }
    public bool WeaponMasterySystemCustomizeToggle { get; set; }
    public SerializableDictionary<string, Tabletop2024Context.MasteryProperty> WeaponMasteryCustom { get; set; } = [];
    public bool UseOfficialFlankingRules { get; set; }
    public bool UseMathFlankingRules { get; set; }
    public bool UseOfficialFlankingRulesAlsoForReach { get; set; }
    public bool UseOfficialFlankingRulesAlsoForRanged { get; set; }
    public bool UseOfficialFlankingRulesButAddAttackModifier { get; set; }
    [Tag(Type = TagType.T2014)] public bool UseOldOfficialFlankingRules { get; set; }
    public bool EnableInitiativeRollOnEveryRoundStart { get; set; }
    [Tag(Type = TagType.T2014)] public bool BlindedConditionDontAllowAttackOfOpportunity { get; set; }
    [Tag(Type = TagType.T2014)] public bool UseOfficialLightingObscurementAndVisionRules { get; set; }
    [Tag(Type = TagType.T2014)] public bool EnableChanceToPerceiveCloseRange { get; set; }
    public bool SyncAiPerceptionChecks { get; set; } = true;

    // Re-light the creatures in an area when Darkness, Fog Cloud, smoke or another heavily obscuring cloud appears,
    // moves or ends (GameLocationVisibilityManagerPatcher.TolopologyChanged_Patch). On by default: it fixes a gap in the
    // game, where a creature standing still with no light nearby keeps its old lighting state.
    public bool RefreshLightingWhenObscurementChanges { get; set; } = true;
    [Tag(Type = TagType.T2014)] public bool OfficialObscurementRulesInvisibleCreaturesCanBeTarget { get; set; }
    [Tag(Type = TagType.T2014)] public bool OfficialObscurementRulesCancelAdvDisPairs { get; set; }
    public bool OfficialObscurementRulesHeavilyObscuredAsProjectileBlocker { get; set; }
    public bool OfficialObscurementRulesMagicalDarknessAsProjectileBlocker { get; set; }
    [Tag(Type = TagType.T2014)] public bool OfficialObscurementRulesTweakMonsters { get; set; }
    [Tag(Type = TagType.T2014)] public bool StealthDoesNotBreakWithSubtle { get; set; }
    [Tag(Type = TagType.T2014)] public bool StealthBreaksWhenAttackHits { get; set; }
    [Tag(Type = TagType.T2014)] public bool StealthBreaksWhenAttackMisses { get; set; }
    public bool StealthBreaksWhenMoving { get; set; }
    [Tag(Type = TagType.T2014)] public bool StealthRollForBreak { get; set; }
    public bool StealthBreaksWhenCastingMaterial { get; set; }
    [Tag(Type = TagType.T2014)] public bool StealthBreaksWhenCastingVerbose { get; set; }
    public bool StealthBreaksWhenCastingSomatic { get; set; }
    [Tag(Type = TagType.T2014)] public bool AccountForAllDiceOnSavageAttack { get; set; }
    [Tag(Type = TagType.T2014)] public bool AddDexModifierToEnemiesInitiativeRoll { get; set; }
    [Tag(Type = TagType.T2014)] public bool EnemiesAlwaysRollInitiative { get; set; }
    public bool AllowFlightSuspend { get; set; }
    public bool FlightSuspendWingedBoots { get; set; }
    [Tag(Type = TagType.T2014)] public bool EnablePullPushOnVerticalDirection { get; set; }

    // Issue #160: with pushes working up and down, an upward push that meets a ceiling (a roof, the flying height
    // limit, the top of the map) carries on level for the rest of its distance instead of stopping there. Read for
    // every push as it is worked out (MotionContext), so it needs no restart. On by default, also for a settings
    // file saved before it existed.
    public bool PushSlidesAlongCeiling
    {
        get => _pushSlidesAlongCeiling;
        set
        {
            _pushSlidesAlongCeiling = value;
            MultiplayerSessionContext.CeilingSlideChanged(this);
        }
    }

    private bool _pushSlidesAlongCeiling = true;

    // Issue #33: a creature pushed or pulled more than once in a cast is moved each time (Repelling Blast once per
    // Eldritch Blast beam). Off: as the game does it, where only the first push of a cast moves the creature. On by
    // default.
    public bool PushOrPullOncePerHit { get; set; } = true;

    // Issue #163: Spiritual Weapon, Arcane Sword and Soul Blade's pact weapon move through walls and solid
    // obstacles, and may stop inside them (SpectralWeaponContext). Off: the game's own movement, except that a weapon
    // already inside solid may still move out. On by default.
    public bool SpectralWeaponsMoveThroughWalls
    {
        get => _spectralWeaponsMoveThroughWalls;
        set
        {
            _spectralWeaponsMoveThroughWalls = value;
            MultiplayerSessionContext.SpectralMovementRuleChanged(this);
        }
    }

    private bool _spectralWeaponsMoveThroughWalls = true;
    public bool CombineConcentrationChecks { get; set; } = true;
    public bool NoConcentrationChecksFromWildShapeDamage { get; set; }
    public bool NoConcentrationChecksFromTemporaryHitPoints { get; set; }
    [Tag(Type = TagType.T2024)] public bool CapConcentrationSaveDc30 { get; set; }

    // Issues #37 and #39: a creature that the pushes and pulls of one action (a spell, a power, an attack with its
    // riders, a shove) move over a drop falls only after that action's last move, from where it then is. Off: it
    // falls as soon as a move leaves it without footing, as the game does it. On by default. Issue #37 built it for
    // Eldritch Blast only; the name is kept so players' saved choice carries over.
    public bool DeferFallDuringEldritchBlastMoves { get; set; } = true;

    // Issue #159: Misty Step and Dimension Door may pick a cell in the air within their range (aimed with the game's
    // height targeting). A creature that arrives there and can't fly or levitate falls once the cast has finished, by
    // the game's own footing check and fall. Off: both spells only reach ground cells, as the game has it. On by
    // default. Each multiplayer cast captures the room rule when its action starts.
    public bool AllowMistyStepAndDimensionDoorIntoAir
    {
        get => _allowMistyStepAndDimensionDoorIntoAir;
        set
        {
            _allowMistyStepAndDimensionDoorIntoAir = value;
            MultiplayerSessionContext.AirTeleportRuleChanged(this);
        }
    }

    private bool _allowMistyStepAndDimensionDoorIntoAir = true;
    [Tag(Type = TagType.T2014)] public bool FullyControlConjurations { get; set; }
    public bool EnableHigherGroundRules { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableSurprisedToEnforceDisadvantage { get; set; }
    [Tag(Type = TagType.T2014)] public bool EnableTeleportToRemoveRestrained { get; set; }
    public bool EnableCharactersOnFireToEmitLight { get; set; }
    [Tag(Type = TagType.T2014)] public bool ColdResistanceAlsoGrantsImmunityToChilledCondition { get; set; }
    [Tag(Type = TagType.T2014)] public bool ColdImmunityAlsoGrantsImmunityToChilledAndFrozenCondition { get; set; }
    public int SenseNormalVisionRangeMultiplier { get; set; } = 1;
    public int CriticalHitModeAllies { get; set; }
    public int CriticalHitModeEnemies { get; set; }
    public int CriticalHitModeNeutral { get; set; }

    #region "Roleplay Settings"

    [Tag(Type = TagType.Roleplay)] public bool ModifyJumpRulesForArmorAndEncumberance { get; set; }
    [Tag(Type = TagType.Roleplay)] public bool ModifyThrowingRulesForStrength { get; set; }

    [Tag(Type = TagType.Roleplay)] public bool EnableDamageOnFailedJumpCheck { get; set; }

    #endregion

    public bool EnableCriticalHitsMissesAt10 { get; set; }

    //
    // Logging (its own menu tab; the switch turns all of these off, and none of them changes the game)
    public bool EnableAdditionalLogging { get; set; } = true;
    public bool LogObjectIdRecords { get; set; } = true;
    public bool LogStaleEffectChecks { get; set; } = true;
    public bool LogPerception { get; set; } = true;
    public bool LogAiMoves { get; set; } = true;
    public bool LogEncounterPopup { get; set; } = true;
    public bool LogForcedMovement { get; set; } = true;
    public bool LogAreaTurnLimit { get; set; }
    public bool LogAreaShades { get; set; } = true;

    // Gameplay - Multiplayer
    //

    // only fixes for vanilla behavior are toggles; fixes for bugs that come from this mod are always applied
    public bool MultiplayerDeterministicStandAgainstTheTide { get; set; } = true;
    public bool MultiplayerDeterministicHitCounting { get; set; } = true;
    public bool MultiplayerEnemyTurnSpeedUp { get; set; } = true;
    public bool MultiplayerEnableDesyncDetection { get; set; } = true;
    public bool MultiplayerEnableStateFingerprint { get; set; } = true;
    public bool MultiplayerOfferHostResync { get; set; } = true;
    public bool MultiplayerEnableTickBufferTuning { get; set; } = true;
    public bool MultiplayerFlushCommandsImmediately { get; set; } = true;
    public bool MultiplayerPingBasedTickBuffer { get; set; } = true;
    public bool MultiplayerPingVisibleToHostOnly { get; set; }
    public int MultiplayerFpsVisibility { get; set; } = (int)MultiplayerFpsContext.Visibility.HostSeesAllOthersOwn;
    public bool MultiplayerShowFpsOverlay { get; set; } = true;
    public int MultiplayerInitialTickBuffer { get; set; } = MultiplayerContext.DefaultInitialTickBuffer;
    public int MultiplayerMinimumTickBuffer { get; set; } = MultiplayerContext.DefaultMinimumTickBuffer;
    public int MultiplayerSecondsBeforeLowerTickBuffer { get; set; } =
        MultiplayerContext.DefaultSecondsBeforeLowerTickBuffer;
    public bool MultiplayerAllowCharactersToOverlapOutOfCombat { get; set; } = true;
    public bool MultiplayerAllowAlliesToPassThroughInCombat { get; set; } = true;
    public bool MultiplayerSpreadOverlappedCharacters { get; set; } = true;
    public bool MultiplayerRequireApprovalForTimeConsumingActions { get; set; } = true;
    public bool MultiplayerApprovalSkipActionsOfTenMinutesOrLess { get; set; } = true;
    public bool MultiplayerAllowPlayersToStartRests { get; set; } = true;

    //
    // Gameplay - Campaigns
    //

    public bool NoExperienceOnLevelUp { get; set; }
    public bool OverrideMinMaxLevel { get; set; }
    public bool AllowShortRestWithPartySpreadOut { get; set; }
    public bool CombineWaitWithLongRest { get; set; } = true;
    public bool GatherPartyForCampfireRest { get; set; } = true;
    public bool FasterTimeEnemyTurnButton { get; set; } = true;
    public bool EnemyTurnSpeedUpByDefault { get; set; }
    public float FasterTimeModifier { get; set; } = CampaignsDisplay.DefaultFastTimeModifier;
    public int MultiplyTheExperienceGainedBy { get; set; } = 100;
    public int OverridePartySize { get; set; } = ToolsContext.GamePartySize;
    public bool AllowAllPlayersOnNarrativeSequences { get; set; }
    public bool DisableCutsceneHeightOrderSmallParties { get; set; }
    public bool AddPickPocketableLoot { get; set; }
    public bool PickPocketNonHostiles { get; set; }
    public bool EnemySpellcastersDropScribedSpellbooks { get; set; }
    public bool AltOnlyHighlightItemsInPartyFieldOfView { get; set; }
    [Tag(Type = TagType.QoL)] public bool EnableAdditionalIconsOnLevelMap { get; set; }
    public bool HideExitsAndTeleportersGizmosIfNotDiscovered { get; set; }
    public bool EnableOutOfCombatTargetingSightLines { get; set; }
    public bool EnableLogDialoguesToConsole { get; set; }
    public bool EnableSpeech { get; set; }
    public bool EnableSpeechOnNpcs { get; set; }
    public bool ForceModSpeechOnNpcs { get; set; }
    public int SpeechChoice { get; set; }
    public SerializableDictionary<int, (string, float)> SpeechVoices { get; set; } = [];
    public float SpeechVolume { get; set; }
    public bool FixGameVolume { get; set; }
    public bool EnableHeroWithBestProficiencyToRollChoice { get; set; }
    public bool MarkInvisibleTeleportersOnLevelMap { get; set; }
    public bool EnableAlternateVotingSystem { get; set; }
    public bool EnableSumD20OnAlternateVotingSystem { get; set; }
    [Tag(Type = TagType.QoL)] public bool AllowMoreRealStateOnRestPanel { get; set; }
    [Tag(Type = TagType.QoL)] public bool EnableStatsOnHeroTooltip { get; set; }
    // read from this computer's own settings (MultiplayerSessionContext.SettingsToSave), never from the host's copy
    [Tag(Type = TagType.QoL)] public bool EnableHeroCardOnMapHover { get; set; } = true;
    public bool EnableAdditionalBackstoryDisplay { get; set; }
    public bool EnableExtendedProficienciesPanelDisplay { get; set; }
    public bool HideMonsterHitPoints { get; set; }
    public bool RemoveBugVisualModels { get; set; }
    [Tag(Type = TagType.QoL)] public bool ShowButtonWithControlledMonsterInfo { get; set; }

    // Battle
    public bool DontFollowCharacterInBattle { get; set; }
    public bool EnableElevationCameraToStayAtPosition { get; set; }
    public bool NeverMoveCameraOnEnemyTurn { get; set; }
    public bool EnableAllyMovementToWalls { get; set; } = true;
    public bool EnableCancelEditOnRightMouseClick { get; set; }
    public int DontFollowMargin { get; set; } = 5;
    public int GridSelectedColor { get; set; } = 1;
    public int MovementGridWidthModifier { get; set; } = 100;
    public int OutlineGridWidthModifier { get; set; } = 100;
    public int OutlineGridWidthSpeed { get; set; } = 100;
    [Tag(Type = TagType.QoL)] public bool EnableDistanceOnTooltip { get; set; }
    [Tag(Type = TagType.QoL)] public bool ShowMotionFormPreview { get; set; }
    [Tag(Type = TagType.QoL)] public bool ShowLastingAreaNotice { get; set; } = true;
    [Tag(Type = TagType.QoL)] public bool ScaleLastingAreaVisuals { get; set; } = true;

    // Display choices of the lasting area panels, each read from this computer's own settings
    // (MultiplayerSessionContext.SettingsToSave), never from the host's copy: see LastingAreaFilter.
    public bool SmartLastingAreaContext { get; set; } = true;
    public bool SmartLastingAreasOnEnemies { get; set; } = true;
    public bool SmartLastingAreasOnAllies { get; set; }
    public bool SmartLastingAreasOnMover { get; set; } = true;
    public bool HideLastingAreaPanels { get; set; }

    // With HideLastingAreaPanels off: the areas' outlines are drawn without their panels (LastingAreaFilter.Mode).
    public bool ShowLastingAreaOutlinesOnly { get; set; }

    // Where the area panels stand (LastingAreaFilter.Placement): 0 docked at the screen's left edge, 1 docked for the
    // short view and beside the pointer for the detailed view (the default), 2 beside the pointer.
    public int LastingAreaPlacement { get; set; } = (int)LastingAreaLayoutRules.Placement.DockedShortView;
    public int HighContrastTargetingAoeSelectedColor { get; set; }
    public int HighContrastTargetingSingleSelectedColor { get; set; }

    // Formation
    public int FormationGridSelectedSet { get; set; } = -1;

    public int[][][] FormationGridSets { get; set; } =
    [
        [
            new int[CampaignsContext.GridSize], new int[CampaignsContext.GridSize], new int[CampaignsContext.GridSize],
            new int[CampaignsContext.GridSize], new int[CampaignsContext.GridSize]
        ],
        [
            new int[CampaignsContext.GridSize], new int[CampaignsContext.GridSize], new int[CampaignsContext.GridSize],
            new int[CampaignsContext.GridSize], new int[CampaignsContext.GridSize]
        ],
        [
            new int[CampaignsContext.GridSize], new int[CampaignsContext.GridSize], new int[CampaignsContext.GridSize],
            new int[CampaignsContext.GridSize], new int[CampaignsContext.GridSize]
        ],
        [
            new int[CampaignsContext.GridSize], new int[CampaignsContext.GridSize], new int[CampaignsContext.GridSize],
            new int[CampaignsContext.GridSize], new int[CampaignsContext.GridSize]
        ],
        [
            new int[CampaignsContext.GridSize], new int[CampaignsContext.GridSize], new int[CampaignsContext.GridSize],
            new int[CampaignsContext.GridSize], new int[CampaignsContext.GridSize]
        ]
    ];

    // Merchants
    [Tag(Type = TagType.QoL)] public bool ScaleMerchantPricesCorrectly { get; set; }
    public bool StockGorimStoreWithAllNonMagicalClothing { get; set; }
    public bool StockHugoStoreWithAdditionalFoci { get; set; }
    public bool StockGorimStoreWithAllNonMagicalInstruments { get; set; }
    public bool EnableAdditionalFociInDungeonMaker { get; set; }
    public bool RestockAntiquarians { get; set; }
    public bool RestockArcaneum { get; set; }
    public bool RestockCircleOfDanantar { get; set; }
    public bool RestockTowerOfKnowledge { get; set; }

    //
    // Gameplay - Items, Crafting & Merchants
    //

    public bool AllowAnyClassToUseArcaneShieldstaff { get; set; }
    public bool IdentifyAfterRest { get; set; }
    public bool IncreaseMaxAttunedItems { get; set; }
    public bool RemoveAttunementRequirements { get; set; }
    public bool AllowAnyClassToWearSylvanArmor { get; set; }
    public bool AllowClubsToBeThrown { get; set; }
    public bool AllMagicThrownReturn { get; set; }
    [Tag(Type = TagType.T2014)] public bool UseOfficialFoodRationsWeight { get; set; }
    public bool MakeAllMagicStaveArcaneFoci { get; set; }
    [Tag(Type = TagType.T2014)] public bool FixRingOfRegenerationHealRate { get; set; }
    public bool IgnoreHandXbowFreeHandRequirements { get; set; }

    public bool LegendaryTweaksToggle { get; set; }
    public SerializableDictionary<string, int> WeaponTweakedTypes { get; set; } = [];

    [Tag(Type = TagType.T2024)] public bool EnablePotionsBonusAction2024 { get; set; }

    [Tag(Type = TagType.T2024)] public bool EnablePoisonsBonusAction2024 { get; set; }
    public bool KeepInvisibilityWhenUsingItems { get; set; }
    public bool AddCustomIconsToOfficialItems { get; set; }
    public bool DisableAutoEquip { get; set; }
    [Tag(Type = TagType.QoL)] public bool EnableInventoryFilteringAndSorting { get; set; }
    [Tag(Type = TagType.QoL)] public bool EnableInventoryTaintNonProficientItemsRed { get; set; }
    [Tag(Type = TagType.QoL)] public bool EnableInventoryTintKnownRecipesRed { get; set; }
    public bool EnableStackableAxesAndDaggers { get; set; }
    public bool EnableStackableArtItems { get; set; }
    public bool EnableVersatileAmmunitionSlots { get; set; }
    public bool EnableVersatileOffHandSlot { get; set; }
    public int SetBeltOfDwarvenKindBeardChances { get; set; } = 50;

    // Crafting
    public bool ShowCraftingRecipeInDetailedTooltips { get; set; }
    public bool ShowCraftedItemOnRecipeIcon { get; set; }
    public bool SwapCraftedItemAndRecipeIcons { get; set; }
    public bool LearnAllScrollRecipes { get; set; }
    public int RecipeCost { get; set; } = 200;
    public int TotalCraftingTimeModifier { get; set; }
    public bool AddNewWeaponsAndRecipesToShops { get; set; }
    public bool NewWeaponsAndRecipesBaseInsteadOfPrimed { get; set; }
    public bool NewWeaponsAndRecipesSimplified { get; set; }
    public bool CraftWithBaseInsteadOfPrimed { get; set; }
    public bool WarnBeforeCrafting { get; set; } = true;
    public bool AddNewScrollsToShops { get; set; }
    public bool AddNewScrollsToTreasure { get; set; }
    public List<string> CraftingInStore { get; } = [];

    //
    // Interface - Dungeon Maker
    //

    public bool EnableLoggingInvalidReferencesInUserCampaigns { get; set; }

    // How the Dungeon Maker editor's content lists, the variable picker and the campaign variables cheat panel are
    // shown (CustomUI/DungeonMakerListTools.cs): 0 the campaign's own order, 1 by name, 2 by title or type; and
    // whether that order is reversed. Set with the bar on those screens. Only what is shown changes, never the
    // campaign's lists.
    public int DungeonMakerListSort { get; set; }
    public bool DungeonMakerListSortDescending { get; set; }

    // The list of the mod's campaign commands opens by itself the first time a location, dialogue or quest editor
    // is shown in a game launch (issue #42, CustomUI/DungeonMakerCommandsPopup.cs), unless this is on. Set by the
    // list's "Hide this from now on" button, and from Mod UI > Dungeon Maker; the editors' "?" button opens the
    // list either way.
    public bool DungeonMakerHideCommandsPopup { get; set; }

    // The editors' help while a variable name or a command's value is typed, or the pointer is on a variable row,
    // each on by default: CommandHints is what a name does, ErrorHints the warning that nothing goes by a command's
    // value (both CustomUI/DungeonMakerNameHints.Show), NameSuggestions the list of gadget names to pick from
    // (CustomUI/DungeonMakerNameSuggestions.Show). Off hides that kind; names keep their colours, and the "?" list
    // stays.
    public bool ShowDungeonMakerCommandHints { get; set; } = true;
    public bool ShowDungeonMakerErrorHints { get; set; } = true;
    public bool ShowDungeonMakerNameSuggestions { get; set; } = true;

    // Each list's own category sort, which comes before the order above (issue #42): "list=option:direction"
    // entries separated by ';', e.g. "Monsters=HitPoints:1" (1 = descending). Read and written by
    // DungeonMakerListTools.CategoryChoice; a list that isn't there has none.
    public string DungeonMakerCategorySorts { get; set; } = string.Empty;

    // The sections themselves (the campaign editor's twelve lists, a palette's categories) in title order instead of
    // the game's; the "Categories:" toggle on those bars (issue #42).
    public bool DungeonMakerCategoriesAlphabetical { get; set; }

    // Which of those tools each screen has (Mod UI > Dungeon Maker; issue #42): a setting per page and one per
    // feature under it. A feature is there when its page and itself are on; all on by default. See
    // DungeonMakerListTools.On. The palettes have no per-list sort, the picker and the cheats panel no category order;
    // those two show one list, so their main sort and the list's own keys are one tool (Sort).
    public bool DungeonMakerEditorTools { get; set; } = true;
    public bool DungeonMakerEditorSearch { get; set; } = true;
    public bool DungeonMakerEditorPageSort { get; set; } = true;
    public bool DungeonMakerEditorCategoryOrder { get; set; } = true;
    public bool DungeonMakerEditorListSort { get; set; } = true;
    public bool DungeonMakerPickerTools { get; set; } = true;
    public bool DungeonMakerPickerSearch { get; set; } = true;
    public bool DungeonMakerPickerSort { get; set; } = true;
    public bool DungeonMakerCheatsTools { get; set; } = true;
    public bool DungeonMakerCheatsSearch { get; set; } = true;
    public bool DungeonMakerCheatsSort { get; set; } = true;
    public bool DungeonMakerPaletteTools { get; set; } = true;
    public bool DungeonMakerPaletteSearch { get; set; } = true;
    public bool DungeonMakerPalettePageSort { get; set; } = true;
    public bool DungeonMakerPaletteCategoryOrder { get; set; } = true;

    public bool AllowGadgetsAndPropsToBePlacedAnywhere { get; set; }
    public bool UnleashEnemyAsNpc { get; set; }
    public bool AddNewWeaponsAndRecipesToEditor { get; set; }
    public bool UnleashNpcAsEnemy { get; set; }
    public bool EnableVariablePlaceholdersOnTexts { get; set; }
    public bool EnableDungeonMakerModdedContent { get; set; }
    public string SelectedLanguageCode { get; set; } = TranslatorContext.English;

    //
    // Translation Service Settings
    //
    public TranslationServiceType SelectedTranslationService { get; set; } =
        TranslationServiceType.Google;

    public bool GoogleLegacyMode { get; set; }

    public string OpenAIEndpoint { get; set; } = OpenAITranslationService.DefaultEndpoint;
    public string OpenAIModel { get; set; } = OpenAITranslationService.DefaultModel;
    public float OpenAITemperature { get; set; } = OpenAITranslationService.DefaultTemperature;
    public float OpenAITopP { get; set; } = OpenAITranslationService.DefaultTopP;
    public int OpenAITopK { get; set; } = OpenAITranslationService.DefaultTopK;

    public string OpenAISystemPrompt { get; set; } =
        OpenAITranslationService.FallbackSystemPrompt;

    /// <summary>
    ///     Number of concurrent translation tasks (1-10).
    /// </summary>
    public int TranslationConcurrency { get; set; } = 1;

    //
    // Characters - Classes
    //

    public bool EnableBardScimitarSpecialization { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableBardicInspiration2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableBardCounterCharm2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableBardExpertiseOneLevelBefore2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableBardSuperiorInspiration2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableBardWordsOfCreation2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableBardMagicalSecrets2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool RemoveBardSongOfRest2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableBarbarianBrutalStrike2024 { get; set; }
    public bool EnableBarbarianFightingStyle { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableBarbarianInstinctivePounce2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableBarbarianPersistentRage2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableBarbarianPrimalKnowledge2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableBarbarianReckless2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableBarbarianRage2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableBarbarianRelentlessRage2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableClericBlessedStrikes2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableClericChannelDivinity2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableClericDivineOrder2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableClericSearUndead2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableClericToLearnDomainAtLevel3 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableDruidArchDruid2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableDruidToLearnCircleAtLevel3 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableDruidElementalFury2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableDruidMetalArmor2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableDruidPrimalOrder2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableDruidWeaponProficiency2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableDruidWildResurgence2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableDruidWildshape2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableFighterIndomitableSaving2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableFighterSkillOptions2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableFighterSecondWind2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableFighterStudiedAttacks2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableFighterTacticalMaster2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableFighterTacticalProgression2024 { get; set; }
    public bool EnableMonkAbundantKi { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableMonkBodyAndMind2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableMonkDeflectAttacks2024 { get; set; }
    public bool EnableMonkFightingStyle { get; set; }
    public bool EnableMonkHandwrapsOnGauntletSlot { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableMonkHeightenedFocus2024 { get; set; }
    public bool EnableMonkImprovedUnarmoredMovement { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableMonkSelfRestoration2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableMonkSuperiorDefense2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableMonkUncannyMetabolism2024 { get; set; }
    public bool EnableMonkKatanaSpecialization { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableMonkFocus2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableMonkMartialArts2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableMonkStunningStrike2024 { get; set; }
    public bool AddPaladinSmiteToggle { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnablePaladinAbjureFoes2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnablePaladinChannelDivinity2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnablePaladinLayOnHands2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnablePaladinRechargeLv20Feature { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnablePaladinRestoringTouch2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnablePaladinSmite2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnablePaladinSpellCastingAtLevel1 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnablePaladinAnyFightingStyle2024 { get; set; }
    public bool ShowChannelDivinityOnPortrait { get; set; }
    public bool AddHumanoidFavoredEnemyToRanger { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableRangerDeftExplorer2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableRangerExpertise2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableRangerFavoredEnemy2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableRangerNatureShroud2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableRangerPreciseHunter2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableRangerRelentlessHunter2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableRangerRelentlessHunter2024AsNoConcentration { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableRangerRoving2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableRangerSpellCastingAtLevel1 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableRangerTireless2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableRangerAnyFightingStyle2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool RemoveRangerPrimevalAwareness2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableRangerFeralSenses2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableRangerFoeSlayers2024 { get; set; }
    public bool EnableRogueScimitarSpecialization { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableRogueCunningStrike2024 { get; set; }
    public bool EnableRogueFightingStyle { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableRogueReliableTalent2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableRogueSlipperyMind2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableRogueSteadyAim2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool RemoveRogueBlindSense2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableSorcererArcaneApotheosis2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableSorcererInnateSorcery2024 { get; set; }
    [Tag(Type = TagType.T2014)] public bool EnableSorcererMagicalGuidance { get; set; }
    [Tag(Type = TagType.T2014)] public bool EnableSorcererQuickenedAction { get; set; }
    public bool HideQuickenedActionWhenMetamagicOff { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableSorcererSorcerousRestoration2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableSorcererMetamagic2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableSorcererDraconicBloodlineAC2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableSorcererOrigin2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableWarlockInvocationProgression2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableWarlockMagicalCunningAndImprovedEldritchMaster2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableWarlockToLearnPatronAtLevel3 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableWizardMemorizeSpell2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableWizardToLearnScholarAtLevel2 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableWizardToLearnSchoolAtLevel3 { get; set; }
    public bool EnableSignatureSpellsRelearn { get; set; }

    //
    // Characters - Backgrounds, Races & Subraces
    //

    [Tag(Type = TagType.T2024)] public bool EnableBackgroundASI { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableBackgroundBonusFeats { get; set; }
    public bool AddOriginFeatsToAutoLearn { get; set; }
    public bool EnableFlexibleBackgrounds { get; set; }
    public bool EnableFlexibleRaces { get; set; }
    public bool ChangeDragonbornElementalBreathUsages { get; set; }
    [Tag(Type = TagType.T2014)] public bool EnableAlternateHuman { get; set; }
    [Tag(Type = TagType.T2014)] public bool UseOfficialSmallRacesDisWithHeavyWeapons { get; set; }
    public bool DisableSenseDarkVisionFromAllRaces { get; set; }
    public bool DisableSenseSuperiorDarkVisionFromAllRaces { get; set; }
    public bool AddDarknessPerceptiveToDarkRaces { get; set; }
    [Tag(Type = TagType.T2014)] public bool RaceLightSensitivityApplyOutdoorsOnly { get; set; }
    public int RaceSliderPosition { get; set; } = ModUi.DontDisplayDescription;
    public List<string> RaceEnabled { get; } = [];
    public int SubraceSliderPosition { get; set; } = ModUi.DontDisplayDescription;
    public List<string> SubraceEnabled { get; } = [];
    public int BackgroundSliderPosition { get; set; } = ModUi.DontDisplayDescription;
    public List<string> BackgroundEnabled { get; } = [];

    //
    // Characters - Feats, Groups, Fighting Styles, Invocations and Metamagic
    //

    public bool DisableLevelPrerequisitesOnModFeats { get; set; }
    public bool DisableRacePrerequisitesOnModFeats { get; set; }
    public bool DisableCastSpellPreRequisitesOnModFeats { get; set; }
    public int TotalFeatsGrantedFirstLevel { get; set; }
    public bool EnablesAsiAndFeat { get; set; }
    public bool EnableFeatsAtEveryFourLevels { get; set; }
    public bool EnableFeatsAtEveryFourLevelsMiddle { get; set; }
    [Tag(Type = TagType.T2014)] public bool AccountForAllDiceOnFollowUpStrike { get; set; }
    public bool AllowCantripsTriggeringOnWarMagic { get; set; }
    public int FeatSliderPosition { get; set; } = ModUi.DontDisplayDescription;
    public List<string> FeatEnabled { get; } = [];
    public int FeatGroupSliderPosition { get; set; } = ModUi.DontDisplayDescription;
    public List<string> FeatGroupEnabled { get; } = [];
    public int FightingStyleSliderPosition { get; set; } = ModUi.DontDisplayDescription;
    public List<string> FightingStyleEnabled { get; } = [];
    public int InvocationSliderPosition { get; set; } = ModUi.DontDisplayDescription;
    public List<string> InvocationEnabled { get; } = [];
    public int MetamagicSliderPosition { get; set; } = ModUi.DontDisplayDescription;
    public List<string> MetamagicEnabled { get; } = [];

    //
    // Characters - Spells
    //

    public bool AllowBladeCantripsToUseReach { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnablePreparedSpellsTables2024 { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableRitualOnAllCasters2024 { get; set; }
    public bool QuickCastLightCantripOnWornItemsFirst { get; set; }
    [Tag(Type = TagType.T2014)] public bool IllusionSpellsAutomaticallyFailAgainstTrueSightInRange { get; set; }
    public bool AllowTargetingSelectionWhenCastingChainLightningSpell { get; set; }
    public bool RemoveHumanoidFilterOnHideousLaughter { get; set; }
    public bool AddBleedingToLesserRestoration { get; set; }
    [Tag(Type = TagType.T2014)] public bool BestowCurseNoConcentrationRequiredForSlotLevel5OrAbove { get; set; }
    [Tag(Type = TagType.T2014)] public bool RemoveRecurringEffectOnEntangle { get; set; }
    public bool EnableUpcastConjureElementalAndFey { get; set; }
    public bool OnlyShowMostPowerfulUpcastConjuredElementalOrFey { get; set; }
    public bool ChangeSleetStormToCube { get; set; }
    public bool UseHeightOneCylinderEffect { get; set; }
    [Tag(Type = TagType.T2014)] public bool FixEldritchBlastRange { get; set; }
    public bool ModifyGravitySlam { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableOneDndBarkskinSpell { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableOneDndChillTouchCantrip { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableOneDndBladeWardCantrip { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableOneDndDamagingSpellsUpgrade { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableOneDndHealingSpellsUpgrade { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableOneDndDivineFavorSpell { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableOneDndGuidanceSpell { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableOneDndHideousLaughterSpell { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableOneDndHuntersMarkSpell { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableOneDndLesserRestorationSpell { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableOneDndMagicWeaponSpell { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableOneDndPowerWordStunSpell { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableOneDndSpareTheDyingSpell { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableOneDndSpiderClimbSpell { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableOneDndStoneSkinSpell { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableOneDndTrueStrikeCantrip { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableOneDndWitchBoltSpell { get; set; }
    public bool SwapShineCantrip { get; set; }
    public bool AllowHasteCasting { get; set; }
    public bool AllowStackedMaterialComponent { get; set; }
    public bool EnableRelearnSpells { get; set; }
    public bool ChooseNewPreparedSpellsAtLevelUp { get; set; } = true;
    public bool AllowDisplayingOfficialSpells { get; set; }
    public bool AllowDisplayingNonSuggestedSpells { get; set; }

    public SerializableDictionary<string, int> SpellListSliderPosition { get; set; } = [];
    public SerializableDictionary<string, List<string>> SpellListSpellEnabled { get; set; } = [];

    //
    // Characters - Subclasses
    //

    public bool AllowAlliesToPerceiveRangerGloomStalkerInNaturalDarkness { get; set; }
    [Tag(Type = TagType.T2014)] public bool EnableBardHealingBalladOnLongRest { get; set; }
    public bool EnableBg3AbjurationArcaneWard { get; set; }
    public bool EnableRogueStrSaving { get; set; }
    public bool RemoveSchoolRestrictionsFromShadowCaster { get; set; }
    public bool RemoveSchoolRestrictionsFromSpellBlade { get; set; }
    public int WildSurgeDieRollThreshold { get; set; } = 2;
    [Tag(Type = TagType.T2024)] public bool SwapAbjurationSavant { get; set; }
    [Tag(Type = TagType.T2024)] public bool SwapEvocationSavant { get; set; }
    [Tag(Type = TagType.T2024)] public bool SwapEvocationPotentCantripAndSculptSpell { get; set; }
    public bool EvocationSculptSpellNoPerception { get; set; }
    [Tag(Type = TagType.T2024)] public bool EnableMartialChampion2024 { get; set; }
    public SerializableDictionary<string, int> KlassListSliderPosition { get; set; } = [];
    public SerializableDictionary<string, List<string>> KlassListSubclassEnabled { get; set; } = [];

    //
    // Encounters - General
    //

    public bool EnableEnemiesControlledByPlayer { get; set; }
    public bool EnableHeroesControlledByComputer { get; set; }

    //
    // Debug
    //

    public bool DebugDisableVerifyDefinitionNameIsNotInUse { get; set; }

#if DEBUG
    public int WildSurgeEffectDie { get; set; }
    public bool DebugLogDefinitionCreation { get; set; }
    public bool DebugLogFieldInitialization { get; set; }
    public bool DebugLogVariantMisuse { get; set; }
#endif
}
