using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Classes;
using SolastaUnfinishedBusiness.Subclasses;
using static FeatureDefinitionCastSpell;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.CharacterClassDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.CharacterSubclassDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionPowers;
using static SolastaUnfinishedBusiness.Builders.Features.FeatureDefinitionCastSpellBuilder;

namespace SolastaUnfinishedBusiness.Models;

internal static class SharedSpellsContext
{
    internal const int PactMagicSlotsTab = -1;

    internal static readonly Dictionary<string, BaseDefinition> RecoverySlots = new()
    {
        { PowerCircleLandNaturalRecovery.Name, Druid },
        { PowerWizardArcaneRecovery.Name, Wizard },
        { Level20Context.PowerWarlockEldritchMasterName, Warlock },
        { WizardSpellMaster.PowerSpellMasterBonusRecoveryName, Wizard }
    };

    internal static readonly Dictionary<string, CasterProgression> ClassCasterType = new()
    {
        { Bard.Name, CasterProgression.Full },
        { Cleric.Name, CasterProgression.Full },
        { Druid.Name, CasterProgression.Full },
        { Sorcerer.Name, CasterProgression.Full },
        { Wizard.Name, CasterProgression.Full },
        { Paladin.Name, CasterProgression.Half },
        { Ranger.Name, CasterProgression.Half },
        { InventorClass.ClassName, CasterProgression.HalfRoundUp }
    };

    internal static readonly Dictionary<string, CasterProgression> SubclassCasterType = new()
    {
        { MartialSpellblade.Name, CasterProgression.OneThird },
        { RoguishArcaneScoundrel.Name, CasterProgression.OneThird },
        { RoguishShadowCaster.Name, CasterProgression.OneThird },
        { MartialSpellShield.FullName, CasterProgression.OneThird }
    };

    // supports custom MaxSpellLevelOfSpellCastLevel behaviors
    internal static bool UseMaxSpellLevelOfSpellCastingLevelDefaultBehavior { get; private set; }

    // supports auto prepared spells scenarios on subs
    internal static CasterProgression GetCasterTypeForClassOrSubclass(
        [CanBeNull] string characterClassDefinition,
        string characterSubclassDefinition)
    {
        if (characterClassDefinition != null && ClassCasterType.TryGetValue(characterClassDefinition, out var value1))
        {
            return value1;
        }

        if (characterSubclassDefinition != null &&
            SubclassCasterType.TryGetValue(characterSubclassDefinition, out var value2))
        {
            return value2;
        }

        return CasterProgression.None;
    }

    // need the null check for companions who don't have repertoires
    internal static bool IsMulticaster([CanBeNull] RulesetCharacterHero rulesetCharacterHero)
    {
        return rulesetCharacterHero != null
               && rulesetCharacterHero.SpellRepertoires
                   .Count(IsSharedSpellList) > 1;
    }

    // A spell list that takes part in multiclass spellcasting: a class or subclass list whose class has a caster
    // progression (its levels count towards the shared slots), or the Warlock's (pact slots are spent and
    // restored through the same slot table). Racial and feat lists, and a class list with no caster progression
    // such as a Way of Light Monk's, keep their own slot table, are never mirrored, and don't make a hero a
    // multiclass caster.
    internal static bool IsSharedSpellList([CanBeNull] RulesetSpellRepertoire repertoire)
    {
        var feature = repertoire?.SpellCastingFeature;

        if (!feature || feature.SpellCastingOrigin is not (CastingOrigin.Class or CastingOrigin.Subclass))
        {
            return false;
        }

        return repertoire.SpellCastingClass == Warlock ||
               GetCasterTypeForClassOrSubclass(
                   repertoire.SpellCastingClass?.Name, repertoire.SpellCastingSubclass?.Name) !=
               CasterProgression.None;
    }

    // Whether this spell list of the hero shares slots with another of its lists: the hero is a multiclass caster
    // and the list is one of those that take part. A list for which this is false is shown and spent like a
    // single caster's, even on a multiclass hero.
    internal static bool SharesSlots([CanBeNull] RulesetCharacterHero hero, [CanBeNull] RulesetSpellRepertoire repertoire)
    {
        return IsMulticaster(hero) && IsSharedSpellList(repertoire);
    }

    // The highest slot level the hero can spend through this spell list: the shared spell level when the list
    // shares slots, the list's own highest level otherwise. The shared level comes from the multiclass caster
    // level, which rounds a single half or third caster's levels down, so it must not be used for a list that
    // stands alone.
    internal static int GetHighestSlotLevel(RulesetCharacterHero hero, RulesetSpellRepertoire repertoire)
    {
        return SharesSlots(hero, repertoire)
            ? GetSharedSpellLevel(hero)
            : MaxSpellLevelOfSpellCastingLevel(repertoire);
    }

    // Slots a Sorcerer makes (Flexible Casting, a Wild Magic surge) come from these conditions, one per slot level
    // I to V. Each carries a MagicAffinityAdditionalSpellSlot<N>, which ComputeSpellSlots adds to the capacity of
    // the level (IL_014e-0155, IL_017a-01c0). The same affinities also come from other features (Wild Resurgence,
    // Bolstering Magic), so a made slot is told apart by its condition, not by the affinity.
    internal const int MaxMadeSlotLevel = 5;

    private static ConditionDefinition MadeSlotCondition(int slotLevel)
    {
        return slotLevel switch
        {
            1 => DatabaseHelper.ConditionDefinitions.ConditionAdditionalSpellSlot1,
            2 => DatabaseHelper.ConditionDefinitions.ConditionAdditionalSpellSlot2,
            3 => DatabaseHelper.ConditionDefinitions.ConditionAdditionalSpellSlot3,
            4 => DatabaseHelper.ConditionDefinitions.ConditionAdditionalSpellSlot4,
            5 => DatabaseHelper.ConditionDefinitions.ConditionAdditionalSpellSlot5,
            _ => null
        };
    }

