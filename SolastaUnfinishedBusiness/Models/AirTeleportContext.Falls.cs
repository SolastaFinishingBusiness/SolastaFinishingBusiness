using System.Collections.Generic;
using System.Linq;

namespace SolastaUnfinishedBusiness.Models;

// When a creature teleported into the air falls (issue #159).
//
// What the game does. A teleport's arrival runs the footing check at once (TeleportCharacter -> FinishMoveTo ->
// FinalizeNewPosition -> CheckCharacterFooting), in the middle of the cast applying its effect. A fall started
// there stops the creature's actions, the cast included (MakeCharacterFall -> StopCharacterActions), so the rest of
// the cast (the stealth it breaks, the mod's own steps after the effect, Dimension Door's second creature) would be
// cut off or would run with the caster already falling.
//
// What this does. A creature the cast sends to an air cell is held from right before the cast applies its effect:
// its footing checks are skipped and remembered. When the action manager has finished the cast
// (GameLocationActionManager.FinishActionExecution), the remembered check is made, for the caster and then for the
// creature brought along, one right after the other. Whether each falls, how far, the damage, Feather Fall and the
// kill of a creature that leaves the map are the game's, from where the creature is. Both falls then run side by
// side like any two falls in the game.
//
// What may come after the cast. By the time the checks are made the game has already started the caster's next
// queued action, but only as far as announcing it (SignalActionStarting); it hasn't run a step. A fall stops it like
// any fall stops a creature's actions: the ones that can be aborted are, an action that can't be aborted (the game's
// own forced moves) stays and runs after the fall has started.
//
// Multiplayer. Holds, the moment of release and the order are worked out on every computer from the cast and the
// game's own state, and the release happens inside the action manager's update, which only runs on the shared
// fixed steps.
internal static partial class AirTeleportContext
{
    // the casts whose arrivals are held, oldest first
    private static readonly List<HeldCast> Casts = [];

    // Creatures whose remembered check was handed to the push deferral (ForcedMovementFallContext) because it
    // holds them for a push still to come, until that check has been made or dropped there.
    private static readonly HashSet<GameLocationCharacter> OwedElsewhere = [];

    /// <summary>
    ///     Whether saving must wait: a cast's arrivals are held, or a check handed to the push deferral hasn't been
    ///     made yet. A game saved in between would store a creature standing in the air with nothing left to make
    ///     it fall after a load (nothing here is saved). Its own gate, not one of the game's permission tokens:
    ///     the game clears those on its own schedule (the Action token on every action update outside battle).
    /// </summary>
    internal static bool BlocksSaving => Casts.Count > 0 || OwedElsewhere.Count > 0;

    /// <summary>
    ///     Called by a cast on positions right before it applies its effect to them (the teleports). For one of
    ///     the two spells aimed at an air cell, the caster is held from here on.
    /// </summary>
    internal static void BeforeApply(
        CharacterActionMagicEffect action, IGameLocationPositioningService positioningService)
    {
        var actionParams = action.ActionParams;

        if (!Applies(actionParams.RulesetEffect) ||
            actionParams.Positions.Count == 0 ||
            action.ActingCharacter is not { } caster ||
            !IsAirCell(positioningService, caster, actionParams.Positions[0]))
        {
            return;
        }

        BeginCast(action, [caster]);
    }

    /// <summary>
    ///     Holds the creatures a cast is about to send to air cells. Called right before the cast applies its
    ///     effect, with the caster first: the order here is the order of the checks made at the end.
    /// </summary>
    internal static void BeginCast(CharacterAction action, List<GameLocationCharacter> arrivals)
    {
        if (action == null ||
            arrivals is not { Count: > 0 } ||
            ServiceRepository.GetService<IGameLocationActionService>() is not GameLocationActionManager manager)
        {
            return;
        }

        // The release point is the manager finishing the action, which it only does for an action in its
        // character's running chain. An action run any other way (at once, outside the chains) is not held: its
        // arrivals get the game's own footing check on arrival.
        if (!IsInRunningChain(manager, action))
        {
            Log($"{Name(action.ActingCharacter)}: cast not in its running chain, arrivals not held");

            return;
        }

        var cast = new HeldCast(action, manager);

        foreach (var character in arrivals)
        {
            if (character != null && cast.Entries.All(entry => entry.Character != character))
            {
                cast.Entries.Add(new Entry(character));
            }
        }

        Casts.Add(cast);
    }

