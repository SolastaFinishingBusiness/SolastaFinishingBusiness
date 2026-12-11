using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Globalization;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Behaviors;
using TA;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Models;

// Forced movement through areas (issue #29, task 4).
//
// What the game does. A push or pull (Repelling Blast, Grasp of Hadar, Thorn Whip, Thunderwave, ...) is one move: the
// game's CharacterActionPushed starts one animation and, when it ends, StopMoving -> FinishMoveTo changes the creature's
// cell once, from where it started to where it lands. Areas such as Spike Growth or Spirit Guardians are worked out by
// GameLocationEnvironmentManager.OccupationChanged, which runs after each change of cell and finds the creatures of an
// area through the map's occupant lists. So only the landing cell ever counted: a creature pushed two cells into Spike
// Growth took one lot of damage instead of two, and one pushed right through an area to a clear cell took none.
//
// What this does. The cells a push goes through are recorded when the push is worked out (Record) and tied to the push
// action made for it (BindToAction, PushStarting). Just before the game changes the creature's cell to the landing cell
// (BeforeMoveCommitted, from FinishMoveTo) the creature is stepped through those cells in order. Each step moves it in the occupant lists, exactly as the game does, and then runs the
// game's own OccupationChanged for areas. The game's rules therefore decide everything, the same as for walking:
// - entering an area applies its "on enter" effect once;
// - each further cell inside applies its "on move" effect (Spike Growth, Mantle of Thorns);
// - leaving removes the creature from the area, with no damage, so a later entry counts as a new entry;
// - target restrictions, saving throws, resistances and immunities are the area's own.
// The landing cell is not handled here: the game's FinishMoveTo does it right after, as it always did, and it sees what
// the steps left behind (a creature already inside an area gets "on move", not a second "on enter").
//
// What it leaves alone, on purpose:
// - Nothing but areas runs for the cells in between. The rest of what a real change of cell does
//   (FinalizeNewPosition: pressure plates and trap volumes, falling, sight, the AI, the auras the creature carries) is
//   skipped for those cells, see SkipFinalizeNewPosition, and still happens once for the landing cell.
// - The animation, the push action and what follows it (grapple checks, Cauterizing Flames) are unchanged: this is not a
//   second action and adds no waiting.
// - Teleports, swaps and the wall push have no cells in between. Neither has a grapple drag (GrappleContext): it
//   is a one-cell pull, decided during the grappler's step and queued as a Pushed action to that cell, whose own
//   FinishMoveTo applies the landing cell's areas once; nothing is recorded for it here.
//
// Multiplayer. Everything here follows from the game state alone: the cells come from the push solver at the moment the
// push is made, on every computer alike, and never from aiming previews, which only the aiming player's computer runs
// (see Record). The extra saving throws and damage rolls happen at the same point of the same action on every computer.
// Not yet checked on two computers.
internal static class ForcedMovementContext
{
    // a push never goes this far; only stops the search for cells if a solver should misbehave
    private const int MaxSteps = 60;

    // "[ForcedMove]" lines per launch (Logging > "Forced movement through areas")
    private const int MaxLines = 300;

    // A route goes through three places, so that it can only ever be used by the push it was worked out for. A single
    // "latest route" per creature would let a second push, worked out while the first was still on its way, replace or
    // lose the first one's cells, depending on timing.
    //
    // 1. Solved: worked out inside the ApplyMotionForm call that is running, waiting for that same call to hand its
    //    push to the action service. Emptied when the call ends, so nothing waits longer than that.
    private static readonly Dictionary<GameLocationCharacter, Route> Solved = [];

    // 2. Bound: tied to the parameters of the push action that was queued for it. The action may start much later,
    //    or never; held weakly, so parameters that are dropped take the route with them.
    private static readonly ConditionalWeakTable<CharacterActionParams, Route> Bound = new();

    // 3. Active: the route of the push action that has started for a creature. Every push action that starts sets or
    //    clears it (PushStarting), so a push without a route never inherits an earlier one's. Held weakly as well.
    private static readonly ConditionalWeakTable<GameLocationCharacter, Route> Active = new();