    // How many made-slot conditions of "slotLevel" the character carries (each adds one slot of that level).
    internal static int MadeSlotConditionsAt([CanBeNull] RulesetCharacter character, int slotLevel)
    {
        var condition = MadeSlotCondition(slotLevel);

        if (character == null || !condition)
        {
            return 0;
        }

        return character.ConditionsByCategory
            .SelectMany(x => x.Value)
            .Count(x => x.ConditionDefinition == condition);
    }

    // Whether a made slot counts on this spell list: slots (not spell points), a hero with Sorcerer levels, and the
    // Sorcerer's own list or a list sharing slots with it. Racial, feat and own-slot lists never count it, and a
    // made slot is never a pact slot.
    internal static bool CountsMadeSlots([CanBeNull] RulesetCharacterHero hero, [CanBeNull] RulesetSpellRepertoire repertoire)
    {
        return hero != null && !hero.IsSpellPointsEnabled() && MadeSlotsBelongTo(hero, repertoire);
    }

    // Whether this spell list is one a made slot belongs to, whatever the casting mode: the Sorcerer's own list or a
    // list sharing slots with it, on a hero with Sorcerer levels.
    private static bool MadeSlotsBelongTo([CanBeNull] RulesetCharacterHero hero, [CanBeNull] RulesetSpellRepertoire repertoire)
    {
        if (hero == null || repertoire == null ||
            !hero.ClassesAndLevels.TryGetValue(Sorcerer, out var sorcererLevels) || sorcererLevels <= 0)
        {
            return false;
        }

        if (repertoire.SpellCastingClass == Sorcerer && repertoire.SpellCastingFeature &&
            repertoire.SpellCastingFeature.SpellCastingOrigin is CastingOrigin.Class or CastingOrigin.Subclass)
        {
            return true;
        }

        var sorcererRepertoire = hero.SpellRepertoires.FirstOrDefault(x => x.SpellCastingClass == Sorcerer);

        return SharesSlots(hero, repertoire) && SharesSlots(hero, sorcererRepertoire);
    }

    // The features RulesetCharacter.RefreshSpellRepertoires hands to one spell list's ComputeSpellSlots (IL_0059-0060).
    // The game passes the character's whole feature list to every list, so a slot made with a made-slot condition
    // would also add a use to a racial or feat list (a Tiefling Sorcerer's racial Hellish Rebuke). For a list a made
    // slot doesn't belong to, this returns a copy without one MagicAffinityAdditionalSpellSlot<N> per active
    // made-slot condition of level N; the same affinity from another source (Wild Resurgence, Bolstering Magic)
    // stays, as only as many occurrences are taken out as there are conditions. The character's own list is left
    // untouched for the next spell lists and the multiclass rebuild. Derived from the loaded conditions, so every
    // computer gets the same capacities without anything new being saved or sent.
    [UsedImplicitly]
    internal static List<FeatureDefinition> FeaturesForSlotsOf(RulesetActor actor, RulesetSpellRepertoire repertoire)
    {
        var features = actor.FeaturesToBrowse;

        if (actor is not RulesetCharacterHero hero || MadeSlotsBelongTo(hero, repertoire))
        {
            return features;
        }

        List<FeatureDefinition> copy = null;

        for (var slotLevel = 1; slotLevel <= MaxMadeSlotLevel; slotLevel++)
        {
            var conditions = MadeSlotConditionsAt(hero, slotLevel);

            if (conditions == 0)
            {
                continue;
            }

            var affinity = MadeSlotCondition(slotLevel).Features.FirstOrDefault(x => x is ISpellCastingAffinityProvider);

            if (!affinity)
            {
                continue;
            }

            copy ??= [..features];

            for (var i = 0; i < conditions && copy.Remove(affinity); i++)
            {
                // one occurrence per condition
            }
        }

        return copy ?? features;
    }

    // The slots of "slotLevel" this list can still spend that aren't pact slots: what GetSlotsNumber says is left,
    // less the pact slots its count holds at that level (GetPactSlotsCountedAt), for a list sharing slots.
    internal static int NonPactSlotsLeftAt(RulesetCharacterHero hero, RulesetSpellRepertoire repertoire, int slotLevel)
    {
        repertoire.GetSlotsNumber(slotLevel, out var remaining, out _);

        if (!SharesSlots(hero, repertoire))
        {
            return remaining;
        }

        return remaining - (GetPactSlotsCountedAt(hero, slotLevel) - GetPactUsedSlotsCountedAt(hero, slotLevel));
    }

    // Whether the list can spend a made slot at "slotLevel": the made slot counts there (CountsMadeSlots), a
    // made-slot condition of that level is active, and a non-pact slot is left at it. The game keeps one count per
    // level, so once a level also has ordinary slots, which kind is left can't be told; a spent made slot has no
    // identity of its own. Used where a made level must be recognised inside the list's normal range too.
    internal static bool HoldsMadeSlotAt(
        [CanBeNull] RulesetCharacterHero hero, [CanBeNull] RulesetSpellRepertoire repertoire, int slotLevel)
    {
        return slotLevel is > 0 and <= MaxMadeSlotLevel &&
               CountsMadeSlots(hero, repertoire) &&
               MadeSlotConditionsAt(hero, slotLevel) > 0 &&
               NonPactSlotsLeftAt(hero, repertoire, slotLevel) > 0;
    }

