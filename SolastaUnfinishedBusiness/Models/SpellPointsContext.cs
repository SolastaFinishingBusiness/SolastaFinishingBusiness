using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Behaviors;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.Builders.Features;
using SolastaUnfinishedBusiness.Classes;
using SolastaUnfinishedBusiness.Interfaces;
using SolastaUnfinishedBusiness.Subclasses;
using TMPro;
using UnityEngine;
using static FeatureDefinitionCastSpell;
using static RuleDefinitions;
using static SolastaUnfinishedBusiness.Builders.Features.FeatureDefinitionCastSpellBuilder;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionCastSpells;

namespace SolastaUnfinishedBusiness.Models;

internal static class SpellPointsContext
{
    private const string ModeElement = "FbUsesSpellPoints";
    private sealed class HeroMode
    {
        internal bool Points;
    }

    // Heroes can be recreated by loading a character or receiving it from another peer.
    // Keep the live choice with its owner without retaining discarded character objects.
    private static readonly ConditionalWeakTable<RulesetCharacterHero, HeroMode> Modes = new();
    private static readonly ConditionalWeakTable<RulesetSpellRepertoire, HeroMode> RepertoireModes = new();

    internal static readonly List<int> SpellCostByLevel = [0, 2, 3, 5, 6, 7, 9, 10, 11, 13];

    internal static readonly List<SlotsByLevelDuplet> SpellPointsFullCastingSlots = [];
    internal static readonly List<SlotsByLevelDuplet> SpellPointsHalfCastingSlots = [];
    private static readonly List<SlotsByLevelDuplet> SpellPointsHalfRoundUpCastingSlots = [];
    private static readonly List<SlotsByLevelDuplet> SpellPointsOneThirdCastingSlots = [];

    private static readonly List<(string, List<SlotsByLevelDuplet>, List<SlotsByLevelDuplet>)>
        FeatureDefinitionCastSpellTab =
        [
            (CastSpellBard.Name, SharedSpellsContext.FullCastingSlots, SpellPointsFullCastingSlots),
            (CastSpellCleric.Name, SharedSpellsContext.FullCastingSlots, SpellPointsFullCastingSlots),
            (CastSpellDruid.Name, SharedSpellsContext.FullCastingSlots, SpellPointsFullCastingSlots),
            (CastSpellPaladin.Name, SharedSpellsContext.HalfCastingSlots, SpellPointsHalfCastingSlots),
            (CastSpellRanger.Name, SharedSpellsContext.HalfCastingSlots, SpellPointsHalfCastingSlots),
            (CastSpellSorcerer.Name, SharedSpellsContext.FullCastingSlots, SpellPointsFullCastingSlots),
            (CastSpellWizard.Name, SharedSpellsContext.FullCastingSlots, SpellPointsFullCastingSlots),
            (CastSpellMartialSpellBlade.Name, SharedSpellsContext.OneThirdCastingSlots,
                SpellPointsOneThirdCastingSlots),
            (CastSpellShadowcaster.Name, SharedSpellsContext.OneThirdCastingSlots,
                SpellPointsOneThirdCastingSlots),
            (InventorClass.SpellCasting.Name, SharedSpellsContext.HalfRoundUpCastingSlots,
                SpellPointsHalfRoundUpCastingSlots),
            (RoguishArcaneScoundrel.CastSpellName, SharedSpellsContext.OneThirdCastingSlots,
                SpellPointsOneThirdCastingSlots),
            (MartialSpellShield.CastSpellName, SharedSpellsContext.OneThirdCastingSlots,
                SpellPointsOneThirdCastingSlots)
        ];

    internal static readonly FeatureDefinitionPower PowerSpellPoints = FeatureDefinitionPowerBuilder
        .Create("PowerSpellPoints")
        .SetGuiPresentationNoContent(true)
        .SetUsesFixed(ActivationTime.NoCost, RechargeRate.LongRest, 1, 0)
        .AddCustomSubFeatures(
            HasModifiedUses.Marker,
            new ModifyPowerPoolAmountPowerSpellPoints())
        .AddToDB();