    // What the mod's own solver reported about the run that just ended (the cells it went through, and what happened
    // at a ceiling), handed from the patch that ran it to Record (see TakeSolverTrace). Null when the game's solver
    // ran. It lives for that one solve: Record takes it at once, and the next solve gets a new one.
    private static PushTrace _solverTrace;

    // how many ApplyMotionForm calls are running (they don't nest in practice; a count is simply safe)
    private static int _motionFormDepth;

    // true while Record asks the solver for shorter pushes, so those calls aren't recorded themselves
    private static bool _solvingSteps;

    private static int _lines;

    // the aiming preview's own lines (LogPreviewSolve), counted apart from the real pushes' lines
    private const int MaxPreviewLines = 80;
    private static int _previewLines;

    // True only while MoveOccupant changes the creature's cell for a step in between. The patch on
    // GameLocationPositioningManager.FinalizeNewPosition then does nothing, so the step updates the occupant lists and
    // the creature's cell and nothing else.
    internal static bool SkipFinalizeNewPosition { get; private set; }

    private static bool IsLogOn =>
        Main.Settings is { EnableAdditionalLogging: true, LogForcedMovement: true } && _lines <= MaxLines;

    // ApplyMotionForm (the game applying a push, pull or other motion to a creature) is starting or has ended. Only
    // pushes worked out inside it are recorded.
    // Keep a cast's rule across yields and across every target it pushes. Weak keys also release
    // snapshots for abandoned actions whose normal completion callback never runs.
    private sealed class PushRule(bool slide)
    {
        internal readonly bool Slide = slide;
        internal int Actions;
    }

    private static readonly WeakKeyTable<RulesetEffect, PushRule> CastPushRules = new();
    private static readonly WeakKeyTable<CharacterAction, RulesetEffect> PushEffects = new();
    private static readonly Stack<bool> MotionRules = new();

    internal static bool CeilingSlide => MultiplayerSessionContext.UseRoomCeilingSlide && MotionRules.Count > 0
        ? MotionRules.Peek()
        : MultiplayerSessionContext.CeilingSlide;

    internal static void CapturePushRule(CharacterAction action)
    {
        if (!MultiplayerSessionContext.UseRoomCeilingSlide || action.ActionParams?.RulesetEffect is not { } effect ||
            PushEffects.TryGetValue(action, out _))
        {
            return;
        }

        // A sub-action sharing the effect inherits its first rule until the last participating action ends.
        if (!CastPushRules.TryGetValue(effect, out var rule))
        {
            rule = new PushRule(MultiplayerSessionContext.CeilingSlide);
            CastPushRules.Add(effect, rule);
        }

        rule.Actions++;
        PushEffects.Add(action, effect);
    }

    internal static void ReleasePushRule(CharacterAction action)
    {
        if (PushEffects.TryGetValue(action, out var effect))
        {
            PushEffects.Remove(action);
            if (CastPushRules.TryGetValue(effect, out var rule) && --rule.Actions == 0)
            {
                CastPushRules.Remove(effect);
            }
        }
    }

    internal static void EnterMotionForm(RulesetEffect effect)
    {
        MotionRules.Push(CastPushRules.TryGetValue(effect, out var rule) ? rule.Slide : MultiplayerSessionContext.CeilingSlide);
        _motionFormDepth++;
    }

    internal static void ExitMotionForm()
    {
        if (_motionFormDepth > 0)
        {
            MotionRules.Pop();
            _motionFormDepth--;
        }

        // whatever was worked out in this call and not handed to the action service was never made into a push
        if (_motionFormDepth == 0)
        {
            Solved.Clear();
            _solverTrace = null;
        }
    }

    // For the patch that runs the mod's own solver (MotionContext.ComputePushDestinationFrom, used when vertical
    // pushes and pulls are enabled): a trace for the solver to put each cell it accepts in, or null when this run
    // isn't recorded. The mod's solver can report its cells itself, which is exact for every distance it supports,
    // including a pull onto the source's own cell (MotionContext.PullOntoCaster, Gravity Fissure), whose last step no
    // plain distance asks for, and a push that turns level under a ceiling, whose cells aren't on one line.
    internal static PushTrace TakeSolverTrace()
    {
        _solverTrace = _solvingSteps || _motionFormDepth == 0 ? null : new PushTrace();

        return _solverTrace;
    }