    // Whether "slotLevel" is above the list's normal highest level and holds a made slot (HoldsMadeSlotAt). A
    // Sorcerer can make a slot up to level V whatever its own level, with sorcery points from anywhere, so a list
    // whose normal highest is I can have a slot at V and nothing between. Callers extend their scans to such a
    // level only, keeping their own ceiling otherwise.
    internal static bool HasMadeSlotAt(
        [CanBeNull] RulesetCharacterHero hero, [CanBeNull] RulesetSpellRepertoire repertoire, int slotLevel)
    {
        return HoldsMadeSlotAt(hero, repertoire, slotLevel) && slotLevel > GetHighestSlotLevel(hero, repertoire);
    }

    // Whether a spell cast through this list can be paid both by a pact slot and by another kind of spellcasting: a
    // multiclass caster with Warlock levels, on a list that shares slots.
    internal static bool HasPactAndOther([CanBeNull] RulesetCharacterHero hero, [CanBeNull] RulesetSpellRepertoire repertoire)
    {
        return hero != null &&
               SharesSlots(hero, repertoire) &&
               GetWarlockSpellRepertoire(hero) != null &&
               GetWarlockSpellLevel(hero) > 0;
    }

    // The level a plain cast of "spell" (no level picked) is made at, for a hero with pact slots and other
    // spellcasting (HasPactAndOther), following the payer rule (SpellPointsRules.PactSlotPays):
    // - a cantrip at level 0;
    // - the spell's own level when it is cast free there, or when the other spellcasting (shared or made slots, or
    //   the points pool) can pay there: below the pact slot level that always comes first;
    // - otherwise, while a pact slot is left and the spell's level is at or below the pact slot level: a Warlock
    //   spell at the pact slot level (a pact slot always casts at its level), any other spell at its own level,
    //   paid by the pact slot;
    // - otherwise false: nothing pays.
    // Reads synced hero state only, so every computer picks the same level.
    internal static bool TryBasicCastLevel(
        RulesetCharacterHero hero, RulesetSpellRepertoire repertoire, SpellDefinition spell, out int slotLevel)
    {
        slotLevel = spell.SpellLevel;

        if (slotLevel <= 0)
        {
            slotLevel = 0;

            return true;
        }

        if (SpellPointsContext.IsFreeCastAtLevel(hero, repertoire, spell, slotLevel) ||
            SpellPointsContext.OtherThanPactCanPay(hero, repertoire, slotLevel))
        {
            return true;
        }

        var pactLevel = GetWarlockSpellLevel(hero);

        if (!HasPactSlotLeft(hero) || slotLevel > pactLevel ||
            (Main.Settings.AlwaysSpendPactSlotsFirst && repertoire != GetWarlockSpellRepertoire(hero) &&
             slotLevel != pactLevel))
        {
            return false;
        }

        if (repertoire == GetWarlockSpellRepertoire(hero))
        {
            slotLevel = pactLevel;
        }

        return true;
    }

    // The level a list with unique level slots (the Warlock's) casts a spell at when no level is picked: the
    // panel's plain click (SpellsByLevelBox.OnActivateStandardBox IL_0043-004e) and the AI's cast (CastMagic
    // IL_059d-05a4), both of which ask the list's GetLowestAvailableSlotLevel, which can't tell spells apart. For
    // a hero with pact slots and other spellcasting the answer is TryBasicCastLevel's (the spell's own level when
    // other slots pay there, the pact slot level otherwise; a cantrip stays at 0); when nothing pays, the spell's
    // own level, which the payment check then refuses. Anyone else gets the game's answer.
    internal static int CastLevelForUniqueSlots(RulesetSpellRepertoire repertoire, SpellDefinition spell)
    {
        var hero = repertoire?.GetCaster()?.GetOriginalHero();

        if (!spell || !HasPactAndOther(hero, repertoire))
        {
            return repertoire?.GetLowestAvailableSlotLevel() ?? 0;
        }

        return TryBasicCastLevel(hero, repertoire, spell, out var slotLevel) ? slotLevel : spell.SpellLevel;
    }

    // The level an automatic cast with no level choice of its own makes "spell" at, for a hero with pact slots and
    // other spellcasting: the AI's teleport (SpecialMove, which takes the spell's own level, IL_0206-0244). A
    // Mystic Arcanum spell and anyone else keep "gameLevel".
    internal static int CastLevelForAutomaticCast(RulesetSpellRepertoire repertoire, SpellDefinition spell, int gameLevel)
    {
        var hero = repertoire?.GetCaster()?.GetOriginalHero();

        if (!spell || !HasPactAndOther(hero, repertoire) || repertoire.IsMysticArcanumSpell(spell))
        {
            return gameLevel;
        }

        return TryBasicCastLevel(hero, repertoire, spell, out var slotLevel) ? slotLevel : gameLevel;
    }

    // The level a cast with no level picker makes "spell" at through "repertoire": the lowest level something can
    // pay for (ReactionChoiceContext.TryLowestLegalLevel: a free cast, a slot of that level or higher, a Sorcerer's
    // made slot above the list's highest level; the payer rule then decides between a pact slot and other
    // spellcasting). "gameLevel" when no level can pay or the spell is a cantrip. Used for a non-ritual Identify
    // cast on an item from the inventory and a spell cast while travelling on the world map (Goodberry, Create
    // Food), which would otherwise cast at the list's lowest level with a slot, or at the spell's own level.
    internal static int LowestLegalCastLevel(int gameLevel, RulesetSpellRepertoire repertoire, SpellDefinition spell)
    {
        var caster = repertoire?.GetCaster();

        if (caster == null || !spell || spell.SpellLevel <= 0)
        {
            return gameLevel;
        }

        return ReactionChoiceContext.TryLowestLegalLevel(caster, repertoire, spell, out var slotLevel)
            ? slotLevel
            : gameLevel;
    }

