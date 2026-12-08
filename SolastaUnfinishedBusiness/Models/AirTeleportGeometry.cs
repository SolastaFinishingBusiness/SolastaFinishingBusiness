using System;
using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     The grid arithmetic of teleports into the air (<c>AirTeleportContext</c>): the order in which the cells around a
///     destination are tried for a second creature, and whether two creatures' size boxes overlap. Plain integers
///     only and no game types, so the headless checks in Tests/AirTeleportChecks compile this file on its own.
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
