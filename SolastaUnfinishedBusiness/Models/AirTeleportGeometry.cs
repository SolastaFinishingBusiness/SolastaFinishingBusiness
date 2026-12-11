using System;
using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     The grid arithmetic of teleports into the air (<c>AirTeleportContext</c>): the order in which the cells around a
///     destination are tried for a second creature, whether two creatures' size boxes overlap, and the order of
///     the tests made before two creatures left on one cell are parted. Plain values only and no game types, so
///     the headless checks in Tests/AirTeleportChecks compile this file on its own.
///     <para>
///         The order matters for multiplayer: every computer walks the same candidates in the same order and takes
///         the first that passes, so all of them pick the same cell.
///     </para>
/// </summary>
internal static class AirTeleportGeometry
{
    /// <summary>The farthest ring searched around a destination, in cells.</summary>
    internal const int MaxRing = 5;

    /// <summary>
    ///     The cells at Chebyshev distance <paramref name="radius" /> around a cell, as offsets (x, y up, z), in the
    ///     order they are tried:
    ///     <list type="bullet">
    ///         <item>by level: the same level, then the lower levels from the nearest down, then the upper ones;</item>
    ///         <item>
    ///             within a level, by distance in the plane, and at one distance the four straight neighbours first
    ///             (+z, +x, -z, -x), then the rest clockwise starting after +z.
    ///         </item>
    ///     </list>
    ///     The centre's own column (x and z both 0) is never offered: a creature placed straight above or below
    ///     another ends up on the same cell once both have fallen.
    /// </summary>
    internal static IEnumerable<(int x, int y, int z)> RingOffsets(int radius)
    {
        if (radius < 1)
        {
            yield break;
        }

        foreach (var cell in LevelOffsets(radius, 0))
        {
            yield return cell;
        }

        for (var down = 1; down <= radius; down++)
        {
            foreach (var cell in LevelOffsets(radius, -down))
            {
                yield return cell;
            }
        }

        for (var up = 1; up <= radius; up++)
        {
            foreach (var cell in LevelOffsets(radius, up))
            {
                yield return cell;
            }
        }
    }

    /// <summary>
    ///     The first offset that <paramref name="fits" /> accepts, walking the rings from the nearest (1) out to
    ///     <see cref="MaxRing" />, each in the order of <see cref="RingOffsets" />. The walk never starts farther
    ///     out: a cell of the nearest ring that was refused earlier, or chosen earlier and since taken, says
    ///     nothing about that ring's other cells at the moment of asking.
    /// </summary>
    /// <param name="fits">Whether a creature can be placed at an offset, judged from the current board.</param>
    /// <param name="offset">The offset found.</param>
    /// <returns>False when no offset within reach is accepted.</returns>
    internal static bool TryFindNearestOffset(Func<(int x, int y, int z), bool> fits, out (int x, int y, int z) offset)
    {
        for (var radius = 1; radius <= MaxRing; radius++)
        {
            foreach (var candidate in RingOffsets(radius))
            {
                if (!fits(candidate))
                {
                    continue;
                }

                offset = candidate;

                return true;
            }
        }

        offset = default;

        return false;
    }

    // The cells of the ring that lie on one level. On the ring's top and bottom levels that is the whole square
    // (every distance in the plane up to the radius); on the levels in between, only the square's edge.
    private static IEnumerable<(int x, int y, int z)> LevelOffsets(int radius, int y)
    {
        var first = Math.Abs(y) == radius ? 1 : radius;

        for (var planar = first; planar <= radius; planar++)
        {
            foreach (var (x, z) in SquareEdge(planar))
            {
                yield return (x, y, z);
            }
        }
    }

    // The cells at distance k in the plane: the four straight ones, then the others clockwise from the one after
    // (0, k). For k = 1 that is (0,1) (1,0) (0,-1) (-1,0) (1,1) (1,-1) (-1,-1) (-1,1).
    private static IEnumerable<(int x, int z)> SquareEdge(int k)
    {
        yield return (0, k);
        yield return (k, 0);
        yield return (0, -k);
        yield return (-k, 0);

        // top edge, right half
        for (var x = 1; x <= k; x++)
        {
            yield return (x, k);
        }

        // right edge, downwards
        for (var z = k - 1; z >= -k; z--)
        {
            if (z != 0)
            {
                yield return (k, z);
            }
        }

        // bottom edge, leftwards
        for (var x = k - 1; x >= -k; x--)
        {
            if (x != 0)
            {
                yield return (x, -k);
            }
        }

        // left edge, upwards
        for (var z = -k + 1; z <= k; z++)
        {
            if (z != 0)
            {
                yield return (-k, z);
            }
        }

        // top edge, left half
        for (var x = -k + 1; x <= -1; x++)
        {
            yield return (x, k);
        }
    }

    /// <summary>What to do with the record of two creatures a cast left on one cell.</summary>
    internal enum SeparationStep
    {
        /// <summary>Drop the record: there is nothing to part.</summary>
        Retire,

        /// <summary>Keep the record and ask again later.</summary>
        Wait,

        /// <summary>Move the creature that was brought along to a free cell.</summary>
        Part
    }

    /// <summary>
    ///     The decision for a pair left on one cell, from three facts read at the moment of asking.
    ///     <list type="bullet">
    ///         <item>A creature that is gone or dead ends it: nothing to part.</item>
    ///         <item>
    ///             Otherwise nothing is decided until both are settled (no fall of either still to come or
    ///             running), whether or not they share a cell right now. One of them can land while the other's
    ///             fall is still held back; they are apart then, and the other can still come down on the same
    ///             cell.
    ///         </item>
    ///         <item>Both settled: parted if their boxes share a cell, and the record dropped if they don't.</item>
    ///     </list>
    /// </summary>
    internal static SeparationStep NextSeparationStep(bool bothCanBeParted, bool bothSettled, bool boxesShareCell)
    {
        if (!bothCanBeParted)
        {
            return SeparationStep.Retire;
        }

        if (!bothSettled)
        {
            return SeparationStep.Wait;
        }

        return boxesShareCell ? SeparationStep.Part : SeparationStep.Retire;
    }

    /// <summary>Whether two boxes of cells, each given by its lowest and highest corner (inclusive), share a cell.</summary>
    internal static bool BoxesOverlap(
        (int x, int y, int z) minA, (int x, int y, int z) maxA,
        (int x, int y, int z) minB, (int x, int y, int z) maxB)
    {
        return minA.x <= maxB.x && maxA.x >= minB.x &&
               minA.y <= maxB.y && maxA.y >= minB.y &&
               minA.z <= maxB.z && maxA.z >= minB.z;
    }
}