    // The spell lists of a hero that share slots, in the hero's own order.
    internal static IEnumerable<RulesetSpellRepertoire> GetSharedSpellLists(RulesetCharacterHero hero)
    {
        return hero.SpellRepertoires.Where(IsSharedSpellList);
    }

    // Gives back "count" spent pact slots, no more than are spent. A multiclass caster's slot table counts a
    // spent pact slot under PactMagicSlotsTab and again at every level up to the pact slot level, in each shared
    // spell list (RulesetSpellRepertoirePatcher.SpendWarlockSlots), so all of those entries are lowered
    // together; a lone Warlock's table counts it at the pact slot level only.
    internal static void RestorePactSlots(RulesetCharacterHero hero, int count)
    {
        var warlockRepertoire = GetWarlockSpellRepertoire(hero);

        if (warlockRepertoire == null)
        {
            return;
        }

        var restored = Math.Min(count, GetWarlockUsedSlots(hero));

        if (restored <= 0)
        {
            return;
        }

        var warlockSpellLevel = GetWarlockSpellLevel(hero);

        if (!IsMulticaster(hero))
        {
            warlockRepertoire.usedSpellsSlots[warlockSpellLevel] -= restored;
            warlockRepertoire.RepertoireRefreshed?.Invoke(warlockRepertoire);

            return;
        }

        foreach (var spellRepertoire in GetSharedSpellLists(hero))
        {
            for (var i = PactMagicSlotsTab; i <= warlockSpellLevel; i++)
            {
                if (i != 0 && spellRepertoire.usedSpellsSlots.TryGetValue(i, out var used))
                {
                    spellRepertoire.usedSpellsSlots[i] = Math.Max(0, used - restored);
                }
            }

            spellRepertoire.RepertoireRefreshed?.Invoke(spellRepertoire);
        }
    }

    // Whether a multiclass caster's pact slots are left out of a level's slot count. The slot table holds the pact
    // slots at every level up to the pact slot level (RulesetCharacterPatcher builds the capacities that way), but
    // with "Always spend Warlock pact slots first" a pact slot pays only for a cast at its own level
    // (SpellPointsRules.PactSlotPays). Below that level only the other spellcasting (the shared slots or the points
    // pool) can pay, so only it may make the level available; otherwise the game would offer a level that nothing
    // pays for, and the cast would go through for free. With the setting off a pact slot pays below its level too,
    // and the count keeps it.
    internal static bool PactSlotsLeftOutAt([CanBeNull] RulesetCharacterHero hero, int slotLevel)
    {
        return Main.Settings.AlwaysSpendPactSlotsFirst &&
               slotLevel > 0 &&
               slotLevel < GetWarlockSpellLevel(hero) &&
               IsMulticaster(hero);
    }

    // Whether "slotLevel"'s slot count of a shared spell list holds the pact slots: from level I up to the pact slot
    // level, unless they are left out there (PactSlotsLeftOutAt). Above the pact slot level the table has none.
    private static bool PactSlotsCountedAt(RulesetCharacterHero hero, int slotLevel)
    {
        return slotLevel > 0 && slotLevel <= GetWarlockSpellLevel(hero) && !PactSlotsLeftOutAt(hero, slotLevel);
    }

    // The pact slots counted in "slotLevel"'s slot count of a shared spell list (PactSlotsCountedAt): all of them or
    // none. What a display or a check subtracts from GetSlotsNumber's answer to get the shared part, so that it
    // takes off exactly what the count holds.
    internal static int GetPactSlotsCountedAt(RulesetCharacterHero hero, int slotLevel)
    {
        return PactSlotsCountedAt(hero, slotLevel) ? GetWarlockMaxSlots(hero) : 0;
    }

    // The spent pact slots counted in "slotLevel"'s slot count of a shared spell list, as GetPactSlotsCountedAt.
    internal static int GetPactUsedSlotsCountedAt(RulesetCharacterHero hero, int slotLevel)
    {
        return PactSlotsCountedAt(hero, slotLevel) ? GetWarlockUsedSlots(hero) : 0;
    }

    // Adds to an AI's list of spells castable without an upcast the Warlock spells it would cast with a pact slot at
    // the pact slot level. RulesetCharacter.FillAvailableMagicEffectList asks for a slot at each spell's own level
    // (IL_009c-00b0), and below the pact slot level the pact slots can be left out of that answer
    // (LeavePactSlotsOut). The AI's CastMagic casts a spell through the first spell list that knows it
    // (GetSpellRepertoireFromDefinition, IL_0579) and, for a list with unique level slots such as the Warlock's, at
    // that list's GetLowestAvailableSlotLevel (IL_058b-05a4), which answers the pact slot level while a pact slot is
    // left (RulesetSpellRepertoirePatcher). So a spell is added only when that first list is the Warlock's and a
    // pact slot is left: the cast is then paid by a pact slot at its own level. A spell the first list is another
    // one for (a Paladin and Warlock spell, Paladin list first) would be cast at its own level, which nothing pays.
    // Only the lists that lead to CastMagic's cast get these spells (FillAvailableMagicEffectListForCasting): the
    // AI's other readers of FillAvailableMagicEffectList (teleport positions, special moves) don't cast through
    // CastMagic, so a spell added for them would be used at its own level or not cast at all.
    internal static void AddPactSlotLevelSpells(RulesetCharacter character, List<IMagicEffect> availableMagicEffects)
    {
        if (!Main.Settings.AlwaysSpendPactSlotsFirst || character is not RulesetCharacterHero hero)
        {
            return;
        }

        var warlockRepertoire = GetWarlockSpellRepertoire(hero);

        if (warlockRepertoire == null ||
            warlockRepertoire.SpellCastingFeature?.UniqueLevelSlots != true ||
            GetWarlockMaxSlots(hero) - GetWarlockUsedSlots(hero) <= 0)
        {
            return;
        }

        foreach (var spell in character.UsableSpells)
        {
            if (spell.SpellLevel > 0 &&
                PactSlotsLeftOutAt(hero, spell.SpellLevel) &&
                !availableMagicEffects.Contains(spell) &&
                character.GetSpellRepertoireFromDefinition(spell) == warlockRepertoire &&
                warlockRepertoire.HasSpellReady(spell) &&
                !warlockRepertoire.IsMysticArcanumSpell(spell))
            {
                availableMagicEffects.Add(spell);
            }
        }
    }