    internal static void LateLoad()
    {
        EnumerateSlotsPerLevel(CasterProgression.Full, SpellPointsFullCastingSlots, true);
        EnumerateSlotsPerLevel(CasterProgression.Half, SpellPointsHalfCastingSlots, true);
        EnumerateSlotsPerLevel(CasterProgression.HalfRoundUp, SpellPointsHalfRoundUpCastingSlots, true);
        EnumerateSlotsPerLevel(CasterProgression.OneThird, SpellPointsOneThirdCastingSlots, true);
        SwitchFeatureDefinitionCastSpellSlots();
    }

    internal static void SwitchFeatureDefinitionCastSpellSlots()
    {
        var db = DatabaseRepository.GetDatabase<FeatureDefinitionCastSpell>();

        foreach (var (name, slotsVanilla, _) in FeatureDefinitionCastSpellTab)
        {
            var featureCastSpell = db.GetElement(name);
            featureCastSpell.slotsPerLevels = UsesLevelOneProgression(name)
                ? SharedSpellsContext.HalfRoundUpCastingSlots
                : slotsVanilla;
        }
    }

    private static bool UsesLevelOneProgression(string name) =>
        (Main.Settings.EnablePaladinSpellCastingAtLevel1 && name == CastSpellPaladin.Name) ||
        (Main.Settings.EnableRangerSpellCastingAtLevel1 && name == CastSpellRanger.Name);

    // ComputeSpellSlots writes capacity counts and GetMaxSlotsNumberOfAllLevels sums those counts.
    // AutoPrepareSpells also uses the numerical capacities when distributing prepared spells.
    // The spell-learning methods only need the unlocked levels, identical in both tables.
    // Leave definitions shared and select a capacity table only for a repertoire with a known owner.
    internal static List<SlotsByLevelDuplet> GetCapacityTable(FeatureDefinitionCastSpell feature,
        RulesetSpellRepertoire repertoire)
    {
        if (RepertoireModes.TryGetValue(repertoire, out var mode) && mode.Points &&
            !UsesLevelOneProgression(feature.Name))
        {
            foreach (var (name, _, points) in FeatureDefinitionCastSpellTab)
            {
                if (feature.Name == name)
                {
                    return points;
                }
            }
        }

        return feature.SlotsPerLevels;
    }

    internal static void BindRepertoires(RulesetCharacterHero hero)
    {
        if (!Modes.TryGetValue(hero, out var mode))
        {
            return;
        }

        foreach (var repertoire in hero.SpellRepertoires)
        {
            RepertoireModes.Remove(repertoire);
            RepertoireModes.Add(repertoire, mode);
        }
    }

    internal static bool CanCastSpellOfLevel(RulesetCharacter rulesetCharacter, int level)
    {
        var remaining = GetRemainingSpellPoints(rulesetCharacter);

        return remaining >= SpellCostByLevel[level];
    }

    internal static bool IsSpellPointsEnabled(this RulesetCharacter character)
    {
        return character is RulesetCharacterHero hero && Modes.TryGetValue(hero, out var mode) && mode.Points;
    }

    // The stock object reader seeks to the end of the hero after reading its known elements.
    // An absent disk field identifies a legacy hero. In multiplayer the host loads the saved party
    // and resolves that choice before sharing it. Peers read the explicit mode from the network.
    internal static void SerializeMode(RulesetCharacterHero hero, IElementsSerializer serializer)
    {
        if (serializer is not BinarySerializer binary)
        {
            return;
        }

        var mode = Modes.GetOrCreateValue(hero);
        if (serializer.Mode == Serializer.SerializationMode.Read)
        {
            mode.Points = binary.persistentContext && !LevelDownContext.IsNextElement(binary, ModeElement)
                ? Main.Settings.UseAlternateSpellPointsSystem
                : serializer.SerializeElement(ModeElement, false);

            // Only drop the pool here. A points-mode hero missing its pool gets one in PostLoad
            // (InitializeMode), once the hero is complete enough to compute the pool's size.
            if (!mode.Points)
            {
                ApplyMode(hero, false);
            }
        }
        else
        {
            serializer.SerializeElement(ModeElement, mode.Points);
        }
    }

