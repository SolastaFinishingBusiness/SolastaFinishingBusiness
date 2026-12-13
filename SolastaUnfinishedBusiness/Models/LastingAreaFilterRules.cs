using System;
using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     The decisions of the lasting area panels' filters (<see cref="LastingAreaFilter" />) that need no game object:
///     which filter applies to a hovered creature, whether an area's effect forms can reach a creature, and which
///     creature a move or teleport cursor places on the hovered cell. Kept apart so the headless checks
///     (Tests/LastingAreaFilterChecks) can run them without the game.
/// </summary>
internal static class LastingAreaFilterRules
{
    /// <summary>Whether the areas listed for a hovered creature are limited to the ones that can affect it.</summary>
    /// <param name="choices">this computer's display choices</param>
    /// <param name="isAlly">the creature is on the player's side (Side.Ally); enemies and neutral creatures are not</param>
    internal static bool FiltersCreature(Choices choices, bool isAlly)
    {
        return choices.Smart && (isAlly ? choices.OnAllies : choices.OnEnemies);
    }

    /// <summary>
    ///     Whether the panels list only the areas that would affect the creature being moved or teleported. Needs a
    ///     known mover; without one the creature rules apply.
    /// </summary>
    internal static bool UsesMover(Choices choices, bool moverKnown)
    {
        return choices.Smart && choices.OnMover && moverKnown;
    }