    // Stands in for RulesetCharacter.FillAvailableMagicEffectList where the AI builds the spells it plans and casts
    // with CastMagic (SituationalInformation.InitializeAvailableMagicEffectList and CastMagic's own list): the
    // game's list, plus the Warlock spells CastMagic would pay with a pact slot (AddPactSlotLevelSpells). Both
    // callers ask for spells usable without an upcast; a list of cantrips only gets nothing added.
    internal static void FillAvailableMagicEffectListForCasting(
        RulesetCharacter character,
        List<IMagicEffect> availableMagicEffects,
        bool onlyIncludeUseableWithoutUpcast,
        bool sortBySpellLevel,
        bool onlyCantrips)
    {
        character.FillAvailableMagicEffectList(
            availableMagicEffects, onlyIncludeUseableWithoutUpcast, sortBySpellLevel, onlyCantrips);

        if (!onlyIncludeUseableWithoutUpcast || onlyCantrips)
        {
            return;
        }

        AddPactSlotLevelSpells(character, availableMagicEffects);
    }

    // Takes the pact slots out of the game's answer for one level of a shared spell list where they are left out
    // (PactSlotsLeftOutAt). Called after RulesetSpellRepertoire.GetSlotsNumber, which the readers of one level's
    // availability go through: the casting panel, CanUpcastSpell, the reaction prompts, the smite picker, the
    // AI's spell lists and the features that check a level's slots. Readers of the table itself don't:
    // GetRemainingSlotsNumberOfAllLevels counts the pact slots at every level they are written, and
    // GetLowestAvailableSlotLevel answers the pact slot level while a pact slot is left, which a pact slot pays.
    // The table itself isn't changed: spends and short-rest restores keep writing the pact slots at every level,
    // so the answer follows the setting at once when it is switched, and nothing saved or sent depends on it. The answer never goes below 0, which covers a table
    // whose shared part was overspent by an older build.
    internal static void LeavePactSlotsOut(
        RulesetSpellRepertoire repertoire, int slotLevel, ref int remaining, ref int max)
    {
        if (!Main.Settings.AlwaysSpendPactSlotsFirst ||
            slotLevel <= 0 ||
            !IsSharedSpellList(repertoire) ||
            repertoire.GetCaster()?.GetOriginalHero() is not { } hero ||
            !PactSlotsLeftOutAt(hero, slotLevel))
        {
            return;
        }

        var pactMax = GetWarlockMaxSlots(hero);
        var pactRemaining = Math.Max(0, pactMax - GetWarlockUsedSlots(hero));

        max = Math.Max(0, max - pactMax);
        remaining = Math.Max(0, Math.Min(max, remaining - pactRemaining));
    }

    // factor mystic arcanum level if Warlock repertoire
    internal static void FactorMysticArcanum(
        RulesetCharacterHero hero,
        RulesetSpellRepertoire repertoire,
        ref int level)
    {
        if (repertoire.spellCastingClass != Warlock)
        {
            return;
        }

        var warlockLevel = GetWarlockCasterLevel(hero);

        level = (warlockLevel + 1) / 2;
    }

    // need the null check for companions who don't have repertoires
    private static int GetWarlockCasterLevel([CanBeNull] RulesetCharacterHero rulesetCharacterHero)
    {
        if (rulesetCharacterHero == null)
        {
            return 0;
        }

        var warlockLevel = 0;
        var warlock = rulesetCharacterHero.ClassesAndLevels.Keys.FirstOrDefault(x => x == Warlock);

        if (warlock)
        {
            warlockLevel = rulesetCharacterHero.ClassesAndLevels[warlock];
        }

        return warlockLevel;
    }

    internal static int GetWarlockSpellLevel([CanBeNull] RulesetCharacterHero rulesetCharacterHero)
    {
        var warlockLevel = GetWarlockCasterLevel(rulesetCharacterHero);

        return warlockLevel > 0
            ? WarlockCastingSlots[warlockLevel - 1].Slots.IndexOf(0)
            : 0;
    }

    // Scratch lists for GetWarlockMaxSlots, one per nesting depth, so a call made while another is enumerating
    // (from a feature the enumeration touches) never clears the list the outer call is reading. Game code runs on
    // the main thread only.
    private static readonly List<List<FeatureDefinition>> PactFeatureScratch = [];
    private static int _pactFeatureDepth;