    internal static void InitializeMode(RulesetCharacterHero hero)
    {
        if (!Modes.TryGetValue(hero, out var mode))
        {
            mode = Modes.GetOrCreateValue(hero);
            mode.Points = MultiplayerSessionContext.WantedSpellPoints;
        }

        ApplyMode(hero, mode.Points);

        // A save can hold a pool below 0. This runs from RulesetCharacter.PostLoad on every computer that loads
        // the save, so all of them bring it back to 0 the same way. Nothing is logged for a pool at 0 or above,
        // so loading an already repaired hero again is silent.
        if (mode.Points)
        {
            ChangeSpellPoints(hero, SpellPointsRules.PoolChange.Repair, 0, "load");
        }
    }

    // The campaign and location rest wrappers call the real recovery, before RestCompleted can
    // trigger an autosave. The character pool importer and the rest preview bypass both wrappers.
    internal static void FinishRest(RulesetCharacter character, RestType restType)
    {
        if (restType != RestType.LongRest || character is not RulesetCharacterHero hero ||
            hero.IsSpellPointsEnabled() == MultiplayerSessionContext.WantedSpellPoints)
        {
            return;
        }

        var mode = Modes.GetOrCreateValue(hero);
        mode.Points = MultiplayerSessionContext.WantedSpellPoints;
        ApplyMode(hero, mode.Points);
        hero.RefreshSpellRepertoires();
    }

    internal static int GetMaxSpellPoints(this RulesetCharacter rulesetCharacter)
    {
        var usablePower = PowerProvider.Get(PowerSpellPoints, rulesetCharacter);

        return rulesetCharacter.GetMaxUsesOfPower(usablePower);
    }

    internal static int GetRemainingSpellPoints(this RulesetCharacter rulesetCharacter)
    {
        var usablePower = PowerProvider.Get(PowerSpellPoints, rulesetCharacter);

        return rulesetCharacter.GetRemainingUsesOfPower(usablePower);
    }

    // Gives back points up to the pool's maximum, for a feature that recovers spell slots. A pool that is already
    // above its maximum keeps its points.
    internal static void AddSpellPoints(this RulesetCharacter rulesetCharacter, int points, string source)
    {
        ChangeSpellPoints(rulesetCharacter, SpellPointsRules.PoolChange.Recover, points, source);
    }

    #region Pool ownership

    // The spell points pool is the remaining uses of PowerSpellPoints. Every change the mod makes to it goes
    // through ChangeSpellPoints, which is the only place that enforces the floor at 0, the recovery cap and the
    // two copies a shape-changed hero has. The one write that stays with the game is its long rest, which
    // recharges the power to its maximum.

    private static RulesetUsablePower GetPoolCopy(RulesetCharacter character)
    {
        // Not PowerProvider.Get: for a character without the power it returns a new, detached usable power, and
        // a write to that object would be lost.
        return character.UsablePowers.FirstOrDefault(x => x.PowerDefinition == PowerSpellPoints);
    }