    // Called after every run of the push solver (GameLocationEnvironmentManager.ComputePushDestination with a world
    // position as its source, which the other two forms call; either the game's solver or the mod's vertical one).
    //
    // The mod's solver hands over the cells it went through (TakeSolverTrace). The game's solver only reports where it
    // ended. It walks cell by cell, stops at the first cell the creature can't go to, and decides each step from the
    // steps before it alone, so the cell after k steps is what it returns when asked for a distance of k. Asking for
    // 1, 2, ... until the answer is the real destination gives the cells in between without copying the solver here.
    //
    // Only inside ApplyMotionForm: the solver also runs for aiming previews and for the AI's shove scoring, on one
    // computer only and for pushes that may never happen. Recording those could give two computers different cells.
    internal static void Record(
        bool result,
        Vector3 sourceCenter,
        GameLocationCharacter target,
        int distance,
        bool reverse,
        IGameLocationPositioningService positioningService,
        int3 destination)
    {
        if (_solvingSteps || _motionFormDepth == 0 || target == null)
        {
            return;
        }

        // the mod's solver, if it ran, left its trace here; taken at once so it can't be used for another run
        var solverTrace = _solverTrace;

        _solverTrace = null;

        // a new push for this creature in the same call replaces the one before it, also when it turns out to have
        // no cells in between
        Solved.Remove(target);

        var start = target.LocationPosition;

        // Before the early return below: a push that a ceiling stopped on the spot moves nothing, and is exactly the
        // one whose reason is worth a line.
        if (solverTrace != null && IsLogOn)
        {
            LogCeiling(target, distance, reverse, start, solverTrace);
        }

        if (!result || destination == start)
        {
            return;
        }

        if (solverTrace != null)
        {
            // Every accepted cell in order, the last being the destination (alone, for a push of one cell). For a
            // push that went level these are the cells of the bent route, corner included, so an area on the corner
            // acts although the straight line from start to destination passes it by.
            var solverSteps = solverTrace.Cells.Select(cell => cell.ToInt3()).ToList();

            if (solverSteps.Count > 0 && solverSteps[solverSteps.Count - 1] == destination)
            {
                solverSteps.RemoveAt(solverSteps.Count - 1);
                Keep(target, start, destination, solverSteps, sourceCenter, distance, reverse);
            }

            return;
        }

        var environmentService = ServiceRepository.GetService<IGameLocationEnvironmentService>();

        if (environmentService == null || positioningService == null)
        {
            return;
        }

        var cells = new List<int3>();
        var complete = false;

        _solvingSteps = true;

        try
        {
            for (var steps = 1; steps <= MaxSteps; steps++)
            {
                if (!environmentService.ComputePushDestination(
                        sourceCenter, target, steps, reverse, positioningService, out var cell, out _))
                {
                    break;
                }

                if (cell == destination)
                {
                    complete = true;

                    break;
                }

                // No progress: the shorter push ends where an earlier one did without reaching the destination. Not
                // expected from the game's solver; such a push only counts its landing cell.
                if (cell == start || cells.Contains(cell))
                {
                    break;
                }

                cells.Add(cell);
            }
        }
        finally
        {
            _solvingSteps = false;
        }

        // A push of one cell has nothing in between and is kept all the same: by the time it runs the creature may
        // stand somewhere else, and the move may be longer (see BeforeMoveCommitted).
        if (!complete)
        {
            return;
        }

        Keep(target, start, destination, cells, sourceCenter, distance, reverse);
    }

