using System.Collections.Generic;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Interfaces;
using SolastaUnfinishedBusiness.Patches;
using TA;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     Decides which lasting areas the hover panels (CustomUI/LastingAreaStack) list, for display only: nothing here
///     changes rules or what other players see.
///     <list type="bullet">
///         <item>
///             Over a creature, an area can be limited to the ones that can affect that creature
///             (<see cref="CanAffect" />): one choice for enemies and neutral creatures, one for allies.
///         </item>
///         <item>
///             While a move or teleport destination is being chosen, the areas on the hovered cell can be limited to
///             the ones that would affect the creature being moved (<see cref="FindMover" />), whatever stands there.
///         </item>
///     </list>
///     The choices are this computer's own (MultiplayerSessionContext.SettingsToSave): in a multiplayer room
///     Main.Settings is the host's copy, and these only change what this player's panels show.
/// </summary>
internal static class LastingAreaFilter
{
    // one creature and an output list for the game's side test
    private static readonly List<GameLocationCharacter> Probe = [];
    private static readonly List<GameLocationCharacter> ProbeResult = [];

    // the forms and filters of the effect being judged, refilled for every call
    private static readonly List<LastingAreaFilterRules.FormInfo> Forms = [];
    private static readonly List<LastingAreaFilterRules.FilterInfo> Filters = [];

    /// <summary>This computer's choices; all off while the Smart parent is off (the rules check it).</summary>
    internal static LastingAreaFilterRules.Choices Choices
    {
        get
        {
            var settings = MultiplayerSessionContext.SettingsToSave;

            return new LastingAreaFilterRules.Choices(
                settings.SmartLastingAreaContext,
                settings.SmartLastingAreasOnEnemies,
                settings.SmartLastingAreasOnAllies,
                settings.SmartLastingAreasOnMover);
        }
    }

    /// <summary>
    ///     This player's display mode from the on-screen toggle or its hotkey (this computer's settings): the outlines
    ///     and panels, the outlines only, or nothing.
    /// </summary>
    internal static LastingAreaLayoutRules.DisplayMode Mode
    {
        get
        {
            var settings = MultiplayerSessionContext.SettingsToSave;

            return LastingAreaLayoutRules.ModeOf(settings.HideLastingAreaPanels, settings.ShowLastingAreaOutlinesOnly);
        }
    }

    /// <summary>This player's placement choice for the column (this computer's setting, LastingAreaLayoutRules.Placement).</summary>
    internal static int Placement => MultiplayerSessionContext.SettingsToSave.LastingAreaPlacement;

    /// <summary>
    ///     Moves this player's display mode one step along the toggle's cycle and writes this computer's settings file.
    ///     Only the local file is written: the settings saved through the mod menu are also published to an online
    ///     room by its host, and this choice is not a room setting.
    /// </summary>
    internal static void CycleMode()
    {
        var settings = MultiplayerSessionContext.SettingsToSave;
        var (hidden, outlinesOnly) = LastingAreaLayoutRules.Next(Mode);

        settings.HideLastingAreaPanels = hidden;
        settings.ShowLastingAreaOutlinesOnly = outlinesOnly;
        Main.SaveLocalSettingsNow();
    }