    // A Warlock's pact slots: the Warlock level's slots, plus the slots of every Chitinous Boon magic affinity the
    // hero has (the attuned item's property). The features come from the game's own typed enumeration, which covers
    // item properties, feats, conditions and the feature sets of active invocations, and every match it returns is
    // counted. It is read often (each level's slot count of a multiclass Warlock with pact slots spent first, the
    // casting panel, the AI's spell lists), so it reuses a list instead of building new ones.
    internal static int GetWarlockMaxSlots(RulesetCharacterHero rulesetCharacterHero)
    {
        var warlockLevel = GetWarlockCasterLevel(rulesetCharacterHero);
        var slots = warlockLevel > 0 ? WarlockCastingSlots[warlockLevel - 1].Slots[0] : 0;

        if (rulesetCharacterHero == null)
        {
            return slots;
        }

        if (PactFeatureScratch.Count <= _pactFeatureDepth)
        {
            PactFeatureScratch.Add([]);
        }

        var features = PactFeatureScratch[_pactFeatureDepth++];

        try
        {
            features.Clear();
            rulesetCharacterHero.EnumerateFeaturesToBrowse<FeatureDefinitionMagicAffinity>(features);

            var boon = DatabaseHelper.FeatureDefinitionMagicAffinitys.MagicAffinityChitinousBoonAdditionalSpellSlot;

            foreach (var feature in features)
            {
                if (feature != boon)
                {
                    continue;
                }

                foreach (var additionalSlot in boon.AdditionalSlots)
                {
                    slots += additionalSlot.SlotsNumber;
                }
            }

            features.Clear();
        }
        finally
        {
            _pactFeatureDepth--;
        }

        return slots;
    }

    // Whether the hero has a Warlock pact slot left. The spent count is read where each kind of hero keeps it
    // (GetWarlockUsedSlots: the pact slot level's entry for a lone Warlock, PactMagicSlotsTab for a multiclass
    // caster), so the answer is the same on every computer that holds the hero.
    internal static bool HasPactSlotLeft([CanBeNull] RulesetCharacterHero hero)
    {
        return hero != null &&
               GetWarlockSpellRepertoire(hero) != null &&
               GetWarlockMaxSlots(hero) - GetWarlockUsedSlots(hero) > 0;
    }

    // Whether using "invocation" through "repertoire" spends one of the Warlock's pact slots: an invocation that
    // consumes a spell slot (Bewitching Whispers, Dreadful Word, Minions of Chaos, Mire the Mind, Sign of Ill Omen,
    // Thief of Five Fates), used through the Warlock's own spell list. Such an invocation is paid with a pact slot
    // at the pact slot level only, never with another class's slot or the spell points pool, whatever the Shift
    // key or the "spend pact slots first" setting. Read from the definition and the spell list, which every
    // computer holds alike.
    internal static bool SpendsPactSlot([CanBeNull] RulesetInvocation invocation,
        [CanBeNull] RulesetSpellRepertoire repertoire)
    {
        return invocation?.InvocationDefinition != null &&
               invocation.InvocationDefinition.ConsumesSpellSlot &&
               repertoire != null &&
               repertoire.SpellCastingClass == Warlock &&
               repertoire.SpellCastingFeature?.SpellCastingOrigin is CastingOrigin.Class;
    }

    // Whether "effect" is the cast of an invocation paid with a pact slot (SpendsPactSlot) that can't be used now:
    // no pact slot left, or a long-rest invocation already used. The invocation's own IsAvailable answers both
    // (it asks IsSpellSlotAvailableToUse, which RulesetInvocationPatcher answers with the pact slots, and reads
    // the saved "used" flag). Asked with the invocation's own spell list, from state every computer holds alike.
    internal static bool IsUnavailablePactSlotInvocation([CanBeNull] RulesetEffect effect)
    {
        return effect is RulesetEffectSpell { RulesetInvocation: { } invocation } &&
               SpendsPactSlot(invocation, invocation.invocationRepertoire) &&
               !invocation.IsAvailable(invocation.invocationRepertoire);
    }

    internal static int GetWarlockUsedSlots([NotNull] RulesetCharacterHero rulesetCharacterHero)
    {
        var repertoire = GetWarlockSpellRepertoire(rulesetCharacterHero);

        if (repertoire == null)
        {
            return 0;
        }

        var slotLevel = IsMulticaster(rulesetCharacterHero)
            ? PactMagicSlotsTab
            : GetWarlockSpellLevel(rulesetCharacterHero);

        repertoire.usedSpellsSlots.TryGetValue(slotLevel, out var warlockUsedSlots);

        return warlockUsedSlots;
    }

    [CanBeNull]
    internal static RulesetSpellRepertoire GetWarlockSpellRepertoire(
        [NotNull] RulesetCharacterHero rulesetCharacterHero)
    {
        return rulesetCharacterHero.GetClassSpellRepertoire(Warlock);
    }

    internal static int GetSharedCasterLevel([CanBeNull] RulesetCharacterHero rulesetCharacterHero)
    {
        if (rulesetCharacterHero?.ClassesAndLevels == null)
        {
            return 0;
        }

        var casterLevelContext = new CasterLevelContext();

        foreach (var classAndLevel in rulesetCharacterHero.ClassesAndLevels)
        {
            var currentCharacterClassDefinition = classAndLevel.Key;

            rulesetCharacterHero.ClassesAndSubclasses.TryGetValue(currentCharacterClassDefinition,
                out var currentCharacterSubclassDefinition);

            string subclassName = null;

            if (currentCharacterSubclassDefinition)
            {
                subclassName = currentCharacterSubclassDefinition.Name;
            }

            var casterType = GetCasterTypeForClassOrSubclass(
                currentCharacterClassDefinition.Name, subclassName);

            casterLevelContext.IncrementCasterLevel(casterType, classAndLevel.Value);
        }

        return casterLevelContext.GetCasterLevel();
    }