    /// <summary>
    ///     A read-only mirror of how RulesetImplementationManager.ApplyEffectForms picks the forms it applies to one
    ///     target, reduced to the question "does any form reach this creature":
    ///     <list type="bullet">
    ///         <item>a terrain (Topology) form changes the ground for everyone, so it always counts;</item>
    ///         <item>
    ///             in Filtered mode (EffectApplication 2) the game applies nothing to a target that isn't a
    ///             RulesetCharacter (IL_01e0-01eb), and otherwise only the forms whose FilterId equals the
    ///             EffectFormId of a filter valid for the target (IL_0226-0254);
    ///         </item>
    ///         <item>
    ///             a form marked self-only (a condition, temporary hit points or a light with ApplyToSelf) lands on
    ///             the caster, not on the creature in the area, so it counts only when the creature is the caster.
    ///         </item>
    ///     </list>
    ///     An effect with no forms, or Filtered with no filters, can't be judged this way and counts (the area stays
    ///     listed), as the panels listed every area before the filter existed.
    /// </summary>
    internal static bool FormsCanReach(
        IReadOnlyList<FormInfo> forms,
        bool filtered,
        IReadOnlyList<FilterInfo> filters,
        bool targetIsCharacter,
        bool targetIsCaster)
    {
        if (forms == null || forms.Count == 0)
        {
            return true;
        }

        // indexed loops: the lists come in as interfaces, whose foreach would box their enumerators every call
        for (var i = 0; i < forms.Count; i++)
        {
            if (forms[i].Terrain)
            {
                return true;
            }
        }

        if (filtered && filters is { Count: > 0 })
        {
            if (!targetIsCharacter)
            {
                return false;
            }

            for (var f = 0; f < filters.Count; f++)
            {
                var filter = filters[f];

                if (!filter.Valid)
                {
                    continue;
                }

                for (var i = 0; i < forms.Count; i++)
                {
                    if (forms[i].FilterId == filter.EffectFormId && Reaches(forms[i], targetIsCaster))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        for (var i = 0; i < forms.Count; i++)
        {
            if (Reaches(forms[i], targetIsCaster))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Reaches(FormInfo form, bool targetIsCaster)
    {
        return !form.SelfOnly || targetIsCaster;
    }

    /// <summary>
    ///     The creature an exploration move places on the hovered cell. The game's formation fills
    ///     CursorLocationExplorationCharacter.movePositions with one cell per character of filteredCharacters, in the
    ///     same order (ComputeFormationPlacementPositions); so the index of the hovered cell in the positions is the
    ///     index of its character. -1 when no position or more than one is that cell, or the lists don't line up.
    /// </summary>
    internal static int FormationIndexAt<T>(IReadOnlyList<T> positions, T hovered, int characterCount)
    {
        if (positions == null || positions.Count != characterCount)
        {
            return -1;
        }

        var comparer = EqualityComparer<T>.Default;
        var found = -1;

        for (var i = 0; i < positions.Count; i++)
        {
            if (!comparer.Equals(positions[i], hovered))
            {
                continue;
            }

            if (found >= 0)
            {
                return -1;
            }

            found = i;
        }

        return found;
    }

    /// <summary>
    ///     Who a position cursor's destination is for: a power that picks a creature and then where it goes
    ///     (ISelectPositionAfterCharacter) and a teleport of others (IModifyTeleportEffectBehavior with TeleportSelf
    ///     false) move their target, known only when there is exactly one; any other teleport moves the caster.
    /// </summary>
    internal static PositionMover MoverOfPosition(bool picksCharacterFirst, bool teleportsOthers, int targetCount)
    {
        if (!picksCharacterFirst && !teleportsOthers)
        {
            return PositionMover.Caster;
        }

        return targetCount == 1 ? PositionMover.Target : PositionMover.Unknown;
    }

    /// <summary>
    ///     The side the game observes an area's targets from (the first argument of CellHelpers.FindOccupantsMatchingSide):
    ///     Neutral for trap and gadget effects, the caster's side for spells and powers, All when the caster no
    ///     longer exists.
    /// </summary>
    internal static ObservingSide ObservingSideOf(bool isEnvironmentEffect, bool casterFound)
    {
        if (isEnvironmentEffect)
        {
            return ObservingSide.Neutral;
        }

        return casterFound ? ObservingSide.Caster : ObservingSide.All;
    }

    /// <summary>
    ///     Whether an area found on a hovered creature's cells stays listed: always when no filter applies to that
    ///     creature, otherwise only when it can affect it. The column lists every area kept for any hovered
    ///     creature, so on a square shared by an ally and an enemy an area kept for either one is listed.
    /// </summary>
    internal static bool KeepsForCreature(bool filtered, bool canAffect)
    {
        return !filtered || canAffect;
    }

    /// <summary>
    ///     Adds one hovered creature's (or the mover's) areas to the column: with a filter for that creature, the areas
    ///     that can't affect it are first taken out of <paramref name="found" />; then each remaining area not yet
    ///     in the column is appended, and an area already there is combined with the new one by
    ///     <paramref name="merge" /> (listed first, found second), which keeps what either says (its damaging side, the
    ///     cell its outline is drawn at). Called once per creature, so the column ends as the union of what each
    ///     creature kept.
    /// </summary>
    internal static void MergeKept<T>(
        List<T> column,
        List<T> found,
        bool filtered,
        Func<T, bool> canAffect,
        Func<T, T, bool> sameArea,
        Func<T, T, T> merge)
    {
        if (filtered)
        {
            for (var i = found.Count - 1; i >= 0; i--)
            {
                if (!KeepsForCreature(true, canAffect(found[i])))
                {
                    found.RemoveAt(i);
                }
            }
        }

        foreach (var area in found)
        {
            var index = 0;

            while (index < column.Count && !sameArea(column[index], area))
            {
                index++;
            }

            if (index == column.Count)
            {
                column.Add(area);
            }
            else
            {
                column[index] = merge(column[index], area);
            }
        }
    }

    internal enum ObservingSide
    {
        Caster,
        Neutral,
        All
    }

    internal enum PositionMover
    {
        Caster,
        Target,
        Unknown
    }

    /// <summary>The four display choices of this computer (Settings: SmartLastingArea*).</summary>
    internal readonly struct Choices(bool smart, bool onEnemies, bool onAllies, bool onMover)
    {
        internal readonly bool Smart = smart;
        internal readonly bool OnEnemies = onEnemies;
        internal readonly bool OnAllies = onAllies;
        internal readonly bool OnMover = onMover;
    }

    /// <summary>What the form test needs of one effect form.</summary>
    internal readonly struct FormInfo(bool terrain, bool selfOnly, int filterId)
    {
        internal readonly bool Terrain = terrain;
        internal readonly bool SelfOnly = selfOnly;
        internal readonly int FilterId = filterId;
    }

    /// <summary>One effect form filter: the forms it selects, and whether it holds for the creature.</summary>
    internal readonly struct FilterInfo(int effectFormId, bool valid)
    {
        internal readonly int EffectFormId = effectFormId;
        internal readonly bool Valid = valid;
    }
}