    // The form a hero currently has through a shape change (Wild Shape), or null.
    // The game makes a separate character for the form and swaps it into the party in the hero's place
    // (RulesetImplementationManagerLocation.ApplyShapeChangeForm). The form browses the hero's features
    // (RulesetCharacterMonster.EnumerateFeaturesToBrowse), so its GrantPowers gives it its own usable power for
    // the pool, which MulticlassWildshapeContext fills from the hero and SetupFromSubstituteCharacter copies
    // back when the form ends.
    private static RulesetCharacterMonster GetActiveForm(RulesetCharacterHero hero)
    {
        var characterService = ServiceRepository.GetService<IGameLocationCharacterService>();

        if (characterService == null)
        {
            return null;
        }

        // The party and guest lists are part of the synchronized game state and are walked in their own order,
        // so every computer finds the same form.
        foreach (var locationCharacter in characterService.PartyCharacters)
        {
            if (locationCharacter.RulesetCharacter is RulesetCharacterMonster monster &&
                monster.OriginalFormCharacter == hero)
            {
                return monster;
            }
        }

        foreach (var locationCharacter in characterService.GuestCharacters)
        {
            if (locationCharacter.RulesetCharacter is RulesetCharacterMonster monster &&
                monster.OriginalFormCharacter == hero)
            {
                return monster;
            }
        }

        return null;
    }

    // The points the hero has now. While the hero is shape-changed the form's copy is the one in use: it is what
    // the game shows and compares between computers, and what is copied back over the hero's when the form ends.
    private static int GetPool(RulesetCharacterHero hero)
    {
        var form = GetActiveForm(hero);
        var pool = (form == null ? null : GetPoolCopy(form)) ?? GetPoolCopy(hero);

        return pool?.remainingUses ?? 0;
    }

    // Changes the pool of the hero behind "character" (the hero itself or its shape-changed form).
    // - The value is read from the copy in use and the result is written to both copies, so neither the copy made
    //   when a form starts nor the copy back when it ends can bring back an older value.
    // - A result below 0 becomes 0 and is logged with what asked for it. "source" names the caller (the cast, the
    //   feature or the spell list) and "level" the spell level involved, 0 when there is none.
    // - A hero whose own casting mode isn't spell points has no pool and is left alone.
    // The inputs are the hero's saved state and the arguments, so the same call gives the same pool on every
    // computer of a multiplayer game. Returns the pool after the change.
    internal static int ChangeSpellPoints(
        RulesetCharacter character, SpellPointsRules.PoolChange kind, int amount, string source, int level = 0)
    {
        var hero = character?.GetOriginalHero();

        if (hero == null || !hero.IsSpellPointsEnabled())
        {
            return 0;
        }

        var heroPool = GetPoolCopy(hero);
        var form = character as RulesetCharacterMonster ?? GetActiveForm(hero);
        var formPool = form == null ? null : GetPoolCopy(form);
        var poolInUse = formPool ?? heroPool;

        if (poolInUse == null)
        {
            return 0;
        }

        var before = poolInUse.remainingUses;
        var result = SpellPointsRules.ChangePool(kind, before, amount, hero.GetMaxSpellPoints());

        if (result.Floored)
        {
            // Always written to the mod's log: a pool below 0 means some path spent points that weren't there.
            Main.Info(
                $"Spell points: [{hero.Name}] pool kept at 0. source={source}, level={level}, change={kind}, " +
                $"before={before}, delta={result.Attempted - before}, attempted={result.Attempted}, " +
                $"applied={result.Applied}");
        }

        if (heroPool != null)
        {
            heroPool.remainingUses = result.Applied;
        }

        if (formPool != null)
        {
            formPool.remainingUses = result.Applied;
        }

        return result.Applied;
    }

    // Brings a shape-changed form's own copy of the pool back to 0 when a save holds it below 0. The form is
    // loaded as a character of its own, possibly before its hero, so its copy is repaired on its own here; the
    // hero's copy is repaired by InitializeMode. Both run from RulesetCharacter.PostLoad, which every computer
    // runs when it loads the save, so all of them repair the same way.
    internal static void RepairFormPool(RulesetCharacterMonster form)
    {
        var formPool = GetPoolCopy(form);

        if (formPool == null || formPool.remainingUses >= 0)
        {
            return;
        }

        Main.Info(
            $"Spell points: [{form.Name}] pool kept at 0. source=load (shape-changed form), level=0, " +
            $"change={SpellPointsRules.PoolChange.Repair}, before={formPool.remainingUses}, " +
            $"delta={-formPool.remainingUses}, attempted={formPool.remainingUses}, applied=0");
        formPool.remainingUses = 0;
    }

