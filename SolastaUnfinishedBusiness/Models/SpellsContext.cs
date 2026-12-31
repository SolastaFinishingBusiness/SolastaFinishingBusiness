using System.Collections.Generic;
using System.Linq;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.Classes;
using SolastaUnfinishedBusiness.Displays;
using SolastaUnfinishedBusiness.Feats;
using SolastaUnfinishedBusiness.Interfaces;
using TA.AI;
using static SolastaUnfinishedBusiness.Spells.SpellBuilders;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.SpellListDefinitions;
using static ActionDefinitions;
using static RuleDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.ConditionDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.SpellDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.MonsterDefinitions;

namespace SolastaUnfinishedBusiness.Models;

internal static class SpellsContext
{
    private const string InvisibleStalkerSubspellName = "ConjureElementalInvisibleStalker";

    internal static readonly Dictionary<SpellDefinition, SpellDefinition> SpellsChildMaster = [];
    internal static readonly Dictionary<SpellListDefinition, SpellListContext> SpellListContextTab = [];

    internal static readonly SpellListDefinition EmptySpellList = SpellListDefinitionBuilder
        .Create("SpellListEmpty")
        .SetGuiPresentationNoContent(true)
        .ClearSpells()
        .FinalizeSpells(false)
        .AddToDB();

    private static readonly DecisionPackageDefinition DecisionPackageRestrained =
        AiHelpers.BuildDecisionPackageBreakFree(ConditionRestrainedByEntangle.Name);

    // ReSharper disable once InconsistentNaming
    private static readonly SortedList<string, SpellListDefinition> spellLists = [];
    private static readonly Dictionary<SpellDefinition, List<SpellListDefinition>> SpellSpellListMap = [];

    internal static readonly SpellDefinition AirBlast = BuildAirBlast();
    internal static readonly SpellDefinition AshardalonStride = BuildAshardalonStride();
    internal static readonly SpellDefinition AuraOfLife = BuildAuraOfLife();
    internal static readonly SpellDefinition AuraOfVitality = BuildAuraOfVitality();
    internal static readonly SpellDefinition BanishingSmite = BuildBanishingSmite();
    internal static readonly SpellDefinition BindingIce = BuildBindingIce();
    internal static readonly SpellDefinition BladeWard = BuildBladeWard();
    internal static readonly SpellDefinition BlessingOfRime = BuildBlessingOfRime();
    internal static readonly SpellDefinition BlindingSmite = BuildBlindingSmite();
    internal static readonly SpellDefinition BurstOfRadiance = BuildBurstOfRadiance();
    internal static readonly SpellDefinition Command = BuildCommand();
    internal static readonly SpellDefinition CorruptingBolt = BuildCorruptingBolt();
    internal static readonly SpellDefinition CausticZap = BuildCausticZap();
    internal static readonly SpellDefinition ColorBurst = BuildColorBurst();
    internal static readonly SpellDefinition DivineWrath = BuildDivineWrath();
    internal static readonly SpellDefinition ElementalInfusion = BuildElementalInfusion();
    internal static readonly SpellDefinition ElementalWeapon = BuildElementalWeapon();
    internal static readonly SpellDefinition EarthTremor = BuildEarthTremor();
    internal static readonly SpellDefinition EnduringSting = BuildEnduringSting();
    internal static readonly SpellDefinition EnsnaringStrike = BuildEnsnaringStrike();
    internal static readonly SpellDefinition FarStep = BuildFarStep();
    internal static readonly SpellDefinition MaddeningDarkness = BuildMaddeningDarkness();
    internal static readonly SpellDefinition MantleOfThorns = BuildMantleOfThorns();
    internal static readonly SpellDefinition MirrorImage = BuildMirrorImage();
    internal static readonly SpellDefinition PetalStorm = BuildPetalStorm();
    internal static readonly SpellDefinition PowerWordHeal = BuildPowerWordHeal();
    internal static readonly SpellDefinition PowerWordKill = BuildPowerWordKill();
    internal static readonly SpellDefinition PsychicLance = BuildPsychicLance();
    internal static readonly SpellDefinition PsychicWhip = BuildPsychicWhip();
    internal static readonly SpellDefinition PulseWave = BuildPulseWave();
    internal static readonly SpellDefinition SearingSmite = BuildSearingSmite();
    internal static readonly SpellDefinition SonicBoom = BuildSonicBoom();
    internal static readonly SpellDefinition StaggeringSmite = BuildStaggeringSmite();
    internal static readonly SpellDefinition SteelWhirlwind = BuildSteelWhirlwind();
    internal static readonly SpellDefinition SunlightBlade = BuildSunlightBlade();
    internal static readonly SpellDefinition Telekinesis = BuildTelekinesis();
    internal static readonly SpellDefinition ThornyVines = BuildThornyVines();
    internal static readonly SpellDefinition ThunderousSmite = BuildThunderousSmite();
    internal static readonly SpellDefinition VitriolicSphere = BuildVitriolicSphere();
    internal static readonly SpellDefinition Web = BuildWeb();
    internal static readonly SpellDefinition Wrack = BuildWrack();
    internal static readonly SpellDefinition WrathfulSmite = BuildWrathfulSmite();

    private static SpellDefinition ConjureElementalInvisibleStalker { get; set; }
    internal static List<SpellDefinition> Spells { get; private set; } = [];