    /// <summary>
    ///     Whether the area's effect can act on the creature, judged the way the game picks the targets of an area
    ///     (GameLocationTargetingManager.ComputeTargetsInBox) and then the forms it applies to each
    ///     (RulesetImplementationManager.ApplyEffectForms), without calling either:
    ///     <list type="number">
    ///         <item>an area with a terrain form changes the ground for everyone, so it counts at once;</item>
    ///         <item>the caster is left out when the effect excludes its caster (IL_035f-0384);</item>
    ///         <item>
    ///             the side test CellHelpers.FindOccupantsMatchingSide with the effect's restricted and immune creature
    ///             families and restricted sizes (IL_0179-019a), observed from the caster's side for spells and powers,
    ///             Neutral for trap and gadget effects, All when the caster no longer exists (as ReachesParty);
    ///         </item>
    ///         <item>the effect's target filtering tag, for a creature that has a RulesetCharacter (IL_01a1-0204);</item>
    ///         <item>at least one form that would land on the creature (LastingAreaFilterRules.FormsCanReach).</item>
    ///     </list>
    ///     The side test runs on lists of this class's own; the game's working lists are not touched, and nothing
    ///     random is rolled. When something can't be read, the area counts (it stays listed).
    /// </summary>
    internal static bool CanAffect(LastingAreaContext.Entry entry, GameLocationCharacter character, int3 position)
    {
        var effect = entry?.Effect;
        var description = effect?.EffectDescription;

        if (description == null || character?.RulesetActor == null || entry.TopologyOnly)
        {
            return true;
        }

        var effectForms = description.EffectForms;

        if (effectForms != null)
        {
            foreach (var form in effectForms)
            {
                if (form is { FormType: EffectForm.EffectFormType.Topology })
                {
                    return true;
                }
            }
        }

        var isEnvironment = effect is RulesetEffectEnvironment;
        RulesetActor casterActor = null;
        GameLocationCharacter caster = null;
        var casterFound = !isEnvironment && LastingAreaContext.TryGetCaster(effect, out casterActor, out caster);
        var observingSide = LastingAreaFilterRules.ObservingSideOf(isEnvironment, casterFound) switch
        {
            LastingAreaFilterRules.ObservingSide.Neutral => Side.Neutral,
            LastingAreaFilterRules.ObservingSide.Caster => casterActor!.Side,
            _ => Side.All
        };

        var isCaster = caster != null && caster == character;

        if (isCaster && description.TargetExcludeCaster)
        {
            return false;
        }

        Probe.Clear();
        Probe.Add(character);
        ProbeResult.Clear();

        try
        {
            CellHelpers.FindOccupantsMatchingSide(
                observingSide, description.TargetSide, Probe, ProbeResult,
                description.RestrictedCreatureFamilies, description.ImmuneCreatureFamilies,
                description.RestrictedCharacterSizes);

            if (!ProbeResult.Contains(character))
            {
                return false;
            }
        }
        finally
        {
            // both lists can hold the creature even if the game's side test throws
            Probe.Clear();
            ProbeResult.Clear();
        }

        // a spell's effect stops before any form for a creature immune to that spell
        // (RulesetEffectSpell.ApplyEffectOnCharacter IL_0000-0025); terrain was counted above
        if (effect is RulesetEffectSpell spell &&
            spell.SpellDefinition != null &&
            character.RulesetActor.IsImmuneToSpell(spell.SpellDefinition))
        {
            return false;
        }

        if (effect is RulesetEffectSpell levelledSpell && levelledSpell.SpellDefinition != null &&
            !PassesSpellLevelImmunity(levelledSpell, character, position))
        {
            return false;
        }

        var rulesetCharacter = character.RulesetCharacter;

        if (description.TargetFilteringTag != TargetFilteringTag.No &&
            rulesetCharacter != null &&
            !rulesetCharacter.IsMatchingFilteringTags(description.TargetFilteringTag))
        {
            return false;
        }

        Forms.Clear();
        Filters.Clear();

        if (effectForms != null)
        {
            foreach (var form in effectForms)
            {
                if (form == null)
                {
                    continue;
                }

                // the forms the game gives the effect's source instead of the creature in the area: a condition
                // (ApplyConditionForm IL_0141-0157), temporary hit points (ApplyTemporaryHitPointsForm
                // IL_0191-01ab) and a light (ApplyLightSourceForm IL_002c-0047), each with ApplyToSelf
                var selfOnly = form.FormType switch
                {
                    EffectForm.EffectFormType.Condition => form.ConditionForm is { ApplyToSelf: true },
                    EffectForm.EffectFormType.TemporaryHitPoints => form.TemporaryHitPointsForm is
                    {
                        ApplyToSelf: true
                    },
                    EffectForm.EffectFormType.LightSource => form.LightSourceForm is { ApplyToSelf: true },
                    _ => false
                };

                Forms.Add(new LastingAreaFilterRules.FormInfo(false, selfOnly, form.FilterId));
            }
        }

        var filtered = description.EffectApplication == EffectApplication.Filtered;

        if (filtered && description.EffectFormFilters != null && rulesetCharacter != null)
        {
            // the game's own values for the filter (ApplyEffectForms IL_01f0-022c)
            var hitPoints = rulesetCharacter.CurrentHitPoints;
            var family = rulesetCharacter.CharacterFamily;

            foreach (var filter in description.EffectFormFilters)
            {
                if (filter != null)
                {
                    Filters.Add(new LastingAreaFilterRules.FilterInfo(
                        filter.EffectFormId, filter.IsFilterValid(hitPoints, family)));
                }
            }
        }
        else if (filtered && description.EffectFormFilters is { Count: > 0 })
        {
            // no RulesetCharacter: the rules answer "no form lands" from targetIsCharacter, whatever the filters say
            foreach (var filter in description.EffectFormFilters)
            {
                if (filter != null)
                {
                    Filters.Add(new LastingAreaFilterRules.FilterInfo(filter.EffectFormId, false));
                }
            }
        }

        try
        {
            return LastingAreaFilterRules.FormsCanReach(Forms, filtered, Filters, rulesetCharacter != null, isCaster);
        }
        finally
        {
            Forms.Clear();
            Filters.Clear();
        }
    }

