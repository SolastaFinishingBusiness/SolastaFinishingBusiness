using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Models;
using TA;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Behaviors;

// Which solver works out pushes and pulls, decided in one place for the real moves (the patch on
// GameLocationEnvironmentManager.ComputePushDestination) and for the aiming preview, so that both always ask the
// same one.
internal static class PushSolver
{
    // The mod's solver (MotionContext) when pushes and pulls also work up and down; otherwise the game's, which
    // flattens every push and so never meets a ceiling.
    internal static bool UseModSolver()
    {
        return Main.Settings.EnablePullPushOnVerticalDirection;
    }

    // For the aiming preview: a push or pull of "distance" cells for "target" as if it stood on "from". Adds the
    // cells it would go through to "cells" and returns true when it moves, with "destination" its last cell.
    //
    // The mod's solver is asked directly and can start from any cell, which is what lets the preview follow one
    // beam's move with the next. The game's solver only answers for the cell the creature really stands on, through
    // its normal entry point (the patch lets the game's method run, and the forced-movement recorder ignores solves
    // made outside a real push); it reports no cells in between, so its move is given as one cell, the destination.
    internal static bool Preview(
        Vector3 sourceCenter,
        GameLocationCharacter target,
        int3 from,
        int distance,
        bool reverse,
        IGameLocationPositioningService positioningService,
        IGameLocationEnvironmentService environmentService,
        List<int3> cells,
        out int3 destination)
    {
        destination = from;

        if (UseModSolver())
        {
            var trace = new PushTrace();
            var direction = Vector3.zero;
            bool moved;

            // A spectral weapon's push is solved under its push rule, as the patch on the game's entry point does
            // for real pushes (GameLocationEnvironmentManagerPatcher.ComputePushDestination_Patch), which this direct
            // call doesn't pass through: the rule decides which solid cells the weapon may cross, and in Exit mode a
            // push that would leave it inside solid is refused. The rule starts from "from", and the refusal comes
            // before the route's cells are taken.
            var previous = SpectralWeaponContext.EnterPushScope(target, from, out var entered);

            try
            {
                moved = MotionContext.ComputePushDestinationFrom(
                    sourceCenter, target, from, distance, reverse, positioningService, ref destination,
                    ref direction, trace);

                SpectralWeaponContext.RejectExitPush(target, ref moved, ref destination);
            }
            finally
            {
                if (entered)
                {
                    SpectralWeaponContext.Leave(previous);
                }
            }

            // what the preview was told, for comparison with the real move's log lines (logging only)
            ForcedMovementContext.LogPreviewSolve(
                target, sourceCenter, from, distance, reverse, moved, destination, trace);

            if (!moved)
            {
                destination = from;

                return false;
            }

            cells.AddRange(trace.Cells.Select(cell => cell.ToInt3()));

            return true;
        }

        if (from != target.LocationPosition ||
            !environmentService.ComputePushDestination(
                sourceCenter, target, distance, reverse, positioningService, out var end, out _) ||
            end == from)
        {
            return false;
        }

        destination = end;
        cells.Add(end);

        return true;
    }
}