    [NotNull]
    internal static SortedList<string, SpellListDefinition> SpellLists
    {
        get
        {
            if (spellLists.Count != 0)
            {
                return spellLists;
            }

            // only this sub matters for spell selection. this might change if we add additional subs to mod
            var characterSubclass = CharacterSubclassDefinitions.TraditionLight;

            var title = characterSubclass.FormatTitle();

            var featureDefinitions = characterSubclass.FeatureUnlocks
                .Select(x => x.FeatureDefinition)
                .Where(x => x is FeatureDefinitionCastSpell or FeatureDefinitionMagicAffinity);

            foreach (var featureDefinition in featureDefinitions)
            {
                switch (featureDefinition)
                {
                    case FeatureDefinitionMagicAffinity featureDefinitionMagicAffinity
                        when featureDefinitionMagicAffinity.ExtendedSpellList &&
                             !spellLists.ContainsValue(featureDefinitionMagicAffinity.ExtendedSpellList):
                        spellLists.Add(title, featureDefinitionMagicAffinity.ExtendedSpellList);

                        foreach (var spell in featureDefinitionMagicAffinity.ExtendedSpellList.SpellsByLevel.SelectMany(
                                     x => x.Spells))
                        {
                            if (!SpellSpellListMap.TryGetValue(spell, out var value))
                            {
                                value = [];
                                SpellSpellListMap.Add(spell, value);
                            }

                            value.Add(featureDefinitionMagicAffinity.ExtendedSpellList);
                        }

                        break;
                    case FeatureDefinitionCastSpell featureDefinitionCastSpell
                        when featureDefinitionCastSpell.SpellListDefinition &&
                             !spellLists.ContainsValue(featureDefinitionCastSpell.SpellListDefinition):
                        spellLists.Add(title, featureDefinitionCastSpell.SpellListDefinition);

                        foreach (var spell in featureDefinitionCastSpell.SpellListDefinition.SpellsByLevel.SelectMany(
                                     x => x.Spells))
                        {
                            if (!SpellSpellListMap.TryGetValue(spell, out var value))
                            {
                                value = [];
                                SpellSpellListMap.Add(spell, value);
                            }

                            value.Add(featureDefinitionCastSpell.SpellListDefinition);
                        }

                        break;
                }
            }

            var dbCharacterClassDefinition = DatabaseRepository.GetDatabase<CharacterClassDefinition>();

            foreach (var characterClass in dbCharacterClassDefinition)
            {
                title = characterClass.FormatTitle();

                var featureDefinitionCastSpell = characterClass.FeatureUnlocks
                    .Select(x => x.FeatureDefinition)
                    .OfType<FeatureDefinitionCastSpell>()
                    .FirstOrDefault();

                // NOTE: don't use featureDefinitionCastSpell?. which bypasses Unity object lifetime check
                if (!featureDefinitionCastSpell
                    || !featureDefinitionCastSpell.SpellListDefinition
                    || spellLists.ContainsValue(featureDefinitionCastSpell.SpellListDefinition))
                {
                    continue;
                }

                spellLists.Add(title, featureDefinitionCastSpell.SpellListDefinition);

                foreach (var spell in featureDefinitionCastSpell.SpellListDefinition.SpellsByLevel.SelectMany(
                             x => x.Spells))
                {
                    if (!SpellSpellListMap.TryGetValue(spell, out var value))
                    {
                        value = [];
                        SpellSpellListMap.Add(spell, value);
                    }

                    value.Add(featureDefinitionCastSpell.SpellListDefinition);
                }
            }

            return spellLists;
        }
    }

    internal static bool IsAllSetSelected()
    {
        return SpellListContextTab.Values.All(spellListContext => spellListContext.IsAllSetSelected);
    }

    internal static bool IsSuggestedSetSelected()
    {
        return SpellListContextTab.Values.All(spellListContext => spellListContext.IsSuggestedSetSelected);
    }

    internal static bool IsTabletopSetSelected()
    {
        return SpellListContextTab.Values.All(spellListContext => spellListContext.IsTabletopSetSelected);
    }

    internal static void SelectAllSet(bool toggle)
    {
        foreach (var spellListContext in SpellListContextTab.Values)
        {
            spellListContext.SelectAllSetInternal(toggle);
        }
    }

    internal static void SelectSuggestedSet(bool toggle)
    {
        foreach (var spellListContext in SpellListContextTab.Values)
        {
            spellListContext.SelectSuggestedSetInternal(toggle);
        }
    }

    internal static void SelectTabletopSet(bool toggle)
    {
        foreach (var spellListContext in SpellListContextTab.Values)
        {
            spellListContext.SelectTabletopSetInternal(toggle);
        }
    }

    // Works out again which spells the menu lists, from the settings the menu shows unless others are given
    internal static void RecalculateDisplayedSpells(Settings settings = null)
    {
        settings ??= MenuDraft.Shared;

        foreach (var spellListContext in SpellListContextTab.Values)
        {
            spellListContext.CalculateDisplayedSpellsInternal(settings);
        }
    }

    // Wizard selections can add Evocations to Shock Arcanist, but removing a selection
    // must never remove a spell the subclass already had independently, such as Flame Strike.
    private static readonly HashSet<SpellDefinition> OriginalShockArcanistSpells = [];

    private static void SyncShockArcanistSpell(SpellDefinition spell, bool onWizardList)
    {
        if (OriginalShockArcanistSpells.Contains(spell))
        {
            return;
        }

        if (onWizardList && spell.SchoolOfMagic == SchoolEvocation)
        {
            SpellListShockArcanist.AddSpell(spell);
            return;
        }

        foreach (var level in SpellListShockArcanist.SpellsByLevel)
        {
            level.Spells.RemoveAll(x => x == spell);
        }
    }

    // The spells a feature picks by school or effect. The game's list of all spells only has the mod spells that a class
    // list has at the moment, but such a feature also counts for a spell a hero already knows or gets another way, so
    // all the mod's spells are added here.
    internal static IEnumerable<SpellDefinition> EnumerateAllSpells()
    {
        return SpellListAllSpells.SpellsByLevel
            .SelectMany(x => x.Spells)
            .Union(Spells.Where(x => x.ContentPack == CeContentPackContext.CeContentPack));
    }

    internal static void RefreshShockArcanistSchools()
    {
        SpellDefinition[] changingSchools =
        [
            AuraOfVitality, CureWounds, Heal, HealingWord, MassCureWounds, MassHealingWord,
            PrayerOfHealing, WrathfulSmite
        ];

        foreach (var spell in changingSchools)
        {
            SyncShockArcanistSpell(spell, SpellListWizard.ContainsSpell(spell));
        }
    }