    /// <summary>
    ///     First test of the prefix of GameLocationCharacter.CheckCharacterFooting. A held creature's check is
    ///     skipped and remembered with what it was asked with: whether Feather Fall was forced, and whether the
    ///     creature was being pushed (the game judges a pushed creature without wall support).
    /// </summary>
    /// <returns>False when the check is put off: the game's method must not run now.</returns>
    internal static bool BeforeFootingCheck(GameLocationCharacter character, bool forceFeatherFall)
    {
        if (Casts.Count == 0 || FindEntry(character) is not { } entry)
        {
            return true;
        }

        entry.Owed = true;
        entry.FeatherFall |= forceFeatherFall;
        entry.WhilePushed |= character.Pushed;

        return false;
    }

    /// <summary>
    ///     Postfix of GameLocationActionManager.FinishActionExecution. For a held cast this is the release point:
    ///     the cast's whole Execute has run, the game has queued the cast's resulting actions and started (but not
    ///     stepped) whatever comes next for the caster.
    /// </summary>
    /// <param name="manager">The action manager.</param>
    /// <param name="action">The action the manager has just finished.</param>
    /// <param name="newChainStarted">
    ///     The game's flag for its update loop: when true, the loop reads the character's chain again and advances
    ///     it in the same update. Set when a fall started here replaced the character's running chain.
    /// </param>
    internal static void AfterActionFinished(
        GameLocationActionManager manager, CharacterAction action, ref bool newChainStarted)
    {
        if (action == null)
        {
            return;
        }

        if (Casts.Count > 0 && Casts.Find(held => held.Action == action) is { } cast)
        {
            // taken out first: the checks below must reach the game's method, and nothing they set off can find
            // the cast again
            Casts.Remove(cast);
            Release(cast, manager, action.ActingCharacter, ref newChainStarted);
        }
    }

    /// <summary>
    ///     Postfix of GameLocationActionManager.UpdateImpl, after the push deferral's own. Catches what never
    ///     reaches the release point: a cast the game dropped from its character's chain without finishing it (its
    ///     arrivals are let go in the same order), and holds left from a location that is gone.
    /// </summary>
    internal static void AfterActionUpdate(GameLocationActionManager manager)
    {
        if (Casts.Count == 0 && OwedElsewhere.Count == 0)
        {
            return;
        }

        // as the push deferral: only on the frames the game's update acted on (the shared fixed steps in
        // multiplayer), so a fall starts at the same moment on every computer
        if (!NetworkingDefinitions.CanUpdate())
        {
            return;
        }

        if (ServiceRepository.GetService<IGameLocationService>() is not { LocationShuttingDown: false })
        {
            // the location is going: its creatures are about to be destroyed, nothing is owed to them
            Casts.Clear();
            OwedElsewhere.Clear();

            return;
        }

        foreach (var cast in Casts.ToArray())
        {
            if (cast.Manager != manager)
            {
                // from a location that has been left
                Casts.Remove(cast);

                continue;
            }

            if (IsInRunningChain(manager, cast.Action))
            {
                continue;
            }

            Casts.Remove(cast);
            Log($"{Name(cast.Action.ActingCharacter)}: cast left its chain unfinished, arrivals let go");

            var ignored = false;

            Release(cast, manager, null, ref ignored);
        }

        // A check handed to the push deferral ends there on every path (ObligationEnded). Should a hold ever go
        // without telling, the entry is dropped here so that saving can't stay blocked.
        if (OwedElsewhere.Count > 0)
        {
            OwedElsewhere.RemoveWhere(character => !ForcedMovementFallContext.HasAdoptedCheck(character));
        }
    }

    /// <summary>
    ///     Whether a creature held here, with a check remembered, is on a cell it can't stay on. The game's push
    ///     action asks this (through ForcedMovementFallContext.IsFallingOrLeftInAir) after a push has landed: over
    ///     a drop it counts on the fall having started and doesn't wait for the creature to get back on its feet.
    ///     With the fall held back here, that wait would last until the game gives up after 10 seconds.
    /// </summary>
    internal static bool IsHeldOverDrop(GameLocationCharacter character)
    {
        // the same test, with the same values, as the push deferral's
        return Casts.Count > 0 &&
               FindEntry(character) is { Owed: true } &&
               ServiceRepository.GetService<IGameLocationPositioningService>() is { } positioningService &&
               !positioningService.CanCharacterStayAtPosition(character, character.LocationPosition, true, false, false);
    }

    /// <summary>
    ///     Called by the push deferral when a check handed to it has been made, or dropped because its creature or
    ///     location is gone. Saving is no longer blocked on its account.
    /// </summary>
    internal static void ObligationEnded(GameLocationCharacter character)
    {
        if (OwedElsewhere.Count > 0)
        {
            OwedElsewhere.Remove(character);
        }
    }

