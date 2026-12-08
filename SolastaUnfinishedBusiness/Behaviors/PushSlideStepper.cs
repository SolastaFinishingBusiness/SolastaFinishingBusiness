using System;
using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Behaviors;

// The cell-by-cell walk of the mod's push and pull solver (MotionContext), kept free of Unity and game types so the
// headless checks (Tests/PushSlideChecks) can compile this very file. MotionContext feeds it the map through
// IPushGrid and converts the results back to the game's types.
//
// Gameplay. A push or pull moves a creature one cell per step along the line between the two centres, sliding past
// obstacles by dropping axes (Slide). On top of that, an upward push that meets a ceiling can carry on level:
// - a ceiling is a solid roof (the Top face of the cell is closed), the flying height limit of the column the step
//   goes into, or the top of the map;
// - from the first such contact the rest of the push runs level, in the push's own horizontal direction away from
//   the source, each level cell counting towards the distance; it never climbs again;
// - a level step is taken whole or not at all: any closed face or refused cell ends the push;
// - a push pointing exactly straight up stops at the ceiling, as do pulls and pushes with the rule switched off.

// A cell of the map, or a step between cells.
internal readonly struct PushCell(int x, int y, int z) : IEquatable<PushCell>
{
    internal static readonly PushCell Zero = new(0, 0, 0);

    internal int X { get; } = x;
    internal int Y { get; } = y;
    internal int Z { get; } = z;

    public static PushCell operator +(PushCell a, PushCell b)
    {
        return new PushCell(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    }

    public static PushCell operator -(PushCell a, PushCell b)
    {
        return new PushCell(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    }

    public static bool operator ==(PushCell a, PushCell b)
    {
        return a.X == b.X && a.Y == b.Y && a.Z == b.Z;
    }

    public static bool operator !=(PushCell a, PushCell b)
    {
        return !(a == b);
    }

    public bool Equals(PushCell other)
    {
        return this == other;
    }

    public override bool Equals(object obj)
    {
        return obj is PushCell other && this == other;
    }

    public override int GetHashCode()
    {
        return (((X * 397) ^ Y) * 397) ^ Z;
    }

    public override string ToString()
    {
        return $"({X},{Y},{Z})";
    }
}

// A point or direction in world space. Single precision, with every operation done in the same order as Unity's
// Vector3 does it, so each result equals Unity's single-precision arithmetic and the solver works out the same cells
// as it would with Vector3.
internal struct PushVec(float x, float y, float z)
{
    internal float X = x;
    internal float Y = y;
    internal float Z = z;

    public static PushVec operator +(PushVec a, PushVec b)
    {
        return new PushVec(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
    }

    public static PushVec operator -(PushVec a, PushVec b)
    {
        return new PushVec(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
    }

    public static PushVec operator -(PushVec a)
    {
        return new PushVec(-a.X, -a.Y, -a.Z);
    }

    // Unity's Vector3.normalized: a vector shorter than 1e-5 becomes zero
    internal readonly PushVec Normalized()
    {
        var length = (float)Math.Sqrt((X * X) + (Y * Y) + (Z * Z));

        return length > 1E-05f ? new PushVec(X / length, Y / length, Z / length) : new PushVec(0f, 0f, 0f);
    }

    // the longest axis, as Vector3Extensions.ChessboardLength
    internal readonly float ChessboardLength()
    {
        return Math.Max(Math.Abs(X), Math.Max(Math.Abs(Y), Math.Abs(Z)));
    }
}

// Why a step was refused. The first three are ceilings; the rest are whatever else can stop a creature.
internal enum PushRefusal
{
    None,

    // the Top face of the cell the creature is in is closed
    Roof,

    // the cell is above the flying height limit of its column
    FlightCap,

    // the cell, or part of a large creature's footprint, is above the top of the map
    GridTop,

    // outside the map in another way (past a side edge, or below it)
    OutsideGrid,

    // the cell allows neither walking nor crawling
    NoMoveFlag,

    // a crawl-only cell, where a creature can't be left standing
    Crawl,

    // the column has no flying height range at all: the game refuses a flyer there at any height
    NoFlightRange,

    // a large creature's footprint would straddle a wall
    InnerSide,

    // another creature is in the way
    Occupied,

    // a closed face that isn't a roof, with no way round it
    Face,

    // the game refused the cell and replaying its checks found no reason
    Unknown
}

// Why an upward step that was refused did not turn the push level.
internal enum PushNotSlid
{
    None,
    Pull,
    SettingOff,
    StraightUp,
    NotACeiling
}

// What the solver reports about one solve, for the forced-movement recorder and the aiming preview. It describes
// that solve only: the recorder takes it over as soon as the solve returns, and a new one is made for the next.
internal sealed class PushTrace
{
    // every cell the creature was moved to, in order; the last one is the destination
    internal List<PushCell> Cells { get; } = [];

    // the push met a ceiling and went level
    internal bool Bent { get; set; }

    // how many cells were accepted before it went level (0: it went level from the cell it started on)
    internal int CellsBeforeBend { get; set; }

    // the cell the level part starts from (the start cell when CellsBeforeBend is 0)
    internal PushCell BendCell { get; set; }

    // the horizontal direction of the level part
    internal PushVec LevelDirection { get; set; }

    // The first refusal of a step with an upward part: what refused it, and where. For a roof the cell is the one
    // the creature was in; for the others it is the cell that was tried. None when no upward step was refused.
    internal PushRefusal Contact { get; set; }
    internal PushCell ContactCell { get; set; }

    // the height limit that was exceeded, when Contact is FlightCap
    internal int FlightCap { get; set; }

    // set when there was such a refusal and the push did not go level
    internal PushNotSlid NotSlid { get; set; }
}

// A box of cells, both corners included. The game's map is a set of such boxes, one per sector
// (GameLocation.SectorBounds), and a cell is part of the map exactly when one of them contains it
// (GridAccessor.GetCellId answers CellId.Invalid for any other cell).
internal readonly struct PushBox(PushCell min, PushCell max)
{
    internal PushCell Min { get; } = min;
    internal PushCell Max { get; } = max;

    internal bool Contains(PushCell cell)
    {
        return cell.X >= Min.X && cell.X <= Max.X &&
               cell.Y >= Min.Y && cell.Y <= Max.Y &&
               cell.Z >= Min.Z && cell.Z <= Max.Z;
    }

    // The box has cells in the column of "cell", all of them lower than "cell".
    internal bool IsBelowInColumn(PushCell cell)
    {
        return cell.X >= Min.X && cell.X <= Max.X &&
               cell.Z >= Min.Z && cell.Z <= Max.Z &&
               Max.Y < cell.Y;
    }
}

// Tells the two ways of being outside the map apart, for a creature whose footprint (the cells "min" to "max", both
// included) has at least one cell outside it.
internal static class PushMapBounds
{
    // GridTop when the part of the footprint outside the map is only above it: every cell outside the map has a
    // cell of the map somewhere below it in its own column. OutsideGrid otherwise: a footprint past a side edge, or
    // below the map, has a cell with no map under it.
    //
    // The column is searched over its whole height, not only next to the footprint. A diagonal step up can enter a
    // column whose highest cell lies several cells lower than the footprint, beside a taller part of the map; that
    // cell is above the top of its column all the same, and the push can carry on level from the cell before.
    internal static PushRefusal OutsideKind(PushCell min, PushCell max, IReadOnlyList<PushBox> sectors)
    {
        for (var x = min.X; x <= max.X; x++)
        {
            for (var y = min.Y; y <= max.Y; y++)
            {
                for (var z = min.Z; z <= max.Z; z++)
                {
                    var cell = new PushCell(x, y, z);
                    var inside = false;
                    var mapBelow = false;

                    foreach (var sector in sectors)
                    {
                        inside = inside || sector.Contains(cell);
                        mapBelow = mapBelow || sector.IsBelowInColumn(cell);
                    }

                    if (!inside && !mapBelow)
                    {
                        return PushRefusal.OutsideGrid;
                    }
                }
            }
        }

        return PushRefusal.GridTop;
    }
}

// The map as the solver sees it. Every call only reads the game's state.
internal interface IPushGrid
{
    // Can the creature leave "position" by "step" (each part -1, 0 or 1): are all the faces it crosses open?
    bool FacesPass(PushCell step, PushCell position);

    // Is the Top face of "position" open to the creature?
    bool TopPasses(PushCell position);

    // Can the creature be left standing on "position"?
    bool CanPlace(PushCell position);

    // Why CanPlace refused "position": the first check that fails, in the game's own order. "flightCap" is the
    // height limit when the answer is FlightCap.
    PushRefusal RefusalOf(PushCell position, out int flightCap);
}

internal static class PushSlideStepper
{
    // As a pull distance: pull the creature onto the source's own cell instead of next to it.
    internal const int PullOntoCaster = -100;

    private const double Epsilon = 0.015;
    private const double StepHigh = 0.4 - Epsilon;
    private const double StepLow = 0.1 - Epsilon;

    // Works out where a push (or, with "reverse", a pull) of "distance" cells takes a creature standing on "start",
    // whose centre is "targetCenter", moved by something at "sourceCenter". Returns true when it moves at least one
    // cell; "destination" is then where it ends. "direction" is the direction of the move as first worked out,
    // also after the push has gone level, because callers use it as the push's direction.
    //
    // "slideOn" is the ceiling rule described at the top of this file. "trace", when given, receives the cells and
    // what happened at a ceiling; asking for it adds read-only questions to the grid and never changes the result.
    internal static bool Solve(
        PushVec sourceCenter,
        PushVec targetCenter,
        PushCell start,
        int distance,
        bool reverse,
        bool slideOn,
        IPushGrid grid,
        out PushCell destination,
        out PushVec direction,
        PushTrace trace = null)
    {
        // kept before normalising: its horizontal part gives the level direction, and tells a push that points
        // exactly straight up (both centres on one vertical line) from one that only rounds to straight up
        var raw = targetCenter - sourceCenter;

        direction = raw;

        if (reverse)
        {
            direction = -direction;

            var b = (int)direction.ChessboardLength() - 1;

            if (distance == PullOntoCaster) { b += 1; } //if we have magic number - pull right on top of source

            distance = distance <= 0 ? b : Math.Min(distance, b);
        }
        else
        {
            distance = Math.Max(1, distance);
        }

        direction = direction.Normalized();
        destination = start;

        var position = start;
        var delta = new PushVec(0f, 0f, 0f);
        var result = false;

        // ReSharper disable CompareOfFloatsByEqualityOperator
        var straightUp = raw.X == 0f && raw.Z == 0f;
        // ReSharper restore CompareOfFloatsByEqualityOperator

        // this solve may turn level at a ceiling
        var canSlide = slideOn && !reverse && !straightUp;

        // Refused upward steps are looked at when the answer can change the route, or when someone wants to know
        // (the trace). Only the first one counts: after it the push is level, or carries on with the rule not
        // applying to it.
        var classify = canSlide || trace != null;
        var contactSeen = false;

        var level = false;
        var levelDirection = new PushVec(0f, 0f, 0f);

        for (var index = 0; index < distance; ++index)
        {
            if (level)
            {
                // Level part: the step is made whole or the push ends. No sliding here: a diagonal with one closed
                // face stops instead of turning into a straight step, and nothing makes it climb or drop.
                delta += levelDirection;

                var levelStep = Step(delta, StepHigh);

                if (levelStep == PushCell.Zero)
                {
                    levelStep = Step(delta, StepLow);
                }

                if (levelStep == PushCell.Zero ||
                    !grid.FacesPass(levelStep, position) ||
                    !grid.CanPlace(position + levelStep))
                {
                    break;
                }

                position += levelStep;
                delta.X = levelStep.X == 0 ? delta.X : 0;
                delta.Z = levelStep.Z == 0 ? delta.Z : 0;
                destination = position;
                result = true;
                trace?.Cells.Add(position);

                continue;
            }

            delta += direction;

            var sides = Step(delta, StepHigh);

            if (sides == PushCell.Zero)
            {
                sides = Step(delta, StepLow);
            }

            var flag = sides != PushCell.Zero;
            var step = PushCell.Zero;

            if (flag)
            {
                step = Slide(sides, delta, position, grid, classify && !contactSeen, canSlide, out var roof);

                if (roof)
                {
                    contactSeen = true;

                    // which kind of ceiling, for the log only: at the top of the map the face is closed as well
                    var kind = PushRefusal.Roof;

                    if (trace != null &&
                        grid.RefusalOf(position + new PushCell(0, 1, 0), out _) == PushRefusal.GridTop)
                    {
                        kind = PushRefusal.GridTop;
                    }

                    if (Contact(kind, position, 0))
                    {
                        // Nothing was moved for this step. The same step of the distance is tried again, level: the
                        // refused attempt doesn't use up a cell.
                        delta = new PushVec(0f, 0f, 0f);
                        index--;

                        continue;
                    }
                }

                flag = step != PushCell.Zero;
                position += step;

                //zero delta based on full motion
                delta.X = sides.X == 0 ? delta.X : 0;
                delta.Y = sides.Y == 0 ? delta.Y : 0;
                delta.Z = sides.Z == 0 ? delta.Z : 0;
            }

            if (flag && grid.CanPlace(position))
            {
                destination = position;
                result = true;
                trace?.Cells.Add(position);

                continue;
            }

            // The step was refused: by its faces (flag is false, nothing was moved) or by the cell it led to.
            // Classified on the step that was really tried, so a step that Slide turned level is never a ceiling.
            if (classify && !contactSeen)
            {
                if (flag && step.Y > 0)
                {
                    contactSeen = true;

                    var refusal = grid.RefusalOf(position, out var flightCap);

                    if (refusal is PushRefusal.FlightCap or PushRefusal.GridTop)
                    {
                        if (Contact(refusal, position, flightCap))
                        {
                            // back to the last accepted cell, and the same step of the distance again, level
                            position = destination;
                            delta = new PushVec(0f, 0f, 0f);
                            index--;

                            continue;
                        }
                    }
                    else if (trace != null)
                    {
                        // anything else stops the push here, a refusal the replay can't explain (Unknown) included
                        trace.Contact = refusal;
                        trace.ContactCell = position;
                        trace.NotSlid = PushNotSlid.NotACeiling;
                    }
                }
                else if (!flag && sides.Y > 0 && trace != null)
                {
                    // closed faces that aren't a roof, with no way round them
                    trace.Contact = PushRefusal.Face;
                    trace.ContactCell = position;
                    trace.NotSlid = PushNotSlid.NotACeiling;
                }
            }

            break;
        }

        return result;

        // An upward step met a ceiling. Notes it in the trace and returns true when the push goes level from the
        // cell it is on.
        bool Contact(PushRefusal kind, PushCell cell, int flightCap)
        {
            if (trace != null)
            {
                trace.Contact = kind;
                trace.ContactCell = cell;
                trace.FlightCap = flightCap;
            }

            if (!canSlide)
            {
                if (trace != null)
                {
                    trace.NotSlid = reverse ? PushNotSlid.Pull :
                        !slideOn ? PushNotSlid.SettingOff : PushNotSlid.StraightUp;
                }

                return false;
            }

            level = true;

            // Away from the source along the ground. Never zero: canSlide rules out a push pointing straight up, so
            // after normalising one of the two parts is at least 0.707 and every level step moves a cell.
            levelDirection = new PushVec(raw.X, 0f, raw.Z).Normalized();

            if (trace == null)
            {
                return true;
            }

            trace.Bent = true;
            trace.CellsBeforeBend = trace.Cells.Count;
            trace.BendCell = trace.Cells.Count == 0 ? start : trace.Cells[trace.Cells.Count - 1];
            trace.LevelDirection = levelDirection;

            return true;
        }
    }

    // The step really made for "sides": the full step if its faces are open, else the best step with one or two
    // axes dropped, else zero.
    //
    // "checkTop": when the full step fails and goes up, ask whether the roof is what stopped it ("roof"). This is
    // asked before any step with fewer axes is built, so that a steep push, which rounds to straight up and has
    // nothing left once Y is dropped, is still seen to have met a roof. With "stopAtRoof" a roof ends the search:
    // the caller turns the push level instead. Without it the search goes on as if nothing had been asked.
    private static PushCell Slide(
        PushCell sides,
        PushVec delta,
        PushCell position,
        IPushGrid grid,
        bool checkTop,
        bool stopAtRoof,
        out bool roof)
    {
        roof = false;

        if (grid.FacesPass(sides, position))
        {
            return sides;
        }

        if (checkTop && sides.Y > 0 && !grid.TopPasses(position))
        {
            roof = true;

            if (stopAtRoof)
            {
                return PushCell.Zero;
            }
        }

        //Full motion didn't succeed, try sliding
        //try zeroing each direction and pick passing one with shortest zeroed delta
        //(the ranking compares the deltas signed, not by size: a negative one ranks before any positive one)

        var d = float.MaxValue;
        var slide = PushCell.Zero;
        PushCell tmp;

        //Try zeroing X axis
        if (sides.X != 0 && delta.X < d)
        {
            tmp = new PushCell(0, sides.Y, sides.Z);
            if (tmp != PushCell.Zero && grid.FacesPass(tmp, position))
            {
                d = delta.X;
                slide = tmp;
            }
        }

        //Try zeroing Y axis
        if (sides.Y != 0 && delta.Y < d)
        {
            tmp = new PushCell(sides.X, 0, sides.Z);
            if (tmp != PushCell.Zero && grid.FacesPass(tmp, position))
            {
                d = delta.Y;
                slide = tmp;
            }
        }

        //Try zeroing Z axis
        if (sides.Z != 0 && delta.Z < d)
        {
            tmp = new PushCell(sides.X, sides.Y, 0);
            if (tmp != PushCell.Zero && grid.FacesPass(tmp, position))
            {
                d = delta.Z;
                slide = tmp;
            }
        }

        //We either got successful slide, or no way to try double slide with Y=0
        if (slide != PushCell.Zero || sides.X == 0 || sides.Z == 0)
        {
            return slide;
        }

        //Last attempt: zero on Y and one of X/Z axis

        //Try zeroing X and Y axis
        if (delta.X < d)
        {
            tmp = new PushCell(0, 0, sides.Z);
            if (grid.FacesPass(tmp, position))
            {
                d = delta.X;
                slide = tmp;
            }
        }

        //Try zeroing Y and Z axis
        if (delta.Z >= d)
        {
            return slide;
        }

        tmp = new PushCell(sides.X, 0, 0);

        return grid.FacesPass(tmp, position) ? tmp : slide;
    }

    // Which neighbouring cell the accumulated movement points at: an axis counts once it has gathered "tolerance".
    private static PushCell Step(PushVec delta, double tolerance)
    {
        return new PushCell(
            Sign(delta.X) * (Math.Abs(delta.X) < tolerance ? 0 : 1),
            Sign(delta.Y) * (Math.Abs(delta.Y) < tolerance ? 0 : 1),
            Sign(delta.Z) * (Math.Abs(delta.Z) < tolerance ? 0 : 1)
        );
    }

    // Unity's Mathf.Sign: zero counts as positive
    private static int Sign(float value)
    {
        return value >= 0f ? 1 : -1;
    }
}