    internal static int GetSharedSpellLevel(RulesetCharacterHero rulesetCharacterHero)
    {
        var sharedCasterLevel = GetSharedCasterLevel(rulesetCharacterHero);

        if (rulesetCharacterHero.IsSpellPointsEnabled())
        {
            return sharedCasterLevel > 0
                ? SpellPointsContext.SpellPointsFullCastingSlots[sharedCasterLevel - 1].Slots.IndexOf(0)
                : 0;
        }

        return sharedCasterLevel > 0 ? FullCastingSlots[sharedCasterLevel - 1].Slots.IndexOf(0) : 0;
    }

    internal static void LateLoad()
    {
        PatchMaxSpellLevelOfSpellCastingLevel();
        EnumerateSlotsPerLevel(CasterProgression.Full, FullCastingSlots);
        EnumerateSlotsPerLevel(CasterProgression.Half, HalfCastingSlots);
        EnumerateSlotsPerLevel(CasterProgression.HalfRoundUp, HalfRoundUpCastingSlots);
        EnumerateSlotsPerLevel(CasterProgression.OneThird, OneThirdCastingSlots);
    }

    private static void PatchMaxSpellLevelOfSpellCastingLevel()
    {
        const BindingFlags PrivateBinding = BindingFlags.Instance | BindingFlags.NonPublic;

        var harmony = new Harmony("SolastaUnfinishedBusiness");
        var transpiler =
            new Func<IEnumerable<CodeInstruction>, IEnumerable<CodeInstruction>>(SharedSpellsTranspiler).Method;
        var methods = new[]
        {
            typeof(CharacterBuildingManager).GetMethod("ApplyFeatureCastSpell", PrivateBinding),
            typeof(GuiCharacter).GetMethod("DisplayUniqueLevelSpellSlots"),
            typeof(ItemMenuModal).GetMethod("SetupFromItem"),
            typeof(RulesetCharacter).GetMethod("EnumerateUsableSpells", PrivateBinding),
            typeof(RulesetCharacterHero).GetMethod("EnumerateUsableRitualSpells"),
            typeof(RulesetSpellRepertoire).GetMethod("HasKnowledgeOfSpell")
        };

        foreach (var method in methods)
        {
            try
            {
                harmony.Patch(method, transpiler: new HarmonyMethod(transpiler));
            }
            catch
            {
                Main.Error($"Failed to apply SharedSpellsTranspiler patch to {method.DeclaringType}.{method.Name}");
            }
        }
    }

    internal static int MaxSpellLevelOfSpellCastingLevel(RulesetSpellRepertoire rulesetSpellRepertoire)
    {
        UseMaxSpellLevelOfSpellCastingLevelDefaultBehavior = true;

        var result = rulesetSpellRepertoire.MaxSpellLevelOfSpellCastingLevel;

        UseMaxSpellLevelOfSpellCastingLevelDefaultBehavior = false;

        return result;
    }

    [NotNull]
    private static IEnumerable<CodeInstruction> SharedSpellsTranspiler(
        [NotNull] IEnumerable<CodeInstruction> instructions)
    {
        var maxSpellLevelOfSpellCastLevelMethod =
            typeof(RulesetSpellRepertoire).GetMethod("get_MaxSpellLevelOfSpellCastingLevel");
        var myMaxSpellLevelOfSpellCastLevelMethod =
            new Func<RulesetSpellRepertoire, int>(MaxSpellLevelOfSpellCastingLevel).Method;

        return instructions.ReplaceCalls(maxSpellLevelOfSpellCastLevelMethod,
            "SharedSpellsContext.SharedSpellsTranspiler",
            new CodeInstruction(OpCodes.Call, myMaxSpellLevelOfSpellCastLevelMethod));
    }

    #region Caster Level Context

    private sealed class CasterLevelContext
    {
        private readonly Dictionary<CasterProgression, int> _levels;

        internal CasterLevelContext()
        {
            _levels = new Dictionary<CasterProgression, int>
            {
                { CasterProgression.None, 0 },
                { CasterProgression.Full, 0 },
                { CasterProgression.Half, 0 },
                { CasterProgression.HalfRoundUp, 0 },
                { CasterProgression.OneThird, 0 }
            };
        }

        internal void IncrementCasterLevel(CasterProgression casterProgression, int increment)
        {
            _levels[casterProgression] += increment;
        }

        internal int GetCasterLevel()
        {
            return (int)(
                _levels[CasterProgression.Full]
                + Math.Floor(_levels[CasterProgression.Half] / 2f)
                + Math.Ceiling(_levels[CasterProgression.HalfRoundUp] / 2f)
                + Math.Floor(_levels[CasterProgression.OneThird] / 3f)
            );
        }
    }

    #endregion

    #region Slots Definitions

    internal static readonly List<SlotsByLevelDuplet> InitiateCastingSlots =
    [
        new() { Slots = [1], Level = 01 },
        new() { Slots = [1], Level = 02 },
        new() { Slots = [1], Level = 03 },
        new() { Slots = [1], Level = 04 },
        new() { Slots = [1], Level = 05 },
        new() { Slots = [1], Level = 06 },
        new() { Slots = [1], Level = 07 },
        new() { Slots = [1], Level = 08 },
        new() { Slots = [1], Level = 09 },
        new() { Slots = [1], Level = 10 },
        new() { Slots = [1], Level = 11 },
        new() { Slots = [1], Level = 12 },
        new() { Slots = [1], Level = 13 },
        new() { Slots = [1], Level = 14 },
        new() { Slots = [1], Level = 15 },
        new() { Slots = [1], Level = 16 },
        new() { Slots = [1], Level = 17 },
        new() { Slots = [1], Level = 18 },
        new() { Slots = [1], Level = 19 },
        new() { Slots = [1], Level = 20 }
    ];