    // One line about what an upward step of the mod's solver met: a ceiling the push went level under, or why it
    // didn't go level. Nothing when no upward step was refused.
    private static void LogCeiling(
        GameLocationCharacter target, int distance, bool reverse, int3 start, PushTrace trace)
    {
        if (trace.Contact == PushRefusal.None)
        {
            return;
        }

        var what = trace.Contact == PushRefusal.FlightCap
            ? $"FlightCap cap={trace.FlightCap}"
            : trace.Contact.ToString();
        var line = $"{Name(target)} {(reverse ? "pull" : "push")} {distance}: " +
                   $"up refused at {Cell(trace.ContactCell.ToInt3())} ({what})";

        if (trace.Bent)
        {
            var level = trace.LevelDirection;

            Log($"{line}, level " +
                $"{level.X.ToString("0.##", CultureInfo.InvariantCulture)}," +
                $"{level.Z.ToString("0.##", CultureInfo.InvariantCulture)} " +
                $"from {Cell(trace.BendCell.ToInt3())} after {trace.CellsBeforeBend} cell(s) from {Cell(start)}");

            return;
        }

        var reason = trace.NotSlid switch
        {
            PushNotSlid.Pull => "a pull",
            PushNotSlid.SettingOff => "setting off",
            PushNotSlid.StraightUp => "straight up",
            _ => "not a ceiling"
        };

        Log($"{line}, not slid ({reason})");
    }

    private static void Keep(
        GameLocationCharacter target,
        int3 start,
        int3 destination,
        List<int3> cells,
        Vector3 sourceCenter,
        int distance,
        bool reverse)
    {
        Solved[target] = new Route(start, destination, cells, sourceCenter, distance, reverse);

        if (IsLogOn)
        {
            Log($"{Name(target)} {(reverse ? "pull" : "push")} {distance} recorded " +
                $"{Cell(start)} -> {Cell(destination)} through {string.Join(" ", cells.Select(Cell))}");
        }
    }

    // Called when anything is handed to the action service (GameLocationActionManager.ExecuteAction). Inside
    // ApplyMotionForm, a push action for a creature whose push was just worked out, going to that push's destination,
    // is the push the route belongs to: the game and the mod both work a push out and queue it in one go.
    internal static void BindToAction(CharacterActionParams actionParams)
    {
        if (_motionFormDepth == 0 ||
            actionParams?.ActingCharacter is not { } character ||
            actionParams.ActionDefinition?.Id is not
                (ActionDefinitions.Id.Pushed or (ActionDefinitions.Id)ExtraActionId.PushedCustom) ||
            !Solved.TryGetValue(character, out var route))
        {
            return;
        }

        Solved.Remove(character);

        if (actionParams.Positions.Count > 0 && actionParams.Positions[0] == route.Destination)
        {
            Bound.Remove(actionParams);
            Bound.Add(actionParams, route);
        }
    }

    // Called when a push action starts running (CharacterAction.Execute). From here to the end of this push, its route
    // is the creature's, and only its: a push with no route clears what an earlier, interrupted push may have left.
    internal static void PushStarting(CharacterAction action)
    {
        if (action?.ActingCharacter is not { } character)
        {
            return;
        }

        Active.Remove(character);

        if (action.ActionParams == null)
        {
            return;
        }

        if (Bound.TryGetValue(action.ActionParams, out var route))
        {
            Bound.Remove(action.ActionParams);

            // The creature isn't where this push was worked out from: a push queued ahead of it has moved it
            // since. With the setting off (Gameplay > Rules, on by default) the push runs as the game queued it,
            // to its old destination: for two beams of Repelling Blast that means the second push does nothing, as
            // in the game without this change.
            if (Main.Settings.PushOrPullOncePerHit && character.LocationPosition != route.Start)
            {
                route = WorkOutAgain(action.ActionParams, character, route);
            }
        }

        // a push of a spectral weapon is checked against the rule in force now, with or without a route
        route = CheckSpectralPush(action.ActionParams, character, route);

        if (route != null)
        {
            Active.Add(character, route);
        }
    }