    /// <summary>
    ///     Spell-level immunity at the cell the creature is judged on, as the game asks it before a recurring spell's
    ///     forms (RulesetActor.IsImmuneToSpellLevel from the spell's caster's cell, ApplyEffectOnCharacter
    ///     IL_004e-0069), without the notification that follows (IL_006b-0084). That call fills
    ///     RuleDefinitions.IsPositionImmuneToSpell's two static lists, which it empties before each use; it is skipped
    ///     while one of the game's own targeting calls is running (GameTargetingDepth), and the spell then counts.
    ///     <para>
    ///         The caster's target filters (IFilterRulesetEffectTargets, such as Sculpt Spells) are not asked: their
    ///         answer can depend on a perception check that rolls and is remembered (PerceptionContext), and on where
    ///         the creature stands now rather than at a previewed destination. Such an area stays listed; it may show
    ///         for a creature the filter would spare, never hide one it would hit.
    ///     </para>
    /// </summary>
    private static bool PassesSpellLevelImmunity(RulesetEffectSpell spell, GameLocationCharacter character, int3 position)
    {
        var caster = spell.Caster != null ? GameLocationCharacter.GetFromActor(spell.Caster) : null;

        if (caster == null || LastingAreaContext.GameTargetingDepth > 0)
        {
            return true;
        }

        // a caster judged at a previewed destination is the source there too: a globe around that cell then holds
        // both, and its immunity to spells from outside doesn't apply (IsPositionImmuneToSpell)
        var sourceCell = caster == character ? position : caster.LocationPosition;

        return !character.RulesetActor.IsImmuneToSpellLevel(
            position, sourceCell, spell.SpellDefinition.SpellLevel, out _);
    }