    internal static void LateLoad()
    {
        // Registration below already replays deselections from the saved Wizard list.
        OriginalShockArcanistSpells.UnionWith(SpellListShockArcanist.SpellsByLevel.SelectMany(x => x.Spells));

        // init collections
        foreach (var spellList in SpellLists.Values)
        {
            var name = spellList.Name;

            SpellListContextTab.Add(spellList, new SpellListContext(spellList));

            Main.Settings.SpellListSpellEnabled.TryAdd(name, []);
            Main.Settings.DisplaySpellListsToggle.TryAdd(name, false);
            Main.Settings.SpellListSliderPosition.TryAdd(name, 4);
        }

        var spellListInventorClass = InventorClass.SpellList;

        // MUST COME BEFORE ANY MOD REGISTERED SPELL
        foreach (var kvp in SpellSpellListMap)
        {
            RegisterSpell(kvp.Key, kvp.Value.Count, kvp.Value.ToArray());
        }

        // cantrips
        RegisterSpell(AirBlast, 0, SpellListDruid, SpellListSorcerer, SpellListWizard);
        RegisterSpell(BladeWard, 0, SpellListBard, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildBoomingBlade(), 0, SpellListSorcerer, SpellListWarlock, SpellListWizard,
            spellListInventorClass);
        RegisterSpell(BurstOfRadiance, 0, SpellListCleric);
        RegisterSpell(BuildCreateBonfire(), 0, SpellListDruid, SpellListSorcerer, SpellListWarlock, SpellListWizard,
            spellListInventorClass);
        RegisterSpell(EnduringSting, 0, SpellListWizard);
        RegisterSpell(BuildIlluminatingSphere(), 0, SpellListBard, SpellListSorcerer, SpellListWizard);
        RegisterSpell(BuildInfestation(), 0, SpellListDruid, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildLightningLure(), 0, SpellListSorcerer, SpellListWarlock, SpellListWizard,
            spellListInventorClass);
        //RegisterSpell(BuildMagicStone(), 0, SpellListDruid, SpellListWarlock, spellListInventorClass);
        RegisterSpell(BuildMindSpike(), 0, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildMinorLifesteal(), 0, SpellListBard, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildPrimalSavagery(), 0, SpellListDruid);
        RegisterSpell(BuildResonatingStrike(), 0, SpellListSorcerer, SpellListWarlock, SpellListWizard,
            spellListInventorClass);
        RegisterSpell(SunlightBlade, 0, SpellListSorcerer, SpellListWarlock, SpellListWizard,
            spellListInventorClass);
        RegisterSpell(BuildSwordStorm(), 0, SpellListSorcerer, SpellListWarlock, SpellListWizard,
            spellListInventorClass);
        RegisterSpell(BuildStarryWisp(), 0, SpellListBard, SpellListDruid);
        RegisterSpell(BuildTollTheDead(), 0, SpellListCleric, SpellListWarlock, SpellListWizard);
        RegisterSpell(ThornyVines, 0, SpellListDruid, spellListInventorClass);
        RegisterSpell(BuildThunderStrike(), 0, SpellListBard, SpellListDruid, SpellListSorcerer, SpellListWarlock,
            SpellListWizard, spellListInventorClass);
        RegisterSpell(Wrack, 0, SpellListCleric);

        // 1st level
        RegisterSpell(CausticZap, 0, SpellListSorcerer, SpellListWizard, spellListInventorClass);
        RegisterSpell(Command, 0, SpellListBard, SpellListPaladin, SpellListCleric);
        RegisterSpell(BuildChaosBolt(), 0, SpellListSorcerer);
        RegisterSpell(BuildChromaticOrb(), 0, SpellListSorcerer, SpellListWizard);
        RegisterSpell(BuildDissonantWhispers(), 0, SpellListBard);
        RegisterSpell(EarthTremor, 0, SpellListBard, SpellListDruid, SpellListSorcerer, SpellListWizard);
        RegisterSpell(EnsnaringStrike, 0, SpellListRanger);
        RegisterSpell(ElementalInfusion, 0, SpellListDruid, SpellListRanger, SpellListSorcerer, SpellListWizard, spellListInventorClass);
        RegisterSpell(BuildFindFamiliar(), 0, SpellListWizard);
        RegisterSpell(BuildGiftOfAlacrity(), 0, SpellListWizard);
        RegisterSpell(BuildGoneWithTheWind(), 0, SpellListRanger);
        RegisterSpell(BuildIceBlade(), 0, SpellListDruid, SpellListSorcerer, SpellListWizard);
        RegisterSpell(BuildMagnifyGravity(), 0, SpellListWizard);
        RegisterSpell(BuildMule(), 0, SpellListBard, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildRadiantMotes(), 0, SpellListWizard, spellListInventorClass);
        RegisterSpell(BuildRayOfSickness(), 0, SpellListSorcerer, SpellListWizard);
        RegisterSpell(BuildSanctuary(), 0, SpellListCleric, spellListInventorClass);
        RegisterSpell(SearingSmite, 0, SpellListPaladin, SpellListRanger);
        RegisterSpell(BuildSkinOfRetribution(), 0, SpellListWarlock);
        RegisterSpell(BuildSpikeBarrage(), 0, SpellListRanger);
        RegisterSpell(ThunderousSmite, 0, SpellListPaladin);
        RegisterSpell(BuildVileBrew(), 0, SpellListSorcerer, SpellListWizard, spellListInventorClass);
        RegisterSpell(BuildVoidGrasp(), 0, SpellListWarlock);
        RegisterSpell(BuildWitchBolt(), 0, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(WrathfulSmite, 0, SpellListPaladin);

        // 2nd level
        RegisterSpell(BuildAganazzarScorcher(), 0, SpellListSorcerer, SpellListWizard);
        RegisterSpell(BindingIce, 0, SpellListSorcerer, SpellListWizard);
        RegisterSpell(BuildBorrowedKnowledge(), 0, SpellListBard, SpellListCleric, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildCloudOfDaggers(), 0, SpellListBard, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(ColorBurst, 0, SpellListSorcerer, SpellListWizard, spellListInventorClass);
        ConjureGoblinoids.contentPack = CeContentPackContext.CeContentPack;
        RegisterSpell(ConjureGoblinoids, 0, SpellListDruid, SpellListRanger);
        RegisterSpell(BuildKineticJaunt(), 0, SpellListBard, SpellListSorcerer, SpellListWizard,
            spellListInventorClass);
        RegisterSpell(BuildDragonsBreath(), 0, SpellListSorcerer, SpellListWizard);
        RegisterSpell(BuildNoxiousSpray(), 0, SpellListDruid, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(PetalStorm, 0, SpellListDruid);
        RegisterSpell(BuildProtectThreshold(), 0, SpellListCleric, SpellListDruid, SpellListPaladin);
        RegisterSpell(PsychicWhip, 0, SpellListSorcerer, SpellListWizard);
        RegisterSpell(MirrorImage, 0, SpellListBard, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildShadowBlade(), 0, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildSnillocSnowballStorm(), 0, SpellListSorcerer, SpellListWizard);
        RegisterSpell(Web, 0, SpellListSorcerer, SpellListWizard, spellListInventorClass);
        RegisterSpell(BuildWitherAndBloom(), 0, SpellListDruid, SpellListSorcerer, SpellListWizard);

        // 3rd level
        RegisterSpell(BuildAdderFangs(), 0, SpellListDruid, SpellListRanger, SpellListSorcerer, SpellListWarlock);
        RegisterSpell(AshardalonStride, 0, SpellListRanger, SpellListSorcerer, SpellListWizard,
            spellListInventorClass);
        RegisterSpell(AuraOfVitality, 0, SpellListCleric, SpellListPaladin);
        RegisterSpell(BlindingSmite, 0, SpellListPaladin);
        RegisterSpell(BuildBoomingStep(), 0, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(CorruptingBolt, 0, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildCrusadersMantle(), 0, SpellListPaladin);
        RegisterSpell(ElementalWeapon, 0, SpellListDruid, SpellListPaladin, SpellListRanger, spellListInventorClass);
        RegisterSpell(BuildHungerOfTheVoid(), 0, SpellListWarlock);
        RegisterSpell(PulseWave, 0, SpellListWizard);
        RegisterSpell(BuildFlameArrows(), 0, SpellListDruid, SpellListRanger, SpellListSorcerer, SpellListWizard,
            spellListInventorClass);
        RegisterSpell(BuildLightningArrow(), 0, SpellListRanger);
        RegisterSpell(BuildIntellectFortress(), 0, SpellListBard, SpellListSorcerer, SpellListWarlock, SpellListWizard,
            spellListInventorClass);
        RegisterSpell(BuildSpiritShroud(), 0, SpellListCleric, SpellListPaladin, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildVitalityTransfer(), 0, SpellListCleric, SpellListWizard);
        RegisterSpell(BuildWinterBreath(), 0, SpellListDruid, SpellListSorcerer, SpellListWizard);

        // 4th level
        RegisterSpell(BuildAuraOfPerseverance(), 0, SpellListCleric, SpellListPaladin);
        RegisterSpell(AuraOfLife, 0, SpellListCleric, SpellListPaladin);
        RegisterSpell(BlessingOfRime, 0, SpellListBard, SpellListDruid, SpellListRanger);
        RegisterSpell(BuildBrainBulwark(), 0, SpellListBard, SpellListSorcerer, SpellListWarlock, SpellListWizard,
            spellListInventorClass);
        RegisterSpell(BuildElementalBane(), 0, SpellListDruid, SpellListWarlock, SpellListWizard,
            spellListInventorClass);
        RegisterSpell(BuildFaithfulHound(), 0, SpellListWizard, spellListInventorClass);
        RegisterSpell(BuildForestGuardian(), 0, SpellListDruid, SpellListRanger);
        RegisterSpell(BuildGravitySinkhole(), 0, SpellListWizard);
        RegisterSpell(BuildIrresistiblePerformance(), 0, SpellListBard);
        RegisterSpell(PsychicLance, 0, SpellListBard, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildPsionicBlast(), 0, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildSickeningRadiance(), 0, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(StaggeringSmite, 0, SpellListPaladin);
        RegisterSpell(VitriolicSphere, 0, SpellListSorcerer, SpellListWizard);

        //5th level
        RegisterSpell(BanishingSmite, 0, SpellListPaladin);
        RegisterSpell(BuildCircleOfMagicalNegation(), 0, SpellListPaladin);
        RegisterSpell(BuildDawn(), 0, SpellListCleric, SpellListWizard);
        RegisterSpell(DivineWrath, 0, SpellListPaladin);
        RegisterSpell(BuildEmpoweredKnowledge(), 0, SpellListBard, SpellListSorcerer, SpellListWizard,
            spellListInventorClass);
        RegisterSpell(FarStep, 0, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildHolyWeapon(), 0, SpellListCleric, SpellListPaladin);
        RegisterSpell(BuildIncineration(), 0, SpellListSorcerer, SpellListWizard);
        RegisterSpell(MantleOfThorns, 0, SpellListDruid);
        RegisterSpell(SteelWhirlwind, 0, SpellListRanger, SpellListWizard);
        RegisterSpell(SonicBoom, 0, SpellListSorcerer, SpellListWizard);
        RegisterSpell(BuildSwiftQuiver(), 0, SpellListRanger);
        RegisterSpell(BuildSynapticStatic(), 0, SpellListBard, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(Telekinesis, 0, SpellListSorcerer, SpellListWizard);

        // 6th level
        RegisterSpell(BuildFlashFreeze(), 0, SpellListDruid, SpellListSorcerer, SpellListWarlock);
        RegisterSpell(GravityFissure, 0, SpellListWizard);
        RegisterSpell(BuildHeroicInfusion(), 0, SpellListWizard);
        RegisterSpell(BuildMysticalCloak(), 0, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildPoisonWave(), 0, SpellListWizard);
        RegisterSpell(BuildFizbanPlatinumShield(), 0, SpellListSorcerer, SpellListWizard);
        RegisterSpell(BuildRingOfBlades(), 0, SpellListWizard);
        RegisterSpell(BuildScatter(), 0, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildShelterFromEnergy(), 0, SpellListCleric, SpellListDruid, SpellListSorcerer, SpellListWizard);

        // 7th level
        RegisterSpell(BuildCrownOfStars(), 0, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildDraconicTransformation(), 0, SpellListDruid, SpellListSorcerer, SpellListWizard);
        RegisterSpell(BuildRescueTheDying(), 0, SpellListCleric, SpellListDruid);
        RegisterSpell(BuildReverseGravity(), 0, SpellListDruid, SpellListSorcerer, SpellListWizard);

        // 8th level
        RegisterSpell(BuildAbiDalzimHorridWilting(), 0, SpellListSorcerer, SpellListWizard);
        RegisterSpell(BuildGlibness(), 0, SpellListBard, SpellListWarlock);
        RegisterSpell(BuildMindBlank(), 0, SpellListBard, SpellListWizard);
        RegisterSpell(MaddeningDarkness, 0, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildSoulExpulsion(), 0, SpellListCleric, SpellListSorcerer, SpellListWizard);

        // 9th level
        RegisterSpell(BuildForesight(), 0, SpellListBard, SpellListDruid, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildInvulnerability(), 0, SpellListWizard);
        RegisterSpell(BuildMassHeal(), 0, SpellListCleric);
        RegisterSpell(BuildMeteorSwarmSingleTarget(), 0, SpellListSorcerer, SpellListWizard);
        RegisterSpell(PowerWordHeal, 0, SpellListBard, SpellListCleric);
        RegisterSpell(PowerWordKill, 0, SpellListBard, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildPsychicScream(), 0, SpellListBard, SpellListSorcerer, SpellListWarlock, SpellListWizard);
        RegisterSpell(BuildTimeStop(), 0, SpellListWizard, SpellListSorcerer);
        RegisterSpell(BuildShapechange(), 0, SpellListDruid, SpellListWizard);
        RegisterSpell(BuildWeird(), 0, SpellListWarlock, SpellListWizard);

        Spells = [.. Spells.OrderBy(x => x.SpellLevel).ThenBy(x => x.FormatTitle())];

        foreach (var kvp in SpellListContextTab)
        {
            // caches which spells are toggleable per spell list
            var spellListContext = kvp.Value;

            spellListContext.CalculateAllSpells();
            spellListContext.CalculateDisplayedSpellsInternal(Main.Settings);

            // settings paring
            var spellListName = kvp.Key.Name;

            foreach (var name in Main.Settings.SpellListSpellEnabled[spellListName]
                         .Where(name => Spells.All(x => x.Name != name))
                         .ToArray())
            {
                Main.Settings.SpellListSpellEnabled[spellListName].Remove(name);
            }
        }

        // cache spells with subs
        foreach (var parent in DatabaseRepository.GetDatabase<SpellDefinition>()
                     .Where(x => x.spellsBundle))
        {
            foreach (var child in parent.SubspellsList)
            {
                // tryAdd to avoid AtWill spells to mess up this collection
                SpellsChildMaster.TryAdd(child, parent);
            }
        }

        // bootstrap

        BuildConjureElementalInvisibleStalker();

        LoadAllowTargetingSelectionWhenCastingChainLightningSpell();


        SwitchAddBleedingToLesserRestoration();
        SwitchChangeSleetStormToCube();
        SwitchEnableUpcastConjureElementalAndFey();
        SwitchFilterOnHideousLaughter();
        SwitchAllowBladeCantripsToUseReach();
        SwitchHastedCasing();
        SwitchAllowTargetingSelectionWhenCastingChainLightningSpell();
        SwitchRecurringEffectOnEntangle();
        SwitchUseHeightOneCylinderEffect();
    }

    private static void RegisterSpell(
        SpellDefinition spellDefinition,
        int suggestedStartsAt = 0,
        params SpellListDefinition[] registeredSpellLists)
    {
        if (!Spells.TryAdd(spellDefinition))
        {
            return;
        }

        for (var i = 0; i < registeredSpellLists.Length; i++)
        {
            var spellList = registeredSpellLists[i];

            if (i < suggestedStartsAt)
            {
                SpellListContextTab[spellList].MinimumSpells.Add(spellDefinition);
            }
            else
            {
                SpellListContextTab[spellList].SuggestedSpells.Add(spellDefinition);
            }
        }

        foreach (var spellList in SpellLists.Values)
        {
            if (!Main.Settings.SpellListSpellEnabled.ContainsKey(spellList.Name))
            {
                continue;
            }

            if (SpellListContextTab[spellList].MinimumSpells.Contains(spellDefinition))
            {
                continue;
            }

            var enable = Main.Settings.SpellListSpellEnabled[spellList.Name].Contains(spellDefinition.Name);

            // A saved official spell is added even while the menu hides official spells: hiding them only limits new
            // edits. Joining a game takes over the host's saved names and changes only what differs from the player's
            // own, so a name that both saved but one of them skipped here would leave them with different class lists.
            // An official spell that isn't saved still goes through the filter, as nothing was chosen for it.
            SpellListContextTab[spellList].ApplySelection(spellDefinition, enable, !enable);
        }
    }

    // Some features don't choose from a class list itself. Their lists follow the class lists here, after every change of
    // one, at startup too. So a saved menu change or a host's settings offer the same spells as a restart would, on all
    // computers in a game. Only the order can differ, as a spell that comes back goes to the end:
    // SpellLearnPriorityComparerPatcher keeps automatic picks the same. The 2024 Divine Smite isn't registered here:
    // Tabletop2024Context.SwitchPaladinDivineSmite puts it on the Paladin's list and on the list of all spells itself.
    private static void SyncDependentSpellLists(SpellDefinition spellDefinition)
    {
        SyncSpellSniperLists(spellDefinition);

        // Only spells marked as the mod's follow. The game itself decides which of its own spells are on these lists.
        if (spellDefinition.contentPack != CeContentPackContext.CeContentPack)
        {
            return;
        }

        // `All Spells` list, so that Warlock's `Book of Ancient Secrets` and Bard's `Magic Secrets` would see them.
        // It isn't tied to one class, so one class that has the spell is enough.
        var isActiveInAtLeastOneRepertoire = SpellLists.Values.Any(x => x.ContainsSpell(spellDefinition));

        SetOnSpellList(SpellListAllSpells, spellDefinition, isActiveInAtLeastOneRepertoire);

        if (spellDefinition.SpellLevel != 0)
        {
            return;
        }

        // `All Cantrips` list, so that Warlock's `Pact of the Tome` and Loremaster's `Arcane Professor` would see them
        SetOnSpellList(SpellListAllCantrips, spellDefinition, isActiveInAtLeastOneRepertoire);
    }

    private static void SyncSpellSniperLists(SpellDefinition spellDefinition)
    {
        // Snipers lists. The feat group promises a cantrip that requires an attack roll, from the spell list of the chosen
        // class. So each list follows its own class only and, as for the game's cantrips, takes those that make a spell
        // attack and deal damage. A game cantrip added to a class follows too. Classes without the feat have no list.
        if (!OtherFeats.IsSpellSniperCantrip(spellDefinition))
        {
            return;
        }

        foreach (var classSpellList in SpellLists.Values)
        {
            var className = classSpellList.Name.Replace("SpellList", string.Empty);

            if (TryGetDefinition<SpellListDefinition>($"SpellListFeatSpellSniper{className}", out var spellListSniper))
            {
                SetOnSpellList(spellListSniper, spellDefinition, classSpellList.ContainsSpell(spellDefinition));
            }
        }
    }

    // Puts the spell on the list once, or takes it off on every level, so repeating a change leaves no second entry.
    internal static void SetOnSpellList(SpellListDefinition spellList, SpellDefinition spellDefinition, bool active)
    {
        if (active)
        {
            spellList.AddSpell(spellDefinition);

            return;
        }

        foreach (var spellsByLevel in spellList.SpellsByLevel)
        {
            spellsByLevel.Spells.RemoveAll(x => x == spellDefinition);
        }
    }

    private static void LoadAllowTargetingSelectionWhenCastingChainLightningSpell()
    {
        ChainLightning.AddCustomSubFeatures(new FilterTargetingCharacterChainLightning());
    }

    internal static void SwitchAllowTargetingSelectionWhenCastingChainLightningSpell()
    {
        var spell = ChainLightning.EffectDescription;

        if (Main.Settings.AllowTargetingSelectionWhenCastingChainLightningSpell)
        {
            spell.targetType = TargetType.IndividualsUnique;
            spell.targetParameter = 4;
            spell.effectAdvancement.additionalTargetsPerIncrement = 1;
        }
        else
        {
            spell.targetType = TargetType.ArcFromIndividual;
            spell.targetParameter = 3;
            spell.effectAdvancement.additionalTargetsPerIncrement = 0;
        }
    }

    internal static void SwitchFilterOnHideousLaughter()
    {
        HideousLaughter.effectDescription.restrictedCreatureFamilies.Clear();

        if (!Main.Settings.RemoveHumanoidFilterOnHideousLaughter)
        {
            HideousLaughter.effectDescription.restrictedCreatureFamilies.Add(CharacterFamilyDefinitions.Humanoid.Name);
        }
    }

    internal static void SwitchRecurringEffectOnEntangle()
    {
        // Remove recurring effect on Entangle (as per SRD, any creature is only affected at cast time)
        if (Main.Settings.RemoveRecurringEffectOnEntangle)
        {
            Entangle.effectDescription.recurrentEffect = RecurrentEffect.OnActivation;
            Entangle.effectDescription.EffectForms[2].canSaveToCancel = false;
            ConditionRestrainedByEntangle.Features.Add(FeatureDefinitionActionAffinitys.ActionAffinityGrappled);
            ConditionRestrainedByEntangle.amountOrigin = ConditionDefinition.OriginOfAmount.Fixed;
            ConditionRestrainedByEntangle.baseAmount = (int)AiHelpers.BreakFreeType.DoStrengthCheckAgainstCasterDC;
            ConditionRestrainedByEntangle.addBehavior = true;
            ConditionRestrainedByEntangle.battlePackage = DecisionPackageRestrained;
        }
        else
        {
            Entangle.effectDescription.recurrentEffect =
                RecurrentEffect.OnActivation | RecurrentEffect.OnTurnEnd | RecurrentEffect.OnEnter;
            Entangle.effectDescription.EffectForms[2].canSaveToCancel = true;
            ConditionRestrainedByEntangle.Features.Remove(FeatureDefinitionActionAffinitys.ActionAffinityGrappled);
            ConditionRestrainedByEntangle.amountOrigin = ConditionDefinition.OriginOfAmount.None;
            ConditionRestrainedByEntangle.baseAmount = 0;
            ConditionRestrainedByEntangle.addBehavior = false;
            ConditionRestrainedByEntangle.battlePackage = null;
        }
    }

    internal static void SwitchChangeSleetStormToCube()
    {
        var sleetStormEffect = SleetStorm.EffectDescription;

        if (Main.Settings.ChangeSleetStormToCube)
        {
            // Set to Cube side 8, default height
            sleetStormEffect.targetType = TargetType.Cube;
            sleetStormEffect.targetParameter = 8;
            sleetStormEffect.targetParameter2 = 0;
        }
        else
        {
            // Restore to cylinder radius 4, height 3
            sleetStormEffect.targetType = TargetType.Cylinder;
            sleetStormEffect.targetParameter = 4;
            sleetStormEffect.targetParameter2 = 3;
        }
    }

    internal static void SwitchUseHeightOneCylinderEffect()
    {
        // always applicable
        ClearTargetParameter2ForTargetTypeCube();

        // Change SpikeGrowth to be height 1 round cylinder/sphere
        var spikeGrowthEffect = SpikeGrowth.EffectDescription;

        spikeGrowthEffect.targetParameter = 4;

        if (Main.Settings.UseHeightOneCylinderEffect)
        {
            // Set to Cylinder radius 4, height 1
            spikeGrowthEffect.targetType = TargetType.Cylinder;
            spikeGrowthEffect.targetParameter2 = 1;
        }
        else
        {
            // Restore default of Sphere radius 4
            spikeGrowthEffect.targetType = TargetType.Sphere;
            spikeGrowthEffect.targetParameter2 = 0;
        }

        // Spells with TargetType.Cube and defaults values of (tp, tp2)
        // Note that tp2 should be 0 for Cube and is ignored in game.
        // BlackTentacles: (4, 2)
        // Entangle: (4, 1)
        // FaerieFire: (4, 2)
        // FlamingSphere: (3, 2) <- a flaming sphere is a cube?
        // Grease: (2, 2)
        // HypnoticPattern: (6, 2)
        // Slow: (8, 2)
        // Thunderwave: (3, 2)

        // Change Black Tentacles, Entangle, Grease to be height 1 square cylinder/cube
        if (Main.Settings.UseHeightOneCylinderEffect)
        {
            // Setting height switches to square cylinder (if originally cube)
            SetHeight(BlackTentacles, 1);
            SetHeight(Entangle, 1);
            SetHeight(Grease, 1);
        }
        else
        {
            // Setting height to 0 restores original behaviour
            SetHeight(BlackTentacles, 0);
            SetHeight(Entangle, 0);
            SetHeight(Grease, 0);
        }

        return;

        static void SetHeight([NotNull] IMagicEffect spellDefinition, int height)
        {
            spellDefinition.EffectDescription.targetParameter2 = height;
        }

        static void ClearTargetParameter2ForTargetTypeCube()
        {
            foreach (var sd in DatabaseRepository
                         .GetDatabase<SpellDefinition>()
                         .Where(sd =>
                             sd.EffectDescription.TargetType is TargetType.Cube
                                 or TargetType.CubeWithOffset))
            {
                // TargetParameter2 is not used by TargetType.Cube but has random values assigned.
                // We are going to use it to create a square cylinder with height so set to zero for all spells with TargetType.Cube.
                sd.EffectDescription.targetParameter2 = 0;
            }
        }
    }

    internal static void SwitchAllowBladeCantripsToUseReach()
    {
        var db = DatabaseRepository.GetDatabase<SpellDefinition>();
        var cantrips = new List<string> { "BoomingBlade", "ResonatingStrike", "SunlightBlade" };

        foreach (var bladeCantrip in db.Where(x => cantrips.Contains(x.Name)))
        {
            var text = Main.Settings.AllowBladeCantripsToUseReach ? "Feedback/&WithinReach" : "Feedback/&Within5Ft";

            bladeCantrip.GuiPresentation.Description = Gui.Format($"Spell/&{bladeCantrip.Name}Description", text);
        }
    }

    internal static void SwitchHastedCasing()
    {
        var restrictedActions = FeatureDefinitionAdditionalActions.AdditionalActionHasted.RestrictedActions;
        if (Main.Settings.AllowHasteCasting)
        {
            restrictedActions.TryAdd(Id.CastMain);
        }
        else
        {
            restrictedActions.RemoveAll(id => id == Id.CastMain);
        }
    }

    internal static void SwitchAddBleedingToLesserRestoration()
    {
        var cf = LesserRestoration.EffectDescription.GetFirstFormOfType(EffectForm.EffectFormType.Condition);

        if (cf != null)
        {
            if (Main.Settings.AddBleedingToLesserRestoration)
            {
                cf.ConditionForm.ConditionsList.TryAdd(ConditionBleeding);
            }
            else
            {
                cf.ConditionForm.ConditionsList.Remove(ConditionBleeding);
            }
        }

        var cfg = GreaterRestoration.EffectDescription.GetFirstFormOfType(EffectForm.EffectFormType.Condition);

        if (cfg == null)
        {
            return;
        }

        // NOTE: using the same setting as for Lesser Restoration for compatibility
        if (Main.Settings.AddBleedingToLesserRestoration)
        {
            cfg.ConditionForm.ConditionsList.TryAdd(ConditionBleeding);
        }
        else
        {
            cfg.ConditionForm.ConditionsList.Remove(ConditionBleeding);
        }
    }

    /// <summary>
    ///     Allow conjurations to fully controlled party members instead of AI controlled.
    /// </summary>
    private static void BuildConjureElementalInvisibleStalker()
    {
        ConjureElementalInvisibleStalker = SpellDefinitionBuilder
            .Create(ConjureElementalFire, InvisibleStalkerSubspellName)
            .SetOrUpdateGuiPresentation("Spell/&ConjureElementalInvisibleStalkerTitle",
                "Spell/&ConjureElementalDescription")
            .AddToDB();

        var summonForm = ConjureElementalInvisibleStalker
            .EffectDescription.GetFirstFormOfType(EffectForm.EffectFormType.Summon)?.SummonForm;

        if (summonForm != null)
        {
            summonForm.monsterDefinitionName = InvisibleStalker.Name;
        }
    }


    // Each spell's own advancement before the option first changed it, so turning the option off restores it.
    // Conjure Minor Elementals already advances per slot level in the game, so the values differ per spell.
    private static readonly Dictionary<SpellDefinition, (EffectIncrementMethod method, int spellLevelPerIncrement)>
        ConjureOriginalAdvancement = [];

    internal static void SwitchEnableUpcastConjureElementalAndFey()
    {
        foreach (var spell in new[] { ConjureFey, ConjureElemental, ConjureMinorElementals })
        {
            var advancement = spell.EffectDescription.EffectAdvancement;

            if (!ConjureOriginalAdvancement.TryGetValue(spell, out var original))
            {
                original = (advancement.effectIncrementMethod, advancement.additionalSpellLevelPerIncrement);
                ConjureOriginalAdvancement.Add(spell, original);
            }

            if (Main.Settings.EnableUpcastConjureElementalAndFey)
            {
                // Set advancement at spell level, not sub-spell
                advancement.effectIncrementMethod = EffectIncrementMethod.PerAdditionalSlotLevel;
                advancement.additionalSpellLevelPerIncrement = 1;
            }
            else
            {
                advancement.effectIncrementMethod = original.method;
                advancement.additionalSpellLevelPerIncrement = original.spellLevelPerIncrement;
            }
        }

        ConjureElemental.SubspellsList.Remove(ConjureElementalInvisibleStalker);

        if (Main.Settings.EnableUpcastConjureElementalAndFey)
        {
            ConjureElemental.SubspellsList.Add(ConjureElementalInvisibleStalker);
        }
    }

    internal sealed class SpellListContext
    {
        internal SpellListContext(SpellListDefinition spellListDefinition)
        {
            SpellList = spellListDefinition;
            AllSpells = [];
            DisplayedSpells = [];
            DisplayedSuggestedSpells = [];
            DisplayedNonSuggestedSpells = [];
            DisplayedTabletopSpells = [];
            DisplayedNonTabletopSpells = [];
            MinimumSpells = [];
            SuggestedSpells = [];
            TabletopSpells = [];
        }

        // what the menu shows as selected: its draft, or the active settings where it has none
        private List<string> SelectedSpells => MenuDraft.Shared.SpellListSpellEnabled[SpellList.Name];
        private SpellListDefinition SpellList { get; }
        private HashSet<SpellDefinition> AllSpells { get; }
        internal HashSet<SpellDefinition> DisplayedSpells { get; }
        private HashSet<SpellDefinition> DisplayedSuggestedSpells { get; }
        private HashSet<SpellDefinition> DisplayedNonSuggestedSpells { get; }
        private HashSet<SpellDefinition> DisplayedTabletopSpells { get; }
        private HashSet<SpellDefinition> DisplayedNonTabletopSpells { get; }
        internal HashSet<SpellDefinition> MinimumSpells { get; }
        internal HashSet<SpellDefinition> SuggestedSpells { get; }
        private HashSet<SpellDefinition> TabletopSpells { get; }


        // ReSharper disable once MemberHidesStaticFromOuterClass
        internal bool IsAllSetSelected =>
            DisplayedSpells.All(x => SelectedSpells.Contains(x.Name));

        // ReSharper disable once MemberHidesStaticFromOuterClass
        internal bool IsSuggestedSetSelected =>
            DisplayedSuggestedSpells.All(x => SelectedSpells.Contains(x.Name)) &&
            DisplayedNonSuggestedSpells.All(x => !SelectedSpells.Contains(x.Name));

        // ReSharper disable once MemberHidesStaticFromOuterClass
        internal bool IsTabletopSetSelected =>
            DisplayedTabletopSpells.All(x => SelectedSpells.Contains(x.Name)) &&
            DisplayedNonTabletopSpells.All(x => !SelectedSpells.Contains(x.Name));

        internal void CalculateAllSpells()
        {
            var minSpellLevel = SpellList.HasCantrips ? 0 : 1;
            var maxSpellLevel = SpellList.MaxSpellLevel;

            foreach (var spell in Spells.Where(x =>
                         x.SpellLevel >= minSpellLevel &&
                         x.SpellLevel <= maxSpellLevel &&
                         !MinimumSpells.Contains(x)))
            {
                AllSpells.Add(spell);

                if (ModUi.TabletopDefinitionNames.Contains(spell.Name))
                {
                    TabletopSpells.Add(spell);
                }
            }
        }

        // Works out which spells the menu lists, from the display filters of the given settings
        internal void CalculateDisplayedSpellsInternal(Settings settings)
        {
            DisplayedSpells.Clear();
            DisplayedSuggestedSpells.Clear();
            DisplayedNonSuggestedSpells.Clear();
            DisplayedTabletopSpells.Clear();
            DisplayedNonTabletopSpells.Clear();

            // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator
            foreach (var spell in AllSpells)
            {
                if (SpellsDisplay.SpellLevelFilter != -1 &&
                    spell.SpellLevel != SpellsDisplay.SpellLevelFilter)
                {
                    continue;
                }

                if (!settings.AllowDisplayingOfficialSpells &&
                    spell.ContentPack != CeContentPackContext.CeContentPack)
                {
                    continue;
                }

                if (!settings.AllowDisplayingNonSuggestedSpells &&
                    spell.ContentPack == CeContentPackContext.CeContentPack &&
                    !SuggestedSpells.Contains(spell))
                {
                    continue;
                }

                DisplayedSpells.Add(spell);

                if (SuggestedSpells.Contains(spell))
                {
                    DisplayedSuggestedSpells.Add(spell);
                }
                else
                {
                    DisplayedNonSuggestedSpells.Add(spell);
                }

                if (TabletopSpells.Contains(spell))
                {
                    DisplayedTabletopSpells.Add(spell);
                }
                else
                {
                    DisplayedNonTabletopSpells.Add(spell);
                }
            }
        }

        internal void SelectAllSetInternal(bool toggle)
        {
            foreach (var spell in DisplayedSpells)
            {
                SwitchFromMenu(spell, toggle);
            }
        }

        internal void SelectSuggestedSetInternal(bool toggle)
        {
            if (toggle)
            {
                SelectAllSetInternal(false);
            }

            foreach (var spell in DisplayedSpells.Intersect(SuggestedSpells))
            {
                SwitchFromMenu(spell, toggle);
            }
        }

        internal void SelectTabletopSetInternal(bool toggle)
        {
            if (toggle)
            {
                SelectAllSetInternal(false);
            }

            foreach (var spell in DisplayedSpells.Intersect(TabletopSpells))
            {
                SwitchFromMenu(spell, toggle);
            }
        }

        // A selection made in the mod menu. While it waits for Save only the draft's list changes, for the
        // spells Switch would accept; the spell lists then follow when Switch runs for the saved settings.
        internal void SwitchFromMenu([NotNull] SpellDefinition spellDefinition, bool active)
        {
            if (!MenuDraft.IsPending)
            {
                Switch(spellDefinition, active);

                return;
            }

            if ((!SpellList.HasCantrips && spellDefinition.SpellLevel == 0) ||
                (!MenuDraft.Shared.AllowDisplayingOfficialSpells &&
                 spellDefinition.ContentPack != CeContentPackContext.CeContentPack))
            {
                return;
            }

            MenuDraft.SetSelected(SelectedSpells, spellDefinition.Name, active);
        }

        // Changes the active settings and the definitions built from them
        internal void Switch([NotNull] SpellDefinition spellDefinition, bool active)
        {
            ApplySelection(spellDefinition, active, true);
        }

        // A saved selection can include an official spell even after the host hides official
        // spells again. The display filter limits new edits, not replay of accepted choices.
        internal void ApplySelection([NotNull] SpellDefinition spellDefinition, bool active, bool filterOfficial)
        {
            var spellListName = SpellList.Name;
            var spellName = spellDefinition.Name;

            if (!SpellList.HasCantrips && spellDefinition.SpellLevel == 0)
            {
                return;
            }

            // The class always has these spells, and the menu doesn't list them. An older version may have saved the name
            // of one that joined the class's own list since. Startup passes over such a name, so it must not decide here
            // either: joining or leaving a host would take the spell off the class on one computer only.
            if (MinimumSpells.Contains(spellDefinition))
            {
                return;
            }

            // only the Inventor's own spell list decides which spells its Spell-Storing Item can hold
            if (SpellList == InventorClass.SpellList)
            {
                InventorClass.SwitchSpellStoringItemSubPower(spellDefinition, active);
            }

            if (filterOfficial && !Main.Settings.AllowDisplayingOfficialSpells &&
                spellDefinition.ContentPack != CeContentPackContext.CeContentPack)
            {
                return;
            }

            if (SpellList == SpellListWizard)
            {
                SyncShockArcanistSpell(spellDefinition, active);
            }

            if (active)
            {
                SpellList.AddSpell(spellDefinition);

                Main.Settings.SpellListSpellEnabled[spellListName].TryAdd(spellName);
            }
            else
            {
                foreach (var spellsByLevel in SpellList.SpellsByLevel)
                {
                    spellsByLevel.Spells.RemoveAll(x => x == spellDefinition);
                }

                Main.Settings.SpellListSpellEnabled[spellListName].Remove(spellName);
            }

            // last, as it looks at what all class lists have now
            SyncDependentSpellLists(spellDefinition);
        }
    }

    private sealed class FilterTargetingCharacterChainLightning : IFilterTargetingCharacter
    {
        public bool EnforceFullSelection => false;

        public bool IsValid(CursorLocationSelectTarget __instance, GameLocationCharacter target)
        {
            var selectedTargets = __instance.SelectionService.SelectedTargets;

            if (selectedTargets.Count == 0)
            {
                return true;
            }

            var firstTarget = selectedTargets[0];

            var isValid = firstTarget.IsWithinRange(target, 6);

            if (!isValid)
            {
                __instance.actionModifier.FailureFlags.Add("Failure/&SecondTargetNotWithinRange");
            }

            return isValid;
        }
    }
}