    // Spectral weapons through walls (issue #163). A push is worked out when it is made and runs later, as one
    // move straight to its destination with no test of the cells on the way. The setting may have changed in
    // between, or the push may have been queued directly, so a push of a spectral weapon that was queued under a
    // rule, or that a rule applies to now, is checked when it starts, after WorkOutAgain (so from the cell the
    // weapon is really on) and before the push action reads its destination.
    //
    // What is checked: the cells BeforeMoveCommitted will step through (the route's cells when the weapon stands
    // on the route's start, else the straight line), then the destination itself, each step by the push solvers' own
    // test under the rule in force now (SpectralWeaponContext.AllowedPushSteps).
    // - Every step passes: nothing is changed.
    // - Cut short: the action's destination becomes the last cell reached, and the route is replaced by one to that
    //   cell through the checked cells before it, so the areas on those cells still act and BeforeMoveCommitted
    //   doesn't drop the route for going "somewhere else". A push without a route gets none, as before.
    // - Nothing passes: the action is pointed at the weapon's own cell, which the game's push takes as "nothing to
    //   do" (as WorkOutAgain does), and no route stays active.
    // Returns the route to make active, or null.
    private static Route CheckSpectralPush(
        CharacterActionParams actionParams, GameLocationCharacter character, Route route)
    {
        if (actionParams.Positions.Count == 0 || !SpectralWeaponContext.PushNeedsCheck(actionParams, character))
        {
            return route;
        }

        var start = character.LocationPosition;
        var destination = actionParams.Positions[0];

        if (destination == start)
        {
            return route;
        }

        // a route that doesn't lead to the action's destination isn't this push's: checked like a push without one
        if (route != null && route.Destination != destination)
        {
            route = null;
        }

        var cellsBetween = route != null && start == route.Start ? route.Cells : StraightLine(start, destination);
        var entries = SpectralRules.PushEntries(cellsBetween, destination);
        var allowed = SpectralWeaponContext.AllowedPushSteps(character, start, entries);

        if (allowed == entries.Count)
        {
            return route;
        }

        if (allowed == 0)
        {
            actionParams.Positions[0] = start;

            if (IsLogOn)
            {
                Log($"{Name(character)} can't be moved from {Cell(start)} towards {Cell(destination)} under its " +
                    "current movement rule, so this move does nothing");
            }

            return null;
        }

        var (reached, cells) = SpectralRules.TrimPush(entries, allowed);

        actionParams.Positions[0] = reached;

        if (IsLogOn)
        {
            Log($"{Name(character)} is stopped at {Cell(reached)} on its way from {Cell(start)} to " +
                $"{Cell(destination)} by its current movement rule");
        }

        return route == null
            ? null
            : new Route(start, reached, cells, route.SourceCenter, route.Distance, route.Reverse);
    }

    // In the game a queued push keeps the destination worked out when it was made (issue #33). The game works every
    // push of a cast out as its beam hits, before any of them has moved the creature, and runs them one after another.
    // So with two beams of Eldritch Blast and Repelling Blast on one creature, both pushes get the same destination:
    // the first moves the creature 2 cells and the second finds it already there and does nothing, so Repelling Blast
    // only pushes once. A pull worked out before a push runs (Grasp of Hadar with Repelling Blast) likewise runs to a
    // destination that makes no sense from where the push left the creature.
    //
    // So a push that starts from another cell than it was worked out from is worked out again, from the cell the
    // creature is really on, with the same source point, distance and direction, and the action is given that
    // destination before it reads it. Each beam's push then carries on from where the one before left the creature,
    // and still stops at walls and other creatures, since it is the same solver that decides.
    //
    // Returns the route of the new push, or null when there is nowhere to go from here.
    private static Route WorkOutAgain(
        CharacterActionParams actionParams, GameLocationCharacter character, Route route)
    {
        var environmentService = ServiceRepository.GetService<IGameLocationEnvironmentService>();
        var positioningService = ServiceRepository.GetService<IGameLocationPositioningService>();

        // without the services the push runs as the game queued it; BeforeMoveCommitted then uses the straight line
        if (environmentService == null || positioningService == null || actionParams.Positions.Count == 0)
        {
            return route;
        }

        var from = character.LocationPosition;

        // A push for this creature that an ApplyMotionForm call in progress has worked out and not queued yet. Not
        // expected while a push action starts, but the solve below must not lose it.
        Solved.TryGetValue(character, out var waiting);

        // the solve is recorded like any push that is really made (Record only records inside this scope)
        MotionRules.Push(route.Slide);
        _motionFormDepth++;

        try
        {
            var moves = environmentService.ComputePushDestination(
                route.SourceCenter, character, route.Distance, route.Reverse, positioningService,
                out var destination, out _);

            if (!moves || destination == from)
            {
                // Blocked from here (a wall or a creature right behind, or a pull that has already brought it next
                // to the source). The action is pointed at the cell the creature is on, which the game's push takes
                // as "nothing to do", instead of running to the stale destination.
                actionParams.Positions[0] = from;

                if (IsLogOn)
                {
                    Log($"{Name(character)} starts from {Cell(from)}, not {Cell(route.Start)} as worked out; " +
                        "nowhere to go from there, so this move does nothing");
                }

                return null;
            }

            // what Record kept for this solve: the same start and destination, with the cells in between
            if (!Solved.TryGetValue(character, out var fresh) || fresh.Destination != destination)
            {
                fresh = new Route(from, destination, [], route.SourceCenter, route.Distance, route.Reverse);
            }

            actionParams.Positions[0] = destination;

            if (IsLogOn)
            {
                Log($"{Name(character)} starts from {Cell(from)}, not {Cell(route.Start)} as worked out; " +
                    $"worked out again: {Cell(from)} -> {Cell(destination)}");
            }

            return fresh;
        }
        finally
        {
            _motionFormDepth--;

            MotionRules.Pop();

            if (waiting != null)
            {
                Solved[character] = waiting;
            }
            else
            {
                Solved.Remove(character);
            }
        }
    }