    /// <summary>
    ///     The creature whose destination the active cursor is choosing on the hovered cell, and the cell to look up
    ///     areas on; null when no move or teleport destination is being chosen there, or the creature isn't known.
    ///     Read after the cursor's own hover update of this frame (the hover panels' postfix runs after
    ///     CursorLocation.DisplayTooltip, which follows RefreshHover and PostRefreshHover):
    ///     <list type="bullet">
    ///         <item>
    ///             the battle cursor of a hero's turn showing a move destination (CursorType.Destination, Dash cells
    ///             included): its acting character, unless that is a controlled effect proxy such as a spectral
    ///             weapon;
    ///         </item>
    ///         <item>
    ///             the exploration cursor showing a destination: the hero the formation places on the hovered cell
    ///             (LastingAreaFilterRules.FormationIndexAt);
    ///         </item>
    ///         <item>
    ///             the position cursor of a teleport, of a power that picks a creature and then where it goes, or of a
    ///             move of the acting character (CampaignsContext.SelectPosition, MapPositionContext), on a cell a
    ///             click would take
    ///             (OnClickMainPointer_Patch.AcceptsHoveredCell): the creature moved
    ///             (LastingAreaFilterRules.MoverOfPosition); summon placement is not a move;
    ///         </item>
    ///         <item>the Levitate cursor on a valid height: its target, at the chosen height.</item>
    ///     </list>
    /// </summary>
    internal static GameLocationCharacter FindMover(CursorLocation cursor, out int3 cell, out bool anyHeight)
    {
        // The mover would stand on exactly this cell, so the areas are looked up among all the cells of each shape,
        // as for a creature standing there (LastingAreaContext.CollectForCreature): a destination that isn't a
        // floor cell (a climbable wall, a cell in the air) is found too.
        cell = cursor.HoveredLocation;
        anyHeight = true;

        switch (cursor)
        {
            case CursorLocationBattleFriendlyTurn battle:
                return cursor.newCursorType == CursorDefinitions.CursorType.Destination &&
                       battle.actingCharacter is { RulesetCharacter: not null and not RulesetCharacterEffectProxy }
                    ? battle.actingCharacter
                    : null;

            case CursorLocationExplorationCharacter exploration:
            {
                if (cursor.newCursorType != CursorDefinitions.CursorType.Destination ||
                    exploration.filteredCharacters == null)
                {
                    return null;
                }

                var index = LastingAreaFilterRules.FormationIndexAt(
                    exploration.movePositions, cell, exploration.filteredCharacters.Count);

                return index >= 0 ? exploration.filteredCharacters[index] : null;
            }

            case CursorLocationSelectPosition position:
                return PositionMover(position);

            case CursorLocationLevitate levitate:
                if (!levitate.validDestination || levitate.targetCharacter == null)
                {
                    return null;
                }

                cell = levitate.levitateHoveredPosition;
                anyHeight = true;

                return levitate.targetCharacter;

            default:
                return null;
        }
    }

    private static GameLocationCharacter PositionMover(CursorLocationSelectPosition cursor)
    {
        var actionParams = cursor.ActionParams;

        if (actionParams?.ActingCharacter == null ||
            cursor.summonedMonster != null ||
            cursor.summonedProxy != null)
        {
            return null;
        }

        // the click rule is asked only once the action is known to move a creature: it can run the mod's position
        // filters and visibility queries, which a position cursor that moves nobody (a summon or an area placed on
        // the ground) has no reason to run on every hover
        var mover = PositionMoverOf(cursor, actionParams);

        return mover != null && CursorLocationSelectPositionPatcher.OnClickMainPointer_Patch.AcceptsHoveredCell(cursor)
            ? mover
            : null;
    }

    /// <summary>
    ///     The creature the position cursor's action would move to the chosen cell, from the action alone (not the
    ///     hovered cell): the acting character for a move chosen through the position cursor or a self teleport, the
    ///     single target for a teleport of others, otherwise none.
    /// </summary>
    private static GameLocationCharacter PositionMoverOf(
        CursorLocationSelectPosition cursor,
        CharacterActionParams actionParams)
    {
        // a move of the acting character chosen through the position cursor (CampaignsContext.SelectPosition,
        // MapPositionContext)
        if (CampaignsContext.IsActorMoveSelection(actionParams))
        {
            return actionParams.ActingCharacter;
        }

        var definition = actionParams.activeEffect switch
        {
            RulesetEffectPower power => (BaseDefinition)power.PowerDefinition,
            RulesetEffectSpell spell => spell.SpellDefinition,
            _ => null
        };

        var picksCharacterFirst = definition != null &&
                                  definition.GetFirstSubFeatureOfType<ISelectPositionAfterCharacter>() != null;

        if (!cursor.isTeleportingSpell && !picksCharacterFirst)
        {
            return null;
        }

        var teleportsOthers = definition != null &&
                              definition.GetFirstSubFeatureOfType<IModifyTeleportEffectBehavior>() is
                                  { TeleportSelf: false };
        var targets = actionParams.TargetCharacters;

        return LastingAreaFilterRules.MoverOfPosition(picksCharacterFirst, teleportsOthers, targets?.Count ?? 0) switch
        {
            LastingAreaFilterRules.PositionMover.Caster => actionParams.ActingCharacter,
            LastingAreaFilterRules.PositionMover.Target => targets![0],
            _ => null
        };
    }
}