    // Carries the pool between a hero and its form when the form starts ("from" is the hero) or ends ("from" is
    // the form). The mod copies every usable power's remaining uses across at both moments; this runs right after
    // and keeps the copy at 0 or above, so a value below 0 can't travel in either direction.
    internal static void CopyPoolBetweenForms(RulesetCharacter from, RulesetCharacter to)
    {
        var source = GetPoolCopy(from);
        var target = GetPoolCopy(to);

        if (source == null || target == null)
        {
            return;
        }

        if (source.remainingUses < 0)
        {
            Main.Info(
                $"Spell points: [{to.Name}] pool kept at 0. source=shape change ({from.Name}), level=0, " +
                $"change={SpellPointsRules.PoolChange.Repair}, before={source.remainingUses}, " +
                $"delta={-source.remainingUses}, attempted={source.remainingUses}, applied=0");
        }

        target.remainingUses = Math.Max(0, source.remainingUses);
    }

    #endregion

    internal static void HideSpellSlots(RulesetCharacter character, RectTransform table)
    {
        if (!character.IsSpellPointsEnabled() ||
            (character is RulesetCharacterHero hero &&
             SharedSpellsContext.GetWarlockSpellRepertoire(hero) != null))
        {
            return;
        }

        for (var index = 0; index < table.childCount; ++index)
        {
            var component = table.GetChild(index).GetComponent<SlotStatus>();

            component.Used.gameObject.SetActive(false);
            component.Available.gameObject.SetActive(false);
        }
    }

    internal static void DisplayRemainingSpellPointsOnCastActions(GuiCharacterAction guiCharacterAction,
        RectTransform useSlotsTable, GuiLabel highSlotNumber, GuiLabel attackNumber)
    {
        if (!guiCharacterAction.ActingCharacter.RulesetCharacter.IsSpellPointsEnabled() || !guiCharacterAction.ActionDefinition.IsCastSpellAction())
        {
            return;
        }

        var rulesetCharacter = guiCharacterAction.ActingCharacter.RulesetCharacter;

        // a hero whose spellcasting gives no spell points (a Warlock without another casting class: pact slots
        // don't count towards the pool) gets no points counter; the game's Cast Spell action has no counter of
        // its own, so the button shows none
        if (GetMaxSpellPoints(rulesetCharacter) <= 0)
        {
            return;
        }

        var remainingSpellPoints = GetRemainingSpellPoints(rulesetCharacter).ToString();

        if (!highSlotNumber)
        {
            attackNumber.Text = remainingSpellPoints;
            attackNumber.transform.parent.gameObject.SetActive(true);
            return;
        }

        highSlotNumber.gameObject.SetActive(true);
        useSlotsTable.gameObject.SetActive(false);
        highSlotNumber.Text = remainingSpellPoints;
        highSlotNumber.GuiTooltip.Content =
            Gui.Format("Screen/&SpellAlternatePointsTooltip", remainingSpellPoints);
    }

