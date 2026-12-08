using TA;

namespace SolastaUnfinishedBusiness.Models;

// The preview of the fall under an air destination (issue #159). Nothing here decides or refuses anything: the
// real fall is the game's, made after the cast from the game's state at that moment.
internal static partial class AirTeleportContext
{
    /// <summary>How the previewed fall under an air cell ends.</summary>
    internal enum DropEnd
    {
        /// <summary>The creature wouldn't fall from the cell at all.</summary>
        None,

        /// <summary>The fall ends on a cell with ground.</summary>
        Ground,

        /// <summary>A cell under the creature doesn't exist: the game kills a creature that falls there.</summary>
        Bottomless,

        /// <summary>
        ///     A layer the creature can't stand in is in the way. The game then slides the creature sideways or
        ///     ejects it, depending on its last move, which a preview can't know.
        /// </summary>
        Blocked
    }

    // the walk gives up after this many layers and reports the drop as bottomless (no map is that tall)
    private const int MaxDropLayers = 200;

    /// <summary>
    ///     Whether a creature that arrives on this cell by teleport would start to fall: the rule of the game's
    ///     footing check (GameLocationCharacter.CheckCharacterFooting) for a creature that isn't being pushed.
    ///     <list type="bullet">
    ///         <item>A creature with no move modes, or an effect proxy, never falls.</item>
    ///         <item>A flier (the AboveGround motion range) stays up unless it is dead, dying or unconscious.</item>
    ///         <item>
    ///             A creature that can move on walls (the OnWalls motion range, e.g. Spider Climb) is judged with
    ///             wall support counted, so beside a climbable wall it holds on; any other walker needs ground.
    ///         </item>
    ///         <item>A levitating creature stays up.</item>
    ///     </list>
    ///     The footing check also skips the fall of a creature that can't be placed on the cell at all, but only
    ///     while it is being pushed, which a teleport's arrival isn't; that test is left out here.
    /// </summary>
    internal static bool WouldFallOnArrival(
        IGameLocationPositioningService positioningService, GameLocationCharacter character, int3 cell)
    {
        if (character?.RulesetCharacter is not { } rulesetCharacter ||
            rulesetCharacter.MoveModes.Count <= 0 ||
            character.RulesetActor is RulesetCharacterEffectProxy)
        {
            return false;
        }

        var canFly = character.CanMoveInSituation(RulesetCharacter.MotionRange.AboveGround);

        if (canFly && !character.RulesetActor.IsDeadOrDyingOrUnconscious)
        {
            return false;
        }

        var groundOnly = !canFly && !character.CanMoveInSituation(RulesetCharacter.MotionRange.OnWalls);

        if (positioningService.CanCharacterStayAtPosition(character, cell, groundOnly, false, false))
        {
            return false;
        }

        return !rulesetCharacter.HasConditionOfType(RuleDefinitions.ConditionLevitate);
    }

    /// <summary>
    ///     Walks the fall under a cell the way the game's fall action walks it (CharacterActionFreeFall), layer by
    ///     layer: it stops where the creature can stay on ground; otherwise it looks at the layer right under the
    ///     creature's footprint, for a cell that doesn't exist (the game kills the creature there) and for a layer
    ///     the creature can't stand in (the game slides or ejects it), and steps one layer down. Occupants are
    ///     ignored, as the game's fall ignores them.
    /// </summary>
    /// <param name="positioningService">The location's positioning service.</param>
    /// <param name="character">The creature that would arrive on the cell.</param>
    /// <param name="cell">The air cell.</param>
    /// <param name="lastCell">The lowest cell the straight fall reaches.</param>
    /// <param name="layers">How many layers the creature falls to reach it.</param>
    internal static DropEnd PreviewDrop(
        IGameLocationPositioningService positioningService,
        GameLocationCharacter character,
        int3 cell,
        out int3 lastCell,
        out int layers)
    {
        lastCell = cell;
        layers = 0;

        if (!WouldFallOnArrival(positioningService, character, cell))
        {
            return DropEnd.None;
        }

        var accessor = new GridAccessor(ServiceRepository.GetService<IGameLocationService>());
        var size = character.SizeParameters;

        for (var step = 0; step < MaxDropLayers; step++)
        {
            if (positioningService.CanCharacterStayAtPosition_Floor(character, lastCell, true, false, false))
            {
                return layers == 0 ? DropEnd.None : DropEnd.Ground;
            }

            var below = lastCell;

            below.y--;

            // the footprint's bottom layer, one layer down
            var footprint = new BoxInt(lastCell, size.minExtent, size.maxExtent);

            footprint.Max.y = footprint.Min.y;
            footprint.Move(new int3(0, -1, 0));

            var blocked = false;

            foreach (var position in footprint.EnumerateAllPositionsWithin())
            {
                if (accessor.GetCellId(position) == CellId.Invalid)
                {
                    return DropEnd.Bottomless;
                }

                if (!positioningService.CanPlaceStandingCharacter(
                        character, below, CellHelpers.PlacementMode.IgnoreOccupantsStatic))
                {
                    blocked = true;
                }
            }

            if (blocked)
            {
                return DropEnd.Blocked;
            }

            lastCell = below;
            layers++;
        }

        return DropEnd.Bottomless;
    }
}