    internal static readonly List<SlotsByLevelDuplet> RaceCastingSlots =
    [
        new() { Slots = [0, 0], Level = 01 },
        new() { Slots = [0, 0], Level = 02 },
        new() { Slots = [1, 0], Level = 03 },
        new() { Slots = [1, 0], Level = 04 },
        new() { Slots = [1, 1], Level = 05 },
        new() { Slots = [1, 1], Level = 06 },
        new() { Slots = [1, 1], Level = 07 },
        new() { Slots = [1, 1], Level = 08 },
        new() { Slots = [1, 1], Level = 09 },
        new() { Slots = [1, 1], Level = 10 },
        new() { Slots = [1, 1], Level = 11 },
        new() { Slots = [1, 1], Level = 12 },
        new() { Slots = [1, 1], Level = 13 },
        new() { Slots = [1, 1], Level = 14 },
        new() { Slots = [1, 1], Level = 15 },
        new() { Slots = [1, 1], Level = 16 },
        new() { Slots = [1, 1], Level = 17 },
        new() { Slots = [1, 1], Level = 18 },
        new() { Slots = [1, 1], Level = 19 },
        new() { Slots = [1, 1], Level = 20 }
    ];

    internal static readonly List<SlotsByLevelDuplet> RaceEmptyCastingSlots =
    [
        new() { Slots = [0], Level = 01 },
        new() { Slots = [0], Level = 02 },
        new() { Slots = [0], Level = 03 },
        new() { Slots = [0], Level = 04 },
        new() { Slots = [0], Level = 05 },
        new() { Slots = [0], Level = 06 },
        new() { Slots = [0], Level = 07 },
        new() { Slots = [0], Level = 08 },
        new() { Slots = [0], Level = 09 },
        new() { Slots = [0], Level = 10 },
        new() { Slots = [0], Level = 11 },
        new() { Slots = [0], Level = 12 },
        new() { Slots = [0], Level = 13 },
        new() { Slots = [0], Level = 14 },
        new() { Slots = [0], Level = 15 },
        new() { Slots = [0], Level = 16 },
        new() { Slots = [0], Level = 17 },
        new() { Slots = [0], Level = 18 },
        new() { Slots = [0], Level = 19 },
        new() { Slots = [0], Level = 20 }
    ];

    // game uses IndexOf(0) on these sub lists reason why the last 0 there
    private static readonly List<SlotsByLevelDuplet> WarlockCastingSlots =
    [
        new()
        {
            Slots =
            [
                1,
                0,
                0,
                0,
                0,
                0
            ],
            Level = 01
        },

        new()
        {
            Slots =
            [
                2,
                0,
                0,
                0,
                0,
                0
            ],
            Level = 02
        },

        new()
        {
            Slots =
            [
                2,
                2,
                0,
                0,
                0,
                0
            ],
            Level = 03
        },

        new()
        {
            Slots =
            [
                2,
                2,
                0,
                0,
                0,
                0
            ],
            Level = 04
        },

        new()
        {
            Slots =
            [
                2,
                2,
                2,
                0,
                0,
                0
            ],
            Level = 05
        },

        new()
        {
            Slots =
            [
                2,
                2,
                2,
                0,
                0,
                0
            ],
            Level = 06
        },

        new()
        {
            Slots =
            [
                2,
                2,
                2,
                2,
                0,
                0
            ],
            Level = 07
        },

        new()
        {
            Slots =
            [
                2,
                2,
                2,
                2,
                0,
                0
            ],
            Level = 08
        },

        new()
        {
            Slots =
            [
                2,
                2,
                2,
                2,
                2,
                0
            ],
            Level = 09
        },

        new()
        {
            Slots =
            [
                2,
                2,
                2,
                2,
                2,
                0
            ],
            Level = 10
        },

        new()
        {
            Slots =
            [
                3,
                3,
                3,
                3,
                3,
                0
            ],
            Level = 11
        },

        new()
        {
            Slots =
            [
                3,
                3,
                3,
                3,
                3,
                0
            ],
            Level = 12
        },

        new()
        {
            Slots =
            [
                3,
                3,
                3,
                3,
                3,
                0
            ],
            Level = 13
        },

        new()
        {
            Slots =
            [
                3,
                3,
                3,
                3,
                3,
                0
            ],
            Level = 14
        },

        new()
        {
            Slots =
            [
                3,
                3,
                3,
                3,
                3,
                0
            ],
            Level = 15
        },

        new()
        {
            Slots =
            [
                3,
                3,
                3,
                3,
                3,
                0
            ],
            Level = 16
        },

        new()
        {
            Slots =
            [
                4,
                4,
                4,
                4,
                4,
                0
            ],
            Level = 17
        },

        new()
        {
            Slots =
            [
                4,
                4,
                4,
                4,
                4,
                0
            ],
            Level = 18
        },

        new()
        {
            Slots =
            [
                4,
                4,
                4,
                4,
                4,
                0
            ],
            Level = 19
        },

        new()
        {
            Slots =
            [
                4,
                4,
                4,
                4,
                4,
                0
            ],
            Level = 20
        }
    ];

    internal static readonly List<SlotsByLevelDuplet> FullCastingSlots = [];
    internal static readonly List<SlotsByLevelDuplet> HalfCastingSlots = [];
    internal static readonly List<SlotsByLevelDuplet> HalfRoundUpCastingSlots = [];
    internal static readonly List<SlotsByLevelDuplet> OneThirdCastingSlots = [];

    // additional spells supporting collections
    internal static readonly List<int> WarlockKnownSpells =
    [
        2,
        3,
        4,
        5,
        6,
        7,
        8,
        9,
        10,
        10,
        11,
        11,
        12,
        12,
        13,
        13,
        14,
        14,
        15,
        15
    ];

    #endregion
}