    // Called when a push action has run to its end: nothing of it is left to commit.
    internal static void PushEnded(GameLocationCharacter character)
    {
        if (character != null)
        {
            Active.Remove(character);
        }
    }

    // Called at the start of GameLocationCharacter.FinishMoveTo, which is where a move changes the creature's cell.
    // If this is the push whose route is active for the creature, step it through the cells in between first.
    //
    // Returns false when the game's FinishMoveTo must not run: an area's effect moved the creature somewhere else
    // while it was being stepped through, so the push's landing cell is no longer where it goes.
    internal static bool BeforeMoveCommitted(GameLocationCharacter character, int3 destination)
    {
        if (character == null || !Active.TryGetValue(character, out var route))
        {
            return true;
        }

        // Not a push committing (the creature walks or is teleported while a route is still active, which only an
        // interrupted push can leave behind): not this route's move.
        if (!character.Pushed)
        {
            return true;
        }

        // used once, whatever happens below
        Active.Remove(character);

        // Not the move that was recorded: it goes somewhere else. Do nothing and let the game handle the landing cell
        // as it always does.
        if (route.Destination != destination)
        {
            return true;
        }

        // Where the creature really is now. Usually where it stood when the push was worked out, and then the
        // solver's cells are the ones it goes through.
        //
        // Not always: the game works a push out when it is made but runs it later, from wherever the creature is by
        // then. Such a push is worked out again when it starts
        // (WorkOutAgain), so its route starts where the creature is. What is left for this branch is a push that
        // wasn't worked out again (the setting is off, or it couldn't be) and runs as the game queued it: one
        // straight move to the old destination, whose cells are those on the straight line. No solver checked
        // them, as none checked that move.
        var start = character.LocationPosition;
        var cells = start == route.Start ? route.Cells : StraightLine(start, destination);

        if (cells.Count == 0)
        {
            return true;
        }

        var positioningService = ServiceRepository.GetService<IGameLocationPositioningService>();

        if (positioningService == null ||
            ServiceRepository.GetService<IGameLocationEnvironmentService>()
                is not GameLocationEnvironmentManager environmentManager)
        {
            return true;
        }

        if (IsLogOn && start != route.Start)
        {
            Log($"{Name(character)} starts from {Cell(start)}, not {Cell(route.Start)} as worked out; " +
                $"straight to {Cell(destination)} through {string.Join(" ", cells.Select(Cell))}");
        }

        var current = start;
        bool displaced;

        try
        {
            displaced = StepThrough(character, cells, positioningService, environmentManager, ref current);
        }
        catch (Exception exception)
        {
            // An area's effect threw. Whatever it applied stays applied and is not tried again; the push itself
            // must still end properly, so the error is logged here and the move is committed below as usual. Left
            // to travel up, it would stop FinishMoveTo with the creature registered on a cell in between.
            Main.Error($"[ForcedMove] {Name(character)} at {Cell(current)}: {exception}");

            displaced = character.LocationPosition != current;
        }

        if (displaced)
        {
            // The creature is where the effect put it, fully moved there by the game (a teleport runs its own
            // FinishMoveTo, which also ends this move step). Committing the push's landing cell now would drag it
            // back out, so the game's FinishMoveTo is skipped.
            if (IsLogOn)
            {
                Log($"{Name(character)} was moved to {Cell(character.LocationPosition)} by an area; " +
                    $"the push to {Cell(destination)} is dropped");
            }

            return false;
        }

        // Put the creature back on the cell it started from, in the occupant lists only. FinishMoveTo then makes the
        // real move from start to landing cell exactly as the game does without the steps: one Moved event with the true
        // start, one FinalizeNewPosition for the landing cell, and the areas there worked out from what the steps left.
        if (current != start)
        {
            MoveOccupant(positioningService, character, current, start);
        }

        return true;
    }