    // NPCs don't have an inspection screen so safe to have a hero here
    internal static void DisplayMaxSpellPointsOnInspectionScreen(
        CharacterInspectionScreen __instance, RulesetCharacterHero heroCharacter)
    {
        var maxSpellPoints = GetMaxSpellPoints(heroCharacter).ToString();

        for (var i = 0; i < __instance.spellPanelsContainer.childCount; i++)
        {
            var child = __instance.spellPanelsContainer.GetChild(i);
            var repertoireTitle = child.GetChild(1).GetChild(1).GetComponent<TextMeshProUGUI>();
            var spellRepertoire = __instance.InspectedCharacter.RulesetCharacterHero.SpellRepertoires[i];

            if (heroCharacter.IsSpellPointsEnabled() &&
                (SharedSpellsContext.IsMulticaster(heroCharacter) ||
                 SharedSpellsContext.GetWarlockSpellRepertoire(heroCharacter) == null) &&
                spellRepertoire.SpellCastingFeature.SpellCastingOrigin
                    is CastingOrigin.Class
                    or CastingOrigin.Subclass)
            {
                var postfix = Gui.Format("Screen/&SpellAlternatePointsCostTooltip", maxSpellPoints);

                repertoireTitle.text = Gui.Localize("Screen/&RepertoireSpellsTitle") + ": " + postfix;
            }
            else
            {
                repertoireTitle.text = Gui.Localize("Screen/&RepertoireSpellsTitle");
            }
        }
    }

    internal static void DisplayCostOnSpellLevelBlocks(
        SlotStatusTable slotStatusTable, SlotStatus slotStatus, int slotLevel, int spellsAtLevel)
    {
        var cost = SpellCostByLevel[slotLevel].ToString();

        slotStatus.Used.gameObject.SetActive(false);
        slotStatus.Available.gameObject.SetActive(false);
        slotStatusTable.slotsText.gameObject.SetActive(true);
        slotStatusTable.slotsText.Text =
            spellsAtLevel < 2 ? cost : Gui.Format("Screen/&SpellAlternatePointsCostTooltip", cost);
    }

    private static void ApplyMode(RulesetCharacterHero hero, bool points)
    {
        BindRepertoires(hero);
        // A legacy save can contain either or both references. Preserve the deserialized instance
        // (including zero remaining uses) and initialize a rested pool only if it is absent.
        if (!points)
        {
            foreach (var features in hero.ActiveFeatures.Values)
            {
                features.RemoveAll(x => x == PowerSpellPoints);
            }

            hero.UsablePowers.RemoveAll(x => x.PowerDefinition == PowerSpellPoints);
            return;
        }

        if (!hero.ActiveFeatures.TryGetValue(AttributeDefinitions.TagRace, out var raceFeatures))
        {
            raceFeatures = [];
            hero.ActiveFeatures.Add(AttributeDefinitions.TagRace, raceFeatures);
        }

        if (!raceFeatures.Contains(PowerSpellPoints))
        {
            raceFeatures.Add(PowerSpellPoints);
        }

        if (hero.UsablePowers.All(x => x.PowerDefinition != PowerSpellPoints))
        {
            // PowerProvider.Get returns a detached usable power for a hero that has none; it becomes the hero's
            // pool once added, and the pool writer then fills it to its maximum.
            hero.UsablePowers.Add(PowerProvider.Get(PowerSpellPoints, hero));
            ChangeSpellPoints(hero, SpellPointsRules.PoolChange.Initialize, 0, "new pool");
        }
    }