    /// <summary>Called by the push deferral when it drops all its holds (the location is going).</summary>
    internal static void ObligationsCleared()
    {
        OwedElsewhere.Clear();
    }

    // Is this creature held here, or is a check of it still to be made by the push deferral?
    private static bool OwesCheck(GameLocationCharacter character)
    {
        return FindEntry(character) != null ||
               OwedElsewhere.Contains(character) ||
               ForcedMovementFallContext.HasAdoptedCheck(character);
    }

    // Makes the remembered checks of a cast that is over, caster first. Each fall is queued by the game in its own
    // chain in that order; from then on the game advances them in its own per-character order, the same on every
    // computer.
    private static void Release(
        HeldCast cast, GameLocationActionManager manager, GameLocationCharacter loopCharacter, ref bool newChainStarted)
    {
        var chainBefore = RunningChain(manager, loopCharacter);

        foreach (var entry in cast.Entries)
        {
            ReplayOrHandOff(entry);
        }

        // A fall started here stops the character's actions and queues the fall. If that put another chain in
        // the place of the one the game's loop is working on, the loop is told to read it again, so that the chain
        // now running is advanced once in this update, as after any chain the game starts itself.
        if (loopCharacter != null &&
            RunningChain(manager, loopCharacter) is { } chainAfter &&
            chainAfter != chainBefore)
        {
            newChainStarted = true;
        }
    }

    // Exactly once per entry: the cast was taken out of the list before this runs.
    private static void ReplayOrHandOff(Entry entry)
    {
        var character = entry.Character;

        if (!entry.Owed || character is not { Valid: true } || character.RulesetCharacter == null)
        {
            return;
        }

        // Another action's push or pull is still to come for this creature, and the push deferral holds it for
        // that: the check goes there with what it was asked with, and is made after that push (its design). The
        // other creature of the cast isn't made to wait for it.
        if (ForcedMovementFallContext.AdoptOwedCheck(character, entry.FeatherFall, entry.WhilePushed))
        {
            OwedElsewhere.Add(character);
            Log($"{Name(character)}: footing check handed to the push deferral");

            return;
        }

        var pushed = character.Pushed;

        // judged as the remembered check would have been; the flag is only raised for the length of the check
        character.Pushed = pushed || entry.WhilePushed;

        try
        {
            character.CheckCharacterFooting(entry.FeatherFall);
        }
        finally
        {
            character.Pushed = pushed;
        }

        Log($"{Name(character)} at {Cell(character.LocationPosition)}: " +
            $"cast over, footing checked, {(character.Falling ? "falls" : "stays")}");
    }

    private static Entry FindEntry(GameLocationCharacter character)
    {
        foreach (var cast in Casts)
        {
            foreach (var entry in cast.Entries)
            {
                if (entry.Character == character)
                {
                    return entry;
                }
            }
        }

        return null;
    }

    private static GameLocationActionManager.ActionChainSlot RunningChain(
        GameLocationActionManager manager, GameLocationCharacter character)
    {
        return character != null &&
               manager.actionChainByCharacter != null &&
               manager.actionChainByCharacter.TryGetValue(character, out var slot)
            ? slot
            : null;
    }

    private static bool IsInRunningChain(GameLocationActionManager manager, CharacterAction action)
    {
        return RunningChain(manager, action.ActingCharacter)?.actionQueue is { } queue &&
               queue.Any(queueSlot => queueSlot?.action == action);
    }

    private static string Name(GameLocationCharacter character)
    {
        return character == null ? "(none)" : $"{character.Name} ({character.Guid})";
    }

    private static string Cell(TA.int3 cell)
    {
        return $"({cell.x},{cell.y},{cell.z})";
    }

    private sealed class HeldCast(CharacterAction action, GameLocationActionManager manager)
    {
        internal CharacterAction Action { get; } = action;

        // the action manager of the location the cast runs in; a hold never outlives it
        internal GameLocationActionManager Manager { get; } = manager;

        // the held creatures, caster first
        internal List<Entry> Entries { get; } = [];
    }

    private sealed class Entry(GameLocationCharacter character)
    {
        internal GameLocationCharacter Character { get; } = character;

        // a footing check was skipped and none has been made since
        internal bool Owed { get; set; }

        // what the skipped checks were asked with
        internal bool FeatherFall { get; set; }
        internal bool WhilePushed { get; set; }
    }
}