    // The cells strictly between two cells on the straight line from one to the other: as many steps as the longest
    // axis is long, each axis advancing in proportion. Whole numbers only (halves round away from zero), so every
    // computer gets the same cells.
    private static List<int3> StraightLine(int3 from, int3 to)
    {
        var cells = new List<int3>();
        var delta = to - from;
        var steps = Mathf.Max(Mathf.Abs(delta.x), Mathf.Abs(delta.y), Mathf.Abs(delta.z));

        for (var step = 1; step < steps; step++)
        {
            cells.Add(from + new int3(
                Part(delta.x, step, steps), Part(delta.y, step, steps), Part(delta.z, step, steps)));
        }

        return cells;

        // length * step / steps, rounded to the nearest whole number
        static int Part(int length, int step, int steps)
        {
            return ((2 * length * step) + (length < 0 ? -steps : steps)) / (2 * steps);
        }
    }

    // Steps the creature through the given cells. Returns true if an area's effect moved the creature itself.
    // "current" is kept up to date for the caller, also when this throws.
    private static bool StepThrough(
        GameLocationCharacter character,
        List<int3> cells,
        IGameLocationPositioningService positioningService,
        GameLocationEnvironmentManager environmentManager,
        ref int3 current)
    {
        foreach (var cell in cells)
        {
            // A creature that died or dropped on an earlier cell is not affected by the cells after it. Only the
            // steps it completed count. Its body still ends on the landing cell: the push is one animation, already
            // played to the end, so the body is drawn there, and committing an earlier cell would leave the game
            // and the screen disagreeing about where it lies. A push also doesn't stop for a creature that drops.
            if (!CanBeAffected(character))
            {
                if (IsLogOn)
                {
                    Log($"{Name(character)} stopped being affected at {Cell(current)}; later cells skipped");
                }

                break;
            }

            var hitPoints = character.RulesetCharacter.CurrentHitPoints;

            MoveOccupant(positioningService, character, current, cell);
            current = cell;

            // The game's own handler for "a creature changed cell": adds the creature to the areas it is now in
            // (applying "on enter"), applies "on move" for the areas it was already in, and removes it from the
            // areas it left. The creature counts as moving because Pushed is set for the whole push.
            environmentManager.OccupationChanged(character);

            if (IsLogOn)
            {
                Log($"{Name(character)} at {Cell(cell)}: areas [{Areas(character)}], " +
                    $"hit points {hitPoints} -> {character.RulesetCharacter?.CurrentHitPoints}");
            }

            // An area's effect moved the creature itself (a teleport, say). The recorded cells no longer describe
            // where it is: stop.
            if (character.LocationPosition != cell)
            {
                return true;
            }
        }

        return false;
    }

    // Changes the creature's cell in the map's occupant lists (which areas use to find creatures) and on the creature
    // itself, through the game's own CharacterMoved, with the rest of a change of cell switched off.
    // GrappleContext also uses it to count a walking grappler on its next cell while working out a drag, and puts
    // the grappler back the same way.
    internal static void MoveOccupant(
        IGameLocationPositioningService positioningService,
        GameLocationCharacter character,
        int3 from,
        int3 to)
    {
        SkipFinalizeNewPosition = true;

        try
        {
            positioningService.CharacterMoved(character, from, to);
        }
        finally
        {
            SkipFinalizeNewPosition = false;
        }
    }