    internal static void ConsumeSlotsAtLevelsPointsCannotCastAnymore(
        RulesetCharacter character,
        RulesetSpellRepertoire repertoire,
        int slotLevel, bool consume = true, bool isMulticaster = false)
    {
        // consume points
        if (consume)
        {
            ChangeSpellPoints(character, SpellPointsRules.PoolChange.Spend, SpellCostByLevel[slotLevel],
                $"slot spend ({repertoire.SpellCastingFeature?.Name})", slotLevel);
        }

        // read after the write: the levels marked below depend on what is left
        var usablePower = PowerProvider.Get(PowerSpellPoints, character);

        // NPCs cannot be multicasters so try to get a hero here
        var hero = character as RulesetCharacterHero;

        // consume spell slots at levels points cannot cast anymore
        var level = isMulticaster
            ? SharedSpellsContext.GetSharedSpellLevel(hero)
            : repertoire.MaxSpellLevelOfSpellCastingLevel;

        for (var i = level; i > 0; i--)
        {
            if (usablePower.RemainingUses >= SpellCostByLevel[i])
            {
                if (slotLevel > 5)
                {
                    ConsumeSlot(slotLevel);
                }

                continue;
            }

            ConsumeSlot(i);
        }

        repertoire.RepertoireRefreshed?.Invoke(repertoire);

        return;

        void ConsumeSlot(int slot)
        {
            var warlockLevel = SharedSpellsContext.GetWarlockSpellLevel(hero);
            var usedWarlockSlots = 0;

            if (level == warlockLevel &&
                repertoire.usedSpellsSlots.TryGetValue(SharedSpellsContext.PactMagicSlotsTab, out var usedSlots))
            {
                usedWarlockSlots = usedSlots;
            }

            var usedSpellsSlots = repertoire.usedSpellsSlots;

            usedSpellsSlots.TryAdd(slot, 0);
            usedSpellsSlots[slot] = usedWarlockSlots + 1;
        }
    }

    // Set while the conversion below runs. Removing a condition can refresh the character, which calls the
    // conversion again; the inner call would turn the conditions the outer loop still holds into points a second
    // time.
    private static bool _convertingAdditionalSlots;

    internal static void ConvertAdditionalSlotsIntoSpellPointsBeforeRefreshSpellRepertoire(RulesetCharacter character)
    {
        if (_convertingAdditionalSlots)
        {
            return;
        }

        _convertingAdditionalSlots = true;

        try
        {
            var points = RemoveAdditionalSlotConditions(character);

            // A bonus slot is worth its level's cost in points and may take the pool above its maximum. The
            // write comes after the conditions are gone, so each of them is counted once.
            if (points > 0)
            {
                ChangeSpellPoints(character, SpellPointsRules.PoolChange.Bonus, points, "bonus spell slot");
            }
        }
        finally
        {
            _convertingAdditionalSlots = false;
        }
    }

    // Removes every condition that grants additional spell slots and returns what those slots cost in points.
    private static int RemoveAdditionalSlotConditions(RulesetCharacter character)
    {
        var points = 0;

        // need ToArray to avoid enumerator issues with RemoveCondition
        foreach (var activeCondition in character.ConditionsByCategory
                     .SelectMany(x => x.Value)
                     .ToArray())
        {
            var removeCondition = false;

            foreach (var magicAffinity in activeCondition.ConditionDefinition.Features
                         .OfType<FeatureDefinitionMagicAffinity>()
                         .Where(x => x.AdditionalSlots.Count > 0))
            {
                // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator
                foreach (var additionalSlot in magicAffinity.AdditionalSlots)
                {
                    var slotCount = additionalSlot.SlotsNumber;
                    var slotLevel = additionalSlot.SlotLevel;
                    points += slotCount * SpellCostByLevel[slotLevel];

                    removeCondition = true;
                }
            }

            if (removeCondition)
            {
                character.RemoveCondition(activeCondition);
            }
        }

        return points;
    }

    // Refreshes the cast-spell action items when a flexible-casting choice closes, so the costs shown on them
    // match the new balance. Only a caster whose own mode is spell points shows those costs.
    internal static void RefreshActionPanelAfterFlexibleCastingItem(RulesetCharacter caster)
    {
        if (caster == null || !caster.IsSpellPointsEnabled())
        {
            return;
        }

        var gameLocationScreenExploration = Gui.GuiService.GetScreen<GameLocationScreenExploration>();

        if (gameLocationScreenExploration.Visible)
        {
            // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator
            foreach (var panel in gameLocationScreenExploration.CharacterControlPanel.ActionPanels)
            {
                foreach (var characterActionItem in
                         panel.actionItems.Where(x =>
                             x.CurrentItemForm.GuiCharacterAction.ActionDefinition.IsCastSpellAction()))
                {
                    characterActionItem.CurrentItemForm.Refresh();
                }
            }

            return;
        }

        var gameLocationScreenBattle = Gui.GuiService.GetScreen<GameLocationScreenBattle>();

        // ReSharper disable once InvertIf
        if (gameLocationScreenBattle.Visible)
        {
            // ReSharper disable once ForeachCanBePartlyConvertedToQueryUsingAnotherGetEnumerator
            foreach (var panel in gameLocationScreenBattle.CharacterControlPanel.ActionPanels)
            {
                foreach (var characterActionItem in
                         panel.actionItems.Where(x =>
                             x.CurrentItemForm.GuiCharacterAction.ActionDefinition.IsCastSpellAction()))
                {
                    characterActionItem.CurrentItemForm.Refresh();
                }
            }
        }
    }

