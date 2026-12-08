using System.Linq;
using SolastaUnfinishedBusiness.Api.LanguageExtensions;
using TA;
using UnityEngine;
using static ActionDefinitions;
using static CellFlags;

namespace SolastaUnfinishedBusiness.Behaviors;

internal static class MotionContext
{
    //If this is used as pull distance, it will pull not next to caster, but on top of caster
    public const int PullOntoCaster = PushSlideStepper.PullOntoCaster;

    // Works out where a push or pull takes "target" from the cell it stands on. See ComputePushDestinationFrom.
    public static bool ComputePushDestination(
        Vector3 sourceCenter,
        GameLocationCharacter target,
        int distance,
        bool reverse,
        IGameLocationPositioningService positioningService,
        ref int3 destination,
        ref Vector3 direction,
        PushTrace trace = null)
    {
        return ComputePushDestinationFrom(
            sourceCenter, target, target.LocationPosition, distance, reverse, positioningService,
            ref destination, ref direction, trace);
    }

    // The mod's push and pull solver, used when pushes and pulls also work up and down (PushSolver.UseModSolver):
    // where does a push (or, with "reverse", a pull) of "distance" cells by something at "sourceCenter" take
    // "target", if it stood on "start"? Returns true when it moves at least one cell.
    //
    // "start" is normally the creature's own cell. The aiming preview also asks from cells the creature would be on
    // after an earlier move of the same cast (the next beam of Eldritch Blast, the pull after a push). The creature's
    // centre is then moved along with the cell: its offset from the cell is half the creature's size
    // (GameLocationPositioningManager.ComputeGravityCenterPosition) and doesn't depend on where it stands.
    //
    // The walk itself is PushSlideStepper's. Whether an upward push carries on level under a ceiling is the setting
    // PushSlidesAlongCeiling, read here for every solve, so a change applies from the next push on. In multiplayer
    // clients run with the host's settings; a push worked out while a change is still on its way to a client can end
    // on different cells there.
    //
    // "trace", when given, receives the cells in order (the last being the destination) and what happened at a
    // ceiling. Reporting only: the result is the same with or without it.
    public static bool ComputePushDestinationFrom(
        Vector3 sourceCenter,
        GameLocationCharacter target,
        int3 start,
        int distance,
        bool reverse,
        IGameLocationPositioningService positioningService,
        ref int3 destination,
        ref Vector3 direction,
        PushTrace trace = null)
    {
        var targetCenter = new Vector3();
        positioningService.ComputeGravityCenterPosition(target, ref targetCenter);

        if (start != target.LocationPosition)
        {
            targetCenter += (start - target.LocationPosition).ToVector3();
        }

        var result = PushSlideStepper.Solve(
            new PushVec(sourceCenter.x, sourceCenter.y, sourceCenter.z),
            new PushVec(targetCenter.x, targetCenter.y, targetCenter.z),
            start.ToPushCell(),
            distance,
            reverse,
            Main.Settings.PushSlidesAlongCeiling,
            new Grid(target, positioningService),
            out var end,
            out var pushDirection,
            trace);

        destination = end.ToInt3();
        direction = new Vector3(pushDirection.X, pushDirection.Y, pushDirection.Z);

        return result;
    }

    internal static PushCell ToPushCell(this int3 cell)
    {
        return new PushCell(cell.x, cell.y, cell.z);
    }

    internal static int3 ToInt3(this PushCell cell)
    {
        return new int3(cell.X, cell.Y, cell.Z);
    }

    public static void ProneTarget(GameLocationCharacter target)
    {
        var actionService = ServiceRepository.GetService<IGameLocationActionService>();
        actionService.StopCharacterActions(target, CharacterAction.InterruptionType.ForcedMovement);
        actionService.ExecuteAction(new CharacterActionParams(target, Id.DropProne)
        {
            CanBeCancelled = false,
            Positions = { target.LocationPosition }
        }, null, true);
    }