    // the same test the game's push makes before it moves a creature
    private static bool CanBeAffected(GameLocationCharacter character)
    {
        return GameLocationCharacter.IsValidCharacter(character) &&
               character.RulesetCharacter is { IsDeadOrDyingOrUnconscious: false };
    }

    private static string Name(GameLocationCharacter character)
    {
        return $"{character.Name} ({character.Guid})";
    }

    private static string Cell(int3 cell)
    {
        return $"({cell.x},{cell.y},{cell.z})";
    }

    private static string Areas(GameLocationCharacter character)
    {
        return string.Join(", ",
            character.AffectingGlobalEffects.Select(effect => effect.SourceDefinition?.Name ?? effect.GetType().Name));
    }

    // One solve the aiming preview asked the mod's solver for (PushSolver.Preview): where it would start the creature,
    // from what point, how far, and the cells it would go through, then the same ceiling line as a real push writes.
    // Matched against the real pushes' lines, it shows whether a preview that differs from the move the creature
    // then makes was asked something else (another start cell, source point or distance) or answered something else.
    // The preview asks again on every hover and aiming change, so these lines have their own small budget and never
    // use up the real pushes' lines. Logging only: never changes the preview or the game.
    internal static void LogPreviewSolve(
        GameLocationCharacter target,
        Vector3 sourceCenter,
        int3 from,
        int distance,
        bool reverse,
        bool moved,
        int3 destination,
        PushTrace trace)
    {
        if (Main.Settings is not { EnableAdditionalLogging: true, LogForcedMovement: true } ||
            _previewLines > MaxPreviewLines)
        {
            return;
        }

        _previewLines++;

        if (_previewLines > MaxPreviewLines)
        {
            Main.Info($"[ForcedMove] {MaxPreviewLines} preview lines this launch; no more");

            return;
        }

        var source = $"{sourceCenter.x.ToString("0.##", CultureInfo.InvariantCulture)}," +
                     $"{sourceCenter.y.ToString("0.##", CultureInfo.InvariantCulture)}," +
                     $"{sourceCenter.z.ToString("0.##", CultureInfo.InvariantCulture)}";
        var cells = string.Join(" ", trace.Cells.Select(cell => Cell(cell.ToInt3())));
        var what = trace.Contact switch
        {
            PushRefusal.None => "no upward step refused",
            PushRefusal.FlightCap => $"up refused at {Cell(trace.ContactCell.ToInt3())} (FlightCap cap={trace.FlightCap})",
            _ => $"up refused at {Cell(trace.ContactCell.ToInt3())} ({trace.Contact})"
        };
        var bend = trace.Bent
            ? $", level after {trace.CellsBeforeBend} cell(s) from {Cell(trace.BendCell.ToInt3())}"
            : trace.Contact == PushRefusal.None
                ? string.Empty
                : $", not slid ({trace.NotSlid})";

        Main.Info($"[ForcedMove] preview {Name(target)} at {Cell(target.LocationPosition)} " +
                  $"{(reverse ? "pull" : "push")} {distance} from {Cell(from)} source {source}: " +
                  $"{(moved ? $"to {Cell(destination)}" : "no move")}; cells {cells}; {what}{bend}");
    }

    // logging only: never changes what happens in the game
    private static void Log(string message)
    {
        _lines++;

        Main.Info(_lines > MaxLines
            ? $"[ForcedMove] {MaxLines} lines this launch; no more"
            : $"[ForcedMove] {message}");
    }

    private sealed class Route(
        int3 start, int3 destination, List<int3> cells, Vector3 sourceCenter, int distance, bool reverse)
    {
        internal int3 Start { get; } = start;
        internal int3 Destination { get; } = destination;
        internal List<int3> Cells { get; } = cells;

        // what the solver was asked, so the push can be worked out again from another cell (WorkOutAgain)
        internal Vector3 SourceCenter { get; } = sourceCenter;
        internal int Distance { get; } = distance;
        internal bool Reverse { get; } = reverse;
        internal bool Slide { get; } = CeilingSlide;
    }
}