    private sealed class ModifyPowerPoolAmountPowerSpellPoints : IModifyPowerPoolAmount
    {
        private static readonly List<int> SpellPointsByLevel =
        [
            0, 4, 6, 14, 17,
            // 5
            27, 32, 38, 44, 57,
            // 10
            64, 73, 73, 83, 83,
            // 15
            94, 94, 107, 114, 123,
            // 20
            133
        ];

        public FeatureDefinitionPower PowerPool => PowerSpellPoints;

        public int PoolChangeAmount(RulesetCharacter character)
        {
            switch (character)
            {
                case RulesetCharacterHero hero:
                {
                    var casterLevel = GetCasterLevel(hero);

                    return SpellPointsByLevel[casterLevel];
                }
                case RulesetCharacterMonster monster when
                    monster.SpellRepertoires.Count > 0:

                    return SpellPointsByLevel[monster.SpellRepertoires[0].MaxSpellLevelOfSpellCastingLevel];
                default:
                    return 0;
            }
        }

        private static int GetCasterLevel(RulesetCharacterHero hero)
        {
            if (SharedSpellsContext.IsMulticaster(hero))
            {
                return SharedSpellsContext.GetSharedCasterLevel(hero);
            }

            var spellRepertoire = hero.SpellRepertoires.FirstOrDefault(x =>
                x.SpellCastingFeature.SpellCastingOrigin
                    is CastingOrigin.Class
                    or CastingOrigin.Subclass);

            if (spellRepertoire == null)
            {
                return 0;
            }

            // Only the casting class's levels count, as for spell slots: a Cleric 10 / Barbarian 2 has the pool of a
            // level 10 caster, not of level 12.
            var classLevel = GetCastingClassLevel(hero, spellRepertoire);
            var casterType = SharedSpellsContext.GetCasterTypeForClassOrSubclass(
                spellRepertoire.SpellCastingClass?.Name, spellRepertoire.SpellCastingSubclass?.Name);

            return casterType switch
            {
                CasterProgression.Full => classLevel,
                CasterProgression.Half when classLevel <= 1 => 0,
                CasterProgression.Half => (classLevel + 1) / 2,
                CasterProgression.HalfRoundUp => (classLevel + 1) / 2,
                CasterProgression.OneThird => (classLevel + 2) / 3,
                _ => 0
            };
        }

        // The levels of the class the repertoire casts for. A class repertoire names its class; a subclass
        // repertoire (an Arcane Trickster's, an Eldritch Knight's) names only the subclass, so its class is the one
        // the hero took that subclass in.
        private static int GetCastingClassLevel(RulesetCharacterHero hero, RulesetSpellRepertoire repertoire)
        {
            var castingClass = repertoire.SpellCastingClass;

            if (!castingClass && repertoire.SpellCastingSubclass)
            {
                castingClass = hero.ClassesAndSubclasses
                    .FirstOrDefault(x => x.Value == repertoire.SpellCastingSubclass).Key;
            }

            return castingClass && hero.ClassesAndLevels.TryGetValue(castingClass, out var level) ? level : 0;
        }
    }
}