    // Why the game won't leave "target" standing on "position": its placement checks
    // (GameLocationPositioningManager.CanPlaceSmallCharacterImpl and CanPlaceCharacterImpl, mode Station) replayed
    // read-only, cell by cell over the creature's footprint and check by check in the game's order, returning the
    // first one that fails. A one-cell creature is a footprint of one cell, for which both of the game's methods
    // make the same checks. Unknown when nothing fails here although the game refused the cell.
    private static PushRefusal RefusalOf(GameLocationCharacter target, int3 position, out int flightCap)
    {
        flightCap = 0;

        var locationService = ServiceRepository.GetService<IGameLocationService>();

        if (locationService == null)
        {
            return PushRefusal.Unknown;
        }

        var size = target.SizeParameters;
        var footprint = new BoxInt(position + size.minExtent, position + size.maxExtent);
        var accessor = new GridAccessor(locationService);

        // The game checks the flying height limit only for creatures that can fly (Station leaves a creature
        // standing, a "static" placement mode, which is the other condition).
        var canFly = target.CanMoveInSituation(RulesetCharacter.MotionRange.AboveGround);

        foreach (var cell in footprint.EnumerateAllPositionsWithin())
        {
            var id = accessor.GetCellId(cell);

            if (id.rawId < 0 || id == CellId.Invalid)
            {
                return OutsideKind(footprint, locationService);
            }

            var flags = accessor.GameplayFlagsUnsafe(id);

            if ((flags & Gameplay.AllCanMoveThrough) == Gameplay.None)
            {
                return PushRefusal.NoMoveFlag;
            }

            if ((flags & Gameplay.CrawlMove) != Gameplay.None)
            {
                return PushRefusal.Crawl;
            }

            // always for the cell the creature is anchored on, whichever cell of the footprint is being looked at
            if (canFly)
            {
                var flight = FlightRefusal(position, out flightCap);

                if (flight != PushRefusal.None)
                {
                    return flight;
                }
            }

            // a wall inside the footprint: a blocked side that faces another cell of the footprint
            if ((accessor.SurfaceFlagsUnsafe(id) & Surface.MovementBlocker) != Surface.None)
            {
                var sides = accessor.SideFlagsUnsafe(id);

                if ((cell.x < footprint.Max.x && (sides & Side.East) != Side.None) ||
                    (cell.x > footprint.Min.x && (sides & Side.West) != Side.None) ||
                    (cell.y < footprint.Max.y && (sides & Side.Top) != Side.None) ||
                    (cell.y > footprint.Min.y && (sides & Side.Bottom) != Side.None) ||
                    (cell.z < footprint.Max.z && (sides & Side.North) != Side.None) ||
                    (cell.z > footprint.Min.z && (sides & Side.South) != Side.None))
                {
                    return PushRefusal.InnerSide;
                }
            }

            accessor.Occupants_TryGetUnsafe(id, out var occupants);

            if (!CellHelpers.CanPlaceCharacterRegardingOccupants(
                    target, CellHelpers.PlacementMode.Station, null, occupants, flags))
            {
                return PushRefusal.Occupied;
            }
        }

        return PushRefusal.Unknown;
    }

    // GameLocationPositioningManager.IsValidFlyAltitude for the anchor cell, telling its refusals apart: a column
    // with no flying range at all (the game refuses before it compares any height), and a height above the column's
    // limit, which is the higher of its lowest walkable height plus the allowed flying offset and its highest
    // walkable height. Only the second is a ceiling.
    private static PushRefusal FlightRefusal(int3 position, out int flightCap)
    {
        flightCap = 0;

        var sector = new GridAccessor(position).sector;

        if (sector == null)
        {
            return PushRefusal.NoFlightRange;
        }

        sector.GetValidAltitudeRangeAtPosition(position, out var min, out var max);
        sector.GetAllowedFlyingElevationOffsetAtPosition(position, out var offset);

        if (min == short.MinValue && max == short.MaxValue)
        {
            return PushRefusal.NoFlightRange;
        }

        var cap = Mathf.Max(min + offset, max);

        if (position.y <= cap)
        {
            return PushRefusal.None;
        }

        flightCap = cap;

        return PushRefusal.FlightCap;
    }

    // Whether a footprint with a cell outside the map is above the top of the map (GridTop) or outside it in
    // another way (OutsideGrid). The map's extent is the location's sector boxes, the same boxes
    // GridAccessor.GetCellId tests a cell against, so each column is judged over its whole height
    // (PushMapBounds.OutsideKind). With no location loaded there is no map to be above.
    private static PushRefusal OutsideKind(BoxInt footprint, IGameLocationService locationService)
    {
        var bounds = locationService.GameLocation?.SectorBounds;

        if (bounds == null)
        {
            return PushRefusal.OutsideGrid;
        }

        var sectors = new PushBox[bounds.Length];

        for (var index = 0; index < bounds.Length; index++)
        {
            sectors[index] = new PushBox(bounds[index].Min.ToPushCell(), bounds[index].Max.ToPushCell());
        }

        return PushMapBounds.OutsideKind(footprint.Min.ToPushCell(), footprint.Max.ToPushCell(), sectors);
    }

    // The map for one solve, as the game's positioning service answers for this creature.
    private sealed class Grid(GameLocationCharacter target, IGameLocationPositioningService positioningService)
        : IPushGrid
    {
        private readonly bool _canMoveThroughWalls =
            target.CanMoveInSituation(RulesetCharacter.MotionRange.ThroughWalls);

        private readonly RulesetActor.SizeParameters _size = target.SizeParameters;

        public bool FacesPass(PushCell step, PushCell position)
        {
            var surfaceSides = DirectionToAllSurfaceSides(step.ToInt3());
            var cell = position.ToInt3();

            return AllSides
                .Where(side => (side & surfaceSides) != Side.None)
                .All(side => positioningService.CanCharacterMoveThroughSide(_size, cell, side, _canMoveThroughWalls));
        }

        public bool TopPasses(PushCell position)
        {
            return positioningService.CanCharacterMoveThroughSide(
                _size, position.ToInt3(), Side.Top, _canMoveThroughWalls);
        }

        public bool CanPlace(PushCell position)
        {
            return positioningService.CanPlaceCharacter(target, position.ToInt3(), CellHelpers.PlacementMode.Station);
        }

        public PushRefusal RefusalOf(PushCell position, out int flightCap)
        {
            return MotionContext.RefusalOf(target, position.ToInt3(), out flightCap);
        }
    }
}
