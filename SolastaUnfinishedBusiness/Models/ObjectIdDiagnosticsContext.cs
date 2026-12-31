using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Photon.Pun;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Models;

// TEMPORARY diagnostics (open issue 9, the object-ID desyncs in evidence/desync-issue-01/FINDINGS.md and
// evidence/object-id-code-investigation/). Every new
// ruleset object takes its ID from one counter (RulesetEntity.Register(true) -> RulesetEntityManager.GenerateGuid,
// which returns the counter and adds 1; unregistering never gives a number back), so an object made on one computer
// only shifts every later ID there. In the recorded session the host ended up 3 or 8 ahead of all the clients, once
// during a map change with no fight, and the gap came back within 500 ticks of a reload. Which objects the host made
// alone isn't known: this records every allocation so two computers' records can be compared line by line.
// What it records (in memory, a ring of RingSize entries; nothing is written per object):
// - every Register: the counter before, the ID given or kept, whether a new ID was made, the object's type and name;
// - GenerateGuid calls made outside Register (none known; counted in case);
// - UnregisterEntity, the counter being saved, loaded or reset, map unloads and loads, game loads, and character
//   reveals (the mod's fire-monster light replaces its light with a new ID on every reveal, even one the game skips:
//   a candidate cause);
// - a short call stack for every allocation made in a "window": from a map unload or load until WindowSeconds after the
//   last such event (real time, so it covers the loading screen and the first minute or so of play, where the gaps
//   formed; network ticks don't advance in single player). Outside windows only the cheap fields are kept.
// When it writes: at the end of each window (one file per window), and at a desync the mod detects (the whole ring),
// as text files in <UserData>\FinishingBusinessDiagnostics, at most MaxFilesPerLaunch per launch. Each computer
// writes its own; comparing the host's and one client's files for the same window shows the first object that differs.
// It never changes an ID, the counter or anything else in the game, and it doesn't force counters equal (live
// references may already point at differently numbered objects). It runs only in a multiplayer room, plus single
// player in development builds so it can be checked there. Remove once the cause is found.
//
// Inventory slots have a second ring of their own (InventoryRingSize entries, the "inv" lines of each file), so that
// other allocations can't push them out and they can't push out the others. A bag's slots take IDs from the same
// counter, so a bag resized on one computer alone shifts every later ID there. The inventory records are:
// - "epoch": the counter was read from a save; every computer starts a load from the same value, so the records after
//   it can be lined up between computers;
// - "slot": a new slot with an ID, its bag, the bag's owner, its place in the bag, and a call stack (always, not only
//   in a window). Slots made while a new bag is built are left out: the bag's "resize" record names their IDs;
// - "resize": one fit of a bag (see InventorySlotsContext): where it came from, the slot count before, the last filled
//   place, the smallest count allowed, the count the rule asks for, the count after, and the IDs of the slots it made;
// - "addsubitem": RulesetContainer.AddSubItem made a slot, or was asked to reserve one (testOnly with
//   prepareSelectedSlot): its arguments, whether a free slot was there, and the slot it returned;
// - "rebind": the mod bound an open panel again after its bag grew.
// Each is marked "shared" (must be equal on every computer, in order), "local" (a screen on this computer, or a bag
// without an ID: kept to read, never compared) or "noop" (a shared fit that changed nothing: computers may run those at
// different moments, so they aren't compared either). scripts/compare_object_ids.py --inventory compares two
// computers' shared records.
internal static class ObjectIdDiagnosticsContext
{
    private const int RingSize = 2048;
    private const float WindowSeconds = 120f;
    private const int StackFrames = 8;
    private const int MaxFilesPerLaunch = 40;
    private const int MaxStaleEffectReports = 64;
    private const int InventoryRingSize = 1024;

    // the "scope" column of an inventory record
    private const string ScopeShared = "shared";
    private const string ScopeLocal = "local";
    private const string ScopeNoOp = "noop";

    private static readonly Record[] Ring = new Record[RingSize];
    private static readonly InventoryRecord[] InventoryRing = new InventoryRecord[InventoryRingSize];

    // The fits and AddSubItem calls running now on this thread, innermost last: a slot registered meanwhile belongs to
    // the innermost one's bag. A list because they nest (a reorder adds items and then fits); per thread, like
    // _countersBefore, so registrations on another thread aren't taken for this one's.
    [ThreadStatic] private static List<InventoryOperation> _inventoryOperations;
    private static readonly string LaunchStamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
    private static readonly object Lock = new();

    private static long _sequence;
    private static long _inventorySequence;
    private static long _windowStartSequence = -1;
    private static float _windowEnd;
    private static string _windowReason;
    private static GameObject _driver;
    private static int _filesWritten;
    private static int _registerDepth;
    private static float _lastDesyncDump = -1000f;

    // Written to each file's header, so they can't push allocation records out of the ring. Counted since the launch.
    private static string _saveHandlerPatch = "not reached";
    private static long _lightingUnchanged;
    private static long _lightingPreviewSkipped;
    private static long _effectsWorkedOut;
    private static long _effectsStale;
    private static long _effectChecksFailed;

    // Register (via the patches) records whatever it allocated: in the prefix, the counter before; in the postfix, the
    // result. Nested registrations (an object registering its parts) each get their own record.
    [ThreadStatic] private static Stack<ulong> _countersBefore;

    // The switches are on the mod menu's Logging tab. The save patch's own result isn't behind them: it's one line per
    // launch, and an error there means a fix isn't in place.
    internal static bool Active =>
        Main.Settings is { EnableAdditionalLogging: true, LogObjectIdRecords: true } && InScope;

    // PowerBundle's stale effect check. It works effects out a second time, so it has its own switch.
    internal static bool StaleEffectChecksActive =>
        Main.Settings is { EnableAdditionalLogging: true, LogStaleEffectChecks: true } && InScope;

    private static bool InScope
    {
        get
        {
#if FB_DEVELOPMENT
            return true;
#else
            return PhotonNetwork.InRoom && !PhotonNetwork.OfflineMode;
#endif
        }
    }

    private static bool InWindow => _windowStartSequence >= 0;

    private static List<InventoryOperation> InventoryOperations => _inventoryOperations ??= [];

    private static ulong Counter => ServiceRepository.GetService<IRulesetEntityService>()?.CurrentGuid ?? 0;

    internal static long Tick =>
        (long)((ServiceRepository.GetService<INetworkingService>() as NetworkingManager)?.tick?.LocalTick ?? 0);

    #region Recording

    internal static void BeforeRegister()
    {
        _countersBefore ??= new Stack<ulong>();
        _countersBefore.Push(Counter);
        _registerDepth++;
    }

    internal static void AfterRegister(RulesetEntity entity, bool generateGuid)
    {
        _registerDepth = Math.Max(0, _registerDepth - 1);

        var before = _countersBefore is { Count: > 0 } ? _countersBefore.Pop() : 0;

        // A new inventory slot always gets a call stack, in or out of a window: slots are the allocations under
        // investigation, and the windows only cover the first minutes after a load.
        var newSlot = generateGuid && entity is RulesetInventorySlot;

        // a kept ID (generateGuid false) allocates nothing: recorded too, so restored objects can be told from new ones
        Add(generateGuid ? "new" : "keep", before, entity?.Guid ?? 0, entity, generateGuid || InWindow, null, newSlot);

        if (newSlot)
        {
            SlotCreated((RulesetInventorySlot)entity, before);
        }
    }

    // a GenerateGuid call that didn't come from Register: none is known, so each one is worth a stack
    internal static void AfterGenerateGuid(ulong result)
    {
        if (_registerDepth > 0)
        {
            return;
        }

        Add("generate", result, result, null, true);
    }

    internal static void Unregistered(RulesetEntity entity)
    {
        Add("unregister", Counter, entity?.Guid ?? 0, entity, false);
    }

    // reading the counter from a save opens the window: it happens just before the "game loaded" marker, and the value
    // read is the one every computer should start from (in game, 9260c5b3, it fell outside the window)
    internal static void CounterSerialized(string mode)
    {
        if (mode == "Read")
        {
            GadgetFlowDiagnostics.Reset();
            Transition("counter read from save");

            // the value every computer starts this load from: the comparison lines the inventory records up from here
            AddInventory(new InventoryRecord
            {
                Kind = "epoch", Scope = ScopeShared, CounterBefore = Counter, Note = "counter read from save"
            });
        }
        else
        {
            Marker($"counter {mode}");
        }
    }

    // Whether the patch stopping saves adding "effect ended" handlers really changed the game's code. It runs while the
    // mod loads, before any room exists, so it goes to the mod's log now and into each record file's header.
    internal static void SaveHandlerPatchResult(bool applied, string detail)
    {
        _saveHandlerPatch = applied ? "applied" : $"NOT applied ({detail})";

        if (applied)
        {
            Main.Info("[ObjectIds] save handler patch applied");
        }
        else
        {
            Main.Error($"[ObjectIds] save handler patch NOT applied: {detail}");
        }
    }

    // a light check that found nothing to change, which before would have used an ID: only counted, as there are many
    internal static void LightingUnchanged()
    {
        _lightingUnchanged++;
    }

    // a preview of the light that no longer touches the character: only counted, as there are many
    internal static void LightingPreviewSkipped()
    {
        _lightingPreviewSkipped++;
    }

    // a real change of a character's light conditions or effects. These should be the same on every computer, in order.
    internal static void LightingChanged(RulesetCharacter character, LocationDefinitions.LightingState state,
        IEnumerable<string> removed, IEnumerable<string> added, int effectsRemoved, int effectsAdded)
    {
        Add("lighting", Counter, character?.Guid ?? 0, character, false,
            $"state={state} removed=[{string.Join(",", removed)}] added=[{string.Join(",", added)}] " +
            $"effects -{effectsRemoved} +{effectsAdded}");
    }

    // Development builds only (a test's direct count, too costly to leave in players' builds). After a save: how many
    // handlers each active effect has. Every number should be 1, however many saves were made.
    [Conditional("FB_DEVELOPMENT")]
    internal static void RecordEffectHandlers(RulesetCharacter character)
    {
        if (character.SpellsCastByMe.Count + character.PowersUsedByMe.Count == 0)
        {
            return;
        }

        var spells = character.SpellsCastByMe.Select(x => x.TerminatedSelf?.GetInvocationList().Length ?? 0);
        var powers = character.PowersUsedByMe.Select(x => x.TerminatedSelf?.GetInvocationList().Length ?? 0);

        Add("handlers", Counter, character.Guid, character, false,
            $"after save: spells=[{string.Join(",", spells)}] powers=[{string.Join(",", powers)}]");
    }

    // Development builds only. How many handlers a character has after a panel binds or unbinds: these should go back
    // down on unbind, including for a hero downed while bound.
    [Conditional("FB_DEVELOPMENT")]
    internal static void RecordPanelHandlers(RulesetCharacter character, string when)
    {
        Add("handlers", Counter, character.Guid, character, false,
            $"{when}: powerActivated={character.PowerActivated?.GetInvocationList().Length ?? 0} " +
            $"refreshed={character.CharacterRefreshed?.GetInvocationList().Length ?? 0}");
    }

    // A short text of what a power's or spell's effect comes to, in the main things modifiers change. Two computers' texts
    // for the same use should be equal; a difference means they'd apply different rules. It's partial: equal texts don't
    // prove equal effects.
    internal static string SummarizeEffect(EffectDescription effect)
    {
        try
        {
            var text = new StringBuilder();

            text.Append("range=").Append(effect.RangeType).Append(':').Append(effect.RangeParameter)
                .Append(" target=").Append(effect.TargetType).Append(':').Append(effect.TargetParameter)
                .Append(',').Append(effect.TargetParameter2).Append(':').Append(effect.TargetSide)
                .Append(" duration=").Append(effect.DurationType).Append(':').Append(effect.DurationParameter)
                .Append(" save=").Append(effect.HasSavingThrow).Append(':').Append(effect.SavingThrowAbility)
                .Append(':').Append(effect.FixedSavingThrowDifficultyClass)
                .Append(':').Append(effect.DifficultyClassComputation)
                .Append(':').Append(effect.SavingThrowDifficultyAbility)
                .Append(" forms=");

            foreach (var form in effect.EffectForms)
            {
                text.Append('[').Append(form.FormType).Append(form.HasSavingThrow ? " save" : string.Empty);

                // ReSharper disable once SwitchStatementMissingSomeEnumCasesNoDefault
                switch (form.FormType)
                {
                    case EffectForm.EffectFormType.Damage when form.DamageForm != null:
                        var damage = form.DamageForm;
                        text.Append(' ').Append(damage.DamageType).Append(' ').Append(damage.DiceNumber)
                            .Append(damage.DieType).Append('+').Append(damage.BonusDamage)
                            .Append(damage.OverrideWithBardicInspirationDie ? " inspiration" : string.Empty);
                        break;
                    case EffectForm.EffectFormType.Healing when form.HealingForm != null:
                        var healing = form.HealingForm;
                        text.Append(' ').Append(healing.DiceNumber).Append(healing.DieType).Append('+')
                            .Append(healing.BonusHealing);
                        break;
                    case EffectForm.EffectFormType.Condition when form.ConditionForm != null:
                        text.Append(' ').Append(form.ConditionForm.ConditionDefinition?.Name);
                        break;
                    case EffectForm.EffectFormType.TemporaryHitPoints when form.TemporaryHitPointsForm != null:
                        text.Append(' ').Append(form.TemporaryHitPointsForm.BonusHitPoints);
                        break;
                    case EffectForm.EffectFormType.Summon when form.SummonForm != null:
                        text.Append(' ').Append(form.SummonForm.monsterDefinitionName).Append(' ')
                            .Append(form.SummonForm.effectProxyDefinitionName).Append(' ')
                            .Append(form.SummonForm.number);
                        break;
                }

                text.Append(']');
            }

            return text.ToString();
        }
        catch (Exception e)
        {
            return $"(no summary: {e.Message})";
        }
    }

    // A live effect's modified description was worked out. Goes in the ring to compare computers, but not the log.
    // Reads the power's save DC field directly: some modifiers set it, and the rules read it for this use.
    internal static void EffectWorkedOut(RulesetCharacter caster, BaseDefinition definition, RulesetEffect effect,
        EffectDescription description)
    {
        _effectsWorkedOut++;

        var saveDc = effect is RulesetEffectPower power ? $" powerSaveDC={power.usablePower?.saveDC}" : string.Empty;

        Add("effect", Counter, effect?.Guid ?? 0, caster, false,
            $"{definition?.Name}: {SummarizeEffect(description)}{saveDc}");
    }

    // The modifiers would now give something other than when the effect's result was kept: it's out of date, though an
    // effect may be meant to keep what it started with. The game still uses the kept result. Each kind of change is
    // reported once per effect (see PowerBundle), and the totals
    // are capped so a repeating case can't push allocation records out of the ring or fill the log.
    internal static void EffectStale(RulesetCharacter caster, BaseDefinition definition, RulesetEffect effect,
        string kept, string now, bool keptIsLate)
    {
        _effectsStale++;

        if (_effectsStale > MaxStaleEffectReports)
        {
            return;
        }

        var note = $"{definition?.Name} on {caster?.Name}: " +
                   $"{(keptIsLate ? "first seen, not from its start" : "kept")} [{kept}] but now [{now}]";

        Add("effect-stale", Counter, effect?.Guid ?? 0, caster, true, note);
        Main.Info($"[EffectCache] stale at tick {Tick}, frame {Time.frameCount}: {note}");
    }

    internal static void EffectCheckFailed(BaseDefinition definition, Exception e)
    {
        _effectChecksFailed++;

        if (_effectChecksFailed <= MaxStaleEffectReports)
        {
            Main.Info($"[EffectCache] couldn't check {definition?.Name}: {e.GetType().Name}: {e.Message}");
        }
    }

    internal static void CounterReset()
    {
        Marker("counter reset");
    }

    // a simulated rest (the rest screen's recovery list, RestPreviewContext): a plain entry at its start and end, with
    // the hero and the counter, so a trace shows allocations made inside it; it doesn't open or extend a window
    internal static void RestPreview(RulesetCharacter character, RuleDefinitions.RestType restType, bool begin)
    {
        Add("marker", Counter, character?.Guid ?? 0, character, false,
            $"rest preview {(begin ? "begin" : "end")} {restType}");
    }

    internal static void Revealed(GameLocationCharacter character)
    {
        Add("reveal", Counter, character?.RulesetCharacter?.Guid ?? 0, character?.RulesetCharacter, false,
            $"visible before={character?.Visible}");
    }

    // a map unload or load, or a game load: a window opens (or continues) and stays open until WindowSeconds after the
    // last of them
    internal static void Transition(string reason)
    {
        if (!Active)
        {
            return;
        }

        lock (Lock)
        {
            if (!InWindow)
            {
                _windowStartSequence = _sequence;
                _windowReason = reason;
            }

            _windowEnd = Time.realtimeSinceStartup + WindowSeconds;
        }

        if (!_driver)
        {
            _driver = new GameObject("FbObjectIdDiagnostics");
            UnityEngine.Object.DontDestroyOnLoad(_driver);
            _driver.AddComponent<Driver>();
        }

        Marker(reason);
    }

    private static void Marker(string text)
    {
        Add("marker", Counter, 0, null, false, text);
    }

    // alwaysStack: take the call stack outside a window too
    private static void Add(string kind, ulong counterBefore, ulong guid, RulesetEntity entity, bool stack,
        string note = null, bool alwaysStack = false)
    {
        if (!Active)
        {
            return;
        }

        try
        {
            var record = new Record
            {
                Kind = kind,
                Tick = Tick,
                Frame = Time.frameCount,
                CounterBefore = counterBefore,
                CounterAfter = Counter,
                Guid = guid,
                Type = entity?.GetType().Name,
                Name = NameOf(entity),
                Note = note,
                Stack = alwaysStack || (stack && InWindow) ? ShortStack() : null
            };

            lock (Lock)
            {
                record.Sequence = _sequence;
                Ring[_sequence % RingSize] = record;
                _sequence++;
            }
        }
        catch (Exception e)
        {
            // a diagnostic never interrupts the game
            Main.Error($"[ObjectIds] record failed: {e.Message}");
        }
    }

    // The game's SystemName reads the object's definition without checking it (RulesetItem.itemDefinition,
    // RulesetCondition.conditionDefinition and most others), so an object registered before its definition is set
    // throws there. The mod registers such objects while it builds its content at start-up: in game (9260c5b3) that lost
    // 299 records with "Object reference not set", all before the mod finished loading. The record is kept without a name.
    private static string NameOf(RulesetEntity entity)
    {
        if (entity == null)
        {
            return null;
        }

        try
        {
            return entity.SystemName;
        }
        catch (NullReferenceException)
        {
            return "(no definition yet)";
        }
    }

    // the callers above the patch, as Type.Method, skipping Harmony's and this file's frames
    private static string ShortStack()
    {
        var frames = new StackTrace(3, false).GetFrames();

        if (frames == null)
        {
            return null;
        }

        // in game (9260c5b3) the first two frames were the patch's postfix and Harmony's patched copy
        // ("RulesetEntity.Register_Patch2"): neither says who registered the object
        return string.Join(" < ", frames
            .Select(x => x.GetMethod())
            .Where(x => x != null && x.DeclaringType != typeof(ObjectIdDiagnosticsContext) &&
                        x.DeclaringType != typeof(InventorySlotsContext) &&
                        x.DeclaringType?.DeclaringType != typeof(Patches.ObjectIdDiagnosticsPatcher) &&
                        !x.Name.Contains("_Patch") &&
                        !(x.DeclaringType?.FullName ?? string.Empty).StartsWith("HarmonyLib"))
            .Take(StackFrames)
            .Select(x => $"{x.DeclaringType?.Name}.{x.Name}"));
    }

    #endregion

    #region Inventory records

    // A fit of a bag starts (InventorySlotsContext). Slots registered until EndFit belong to this bag. Returns whether a
    // record is being taken, so the caller can skip working out EndFit's arguments.
    internal static bool BeginFit(RulesetContainer container, string source)
    {
        if (!Active)
        {
            return false;
        }

        InventoryOperations.Add(new InventoryOperation
        {
            Container = container, Source = source, CounterBefore = Counter
        });

        return true;
    }

    // The fit is over: one "resize" record. local: a fit made for a screen on this computer, never compared; a bag
    // without an ID is local whatever fitted it (IsLocalBag).
    // lastFilled is the place of the last slot holding an item (-1: none), minimum the bag's smallest slot count,
    // target the count the rule asks for, and before and after the bag's real slot counts.
    internal static void EndFit(RulesetContainer container, bool local, int before, int lastFilled, int minimum,
        int target, int after)
    {
        var operation = PopOperation(container);

        if (operation == null || !Active)
        {
            return;
        }

        var changed = before != after || operation.FirstSlot != 0;

        AddInventory(new InventoryRecord
        {
            Kind = "resize",
            Scope = local || IsLocalBag(container) ? ScopeLocal : changed ? ScopeShared : ScopeNoOp,
            Source = operation.Source,
            Container = container,
            Before = before,
            LastFilled = lastFilled,
            Minimum = minimum,
            Target = target,
            After = after,
            CounterBefore = operation.CounterBefore,
            Note = operation.FirstSlot == 0 ? null : $"slots={operation.FirstSlot}..{operation.LastSlot}",
            // a fit from a caller the mod doesn't know is worth knowing: who asked for it
            Stack = operation.Source == InventorySlotsContext.SourceOther && changed ? ShortStack() : null
        });
    }

    // A screen showed a bag without resizing it (multiplayer): what the rule would have asked for against what the bag
    // has. wanted > has means no shared fit gave the bag the room the rule asks for.
    internal static void ScreenShown(RulesetContainer container, int lastFilled, int minimum, int wanted, int has)
    {
        if (!Active)
        {
            return;
        }

        AddInventory(new InventoryRecord
        {
            Kind = "resize",
            Scope = ScopeLocal,
            Source = InventorySlotsContext.SourceScreen,
            Container = container,
            Before = has,
            LastFilled = lastFilled,
            Minimum = minimum,
            Target = wanted,
            After = has,
            CounterBefore = Counter,
            Note = wanted > has ? "wanted more slots than the bag has" : null
        });
    }

    // The mod bound an open panel again because its bag's slot count changed under it (local to this computer).
    internal static void PanelRebound(RulesetContainer container, int boundBefore, int slotsNow)
    {
        if (!Active)
        {
            return;
        }

        AddInventory(new InventoryRecord
        {
            Kind = "rebind",
            Scope = ScopeLocal,
            Source = InventorySlotsContext.SourceScreen,
            Container = container,
            Before = boundBefore,
            After = slotsNow,
            CounterBefore = Counter
        });
    }

    // RulesetContainer.AddSubItem (the eight-argument one, which the others call) starts. Slots registered until
    // EndAddSubItem belong to this bag. Returns the bag's slot count, or -1 when no record is being taken.
    internal static int BeginAddSubItem(RulesetContainer container)
    {
        if (!Active || container == null)
        {
            return -1;
        }

        InventoryOperations.Add(new InventoryOperation
        {
            Container = container, Source = "addsubitem", CounterBefore = Counter
        });

        return container.InventorySlots.Count;
    }

    // AddSubItem is over. Recorded when it added a slot to the bag, and whenever it was asked to reserve a slot
    // (testOnly with prepareSelectedSlot, which adds a real slot when none is free): those reservations must happen on
    // every computer, so the records show one that didn't. Plain stores into a free slot and plain checks aren't
    // recorded: they add nothing, and screens run checks on one computer all the time.
    internal static void EndAddSubItem(RulesetContainer container, int countBefore, bool testOnly,
        bool prepareSelectedSlot, RulesetInventorySlot selectedSlot, bool stacked, bool result)
    {
        if (countBefore < 0)
        {
            return;
        }

        var operation = PopOperation(container);

        if (operation == null || !Active)
        {
            return;
        }

        var after = container.InventorySlots.Count;
        var grew = after > countBefore;

        if (!grew && !(testOnly && prepareSelectedSlot))
        {
            return;
        }

        AddInventory(new InventoryRecord
        {
            Kind = "addsubitem",
            Scope = IsLocalBag(container) ? ScopeLocal : ScopeShared,
            Source = operation.Source,
            Container = container,
            Slot = selectedSlot?.Guid ?? 0,
            Index = selectedSlot == null ? -1 : container.InventorySlots.IndexOf(selectedSlot),
            Before = countBefore,
            After = after,
            CounterBefore = operation.CounterBefore,
            Note = $"testOnly={testOnly} prepareSelectedSlot={prepareSelectedSlot} freeSlot={!grew} " +
                   $"stacked={stacked} result={result}",
            Stack = ShortStack()
        });
    }

    // Whether a bag's changes belong to this computer alone: a bag without an ID. Its slots never get IDs
    // (RulesetContainer.ReserveSlots and AddSubItem register a new slot only when the bag's own ID isn't 0), so its
    // size can't move the counter, and such bags exist per computer: the ground display of the inventory screen is one
    // (CharacterInspectionScreen and ContainerPanel.ItemCreated fill it through RegisterExistingItem, which calls
    // AddSubItem), built and grown only where that screen is open. Marked shared, its records would show as a
    // difference between computers that isn't one.
    private static bool IsLocalBag(RulesetContainer container)
    {
        return container.Guid == 0;
    }

    // A new slot got an ID (from AfterRegister). Its bag is the one being fitted or added to; a slot registered outside
    // both has no known bag and is recorded with only its ID and stack.
    private static void SlotCreated(RulesetInventorySlot slot, ulong counterBefore)
    {
        var operation = InventoryOperations.Count > 0 ? InventoryOperations[InventoryOperations.Count - 1] : null;

        if (operation != null)
        {
            if (operation.FirstSlot == 0)
            {
                operation.FirstSlot = slot.Guid;
            }

            operation.LastSlot = slot.Guid;

            // A new bag makes its first slots in its constructor: with many bags on a map (every chest) their slot
            // records alone would fill the ring. The bag's resize record carries the IDs instead.
            if (operation.Source == InventorySlotsContext.SourceConstructor)
            {
                return;
            }
        }

        var container = operation?.Container;

        AddInventory(new InventoryRecord
        {
            Kind = "slot",
            Scope = ScopeShared,
            Source = operation?.Source ?? "unknown",
            Container = container,
            Slot = slot.Guid,
            // both game methods register the slot first and then add it at the end of the bag
            Index = container?.InventorySlots.Count ?? -1,
            CounterBefore = counterBefore,
            Stack = ShortStack()
        });
    }

    // Ends the innermost operation on this bag, with anything left above it (an inner one whose end didn't run).
    private static InventoryOperation PopOperation(RulesetContainer container)
    {
        var index = InventoryOperations.FindLastIndex(x => x.Container == container);

        if (index < 0)
        {
            return null;
        }

        var operation = InventoryOperations[index];

        InventoryOperations.RemoveRange(index, InventoryOperations.Count - index);

        return operation;
    }

    private static void AddInventory(InventoryRecord record)
    {
        if (!Active)
        {
            return;
        }

        try
        {
            var container = record.Container;

            record.Tick = Tick;
            record.Frame = Time.frameCount;
            record.CounterAfter = Counter;
            record.Actor = PhotonNetwork.LocalPlayer?.ActorNumber ?? 0;
            record.ContainerId = container?.Guid ?? 0;
            record.ContainerName = container?.Name;
            record.Owner = container == null ? null : OwnerOf(container);
            record.Container = null;

            lock (Lock)
            {
                // Records that aren't compared (local and no-op ones) repeat a lot: a screen refreshing, the game
                // fitting a bag that already fits. The same one again only counts up, so a busy screen can't push the
                // shared records out of the ring.
                if (record.Scope != ScopeShared && _inventorySequence > 0)
                {
                    var last = InventoryRing[(_inventorySequence - 1) % InventoryRingSize];

                    if (last != null && last.SameAs(record))
                    {
                        last.Repeats++;

                        return;
                    }
                }

                record.Sequence = _inventorySequence;
                InventoryRing[_inventorySequence % InventoryRingSize] = record;
                _inventorySequence++;
            }
        }
        catch (Exception e)
        {
            // a diagnostic never interrupts the game
            Main.Error($"[ObjectIds] inventory record failed: {e.Message}");
        }
    }

    // Whose bag it is: the party member (or guest) whose personal container this is. A bag doesn't know its owner, so the
    // party is searched; chests, merchants' and other bags have none.
    private static string OwnerOf(RulesetContainer container)
    {
        var characters = ServiceRepository.GetService<IGameLocationCharacterService>();

        if (characters == null)
        {
            return null;
        }

        foreach (var character in characters.PartyCharacters.Concat(characters.GuestCharacters))
        {
            if (character.RulesetCharacter is RulesetCharacterHero hero &&
                hero.CharacterInventory?.PersonalContainer == container)
            {
                return hero.Name;
            }
        }

        return null;
    }

    #endregion

    #region Writing

    // every frame (Driver): a window ends WindowSeconds after the last map unload or load
    private static void CloseWindowIfDue()
    {
        if (!InWindow || Time.realtimeSinceStartup < _windowEnd)
        {
            return;
        }

        long from;
        string reason;

        lock (Lock)
        {
            from = _windowStartSequence;
            reason = _windowReason;
            _windowStartSequence = -1;
        }

        Write($"window-{reason}", from);
    }

    // a desync the mod detected (the entity counter check, or a state desync): the whole ring, at most once a minute
    internal static void DesyncDetected(string what, ulong tick)
    {
        if (!Active || Time.realtimeSinceStartup - _lastDesyncDump < 60f)
        {
            return;
        }

        _lastDesyncDump = Time.realtimeSinceStartup;
        Write($"{what}-tick{tick}", 0);
    }

    private static void Write(string label, long fromSequence)
    {
        if (_filesWritten >= MaxFilesPerLaunch)
        {
            return;
        }

        try
        {
            List<Record> records;
            List<InventoryRecord> inventory;
            long dropped;
            long inventoryDropped;

            lock (Lock)
            {
                var first = Math.Max(fromSequence, _sequence - RingSize);

                dropped = first - fromSequence;
                records = [];

                for (var s = first; s < _sequence; s++)
                {
                    records.Add(Ring[s % RingSize]);
                }

                // The inventory ring is written whole every time, whatever the window: a bag's history matters from the
                // last load on, and the comparison lines files up by the loads ("epoch" records) in them.
                inventoryDropped = Math.Max(0, _inventorySequence - InventoryRingSize);
                inventory = [];

                for (var s = inventoryDropped; s < _inventorySequence; s++)
                {
                    inventory.Add(InventoryRing[s % InventoryRingSize]);
                }
            }

            var role = PhotonNetwork.IsMasterClient ? "host" : "client";
            var folder = Path.Combine(Application.persistentDataPath, "FinishingBusinessDiagnostics");
            var file = Path.Combine(folder,
                $"objectids-{LaunchStamp}-{_filesWritten + 1:00}-p{PhotonNetwork.LocalPlayer?.ActorNumber ?? 0}-{role}" +
                $"-{Sanitize(label)}.txt");
            var text = new StringBuilder();

            text.AppendLine($"# Finishing Business object-ID diagnostics: {label}");
            // not Gui.GameLocation?.: that skips Unity's destroyed-object check
            var location = Gui.GameLocation;
            var locationName = location ? location.LocationDefinition?.Name : null;

            text.AppendLine($"# player={PhotonNetwork.LocalPlayer?.NickName} actor=" +
                            $"{PhotonNetwork.LocalPlayer?.ActorNumber ?? 0} role={role} " +
                            $"location={locationName} counter={Counter} tick={Tick}");
            text.AppendLine($"# saveHandlerPatch={_saveHandlerPatch} lightingUnchanged={_lightingUnchanged} " +
                            $"lightingPreviewSkipped={_lightingPreviewSkipped} " +
                            $"effectsWorkedOut={_effectsWorkedOut} effectsStale={_effectsStale} " +
                            $"effectChecksFailed={_effectChecksFailed}");
            text.AppendLine($"# records={records.Count} dropped={Math.Max(0, dropped)} " +
                            "(dropped > 0: the window outgrew the ring; the first records are missing)");
            text.AppendLine("# seq\ttick\tframe\tkind\tcounterBefore\tcounterAfter\tguid\ttype\tname\tnote\tstack");

            foreach (var r in records.Where(x => x != null))
            {
                text.Append(r.Sequence).Append('\t').Append(r.Tick).Append('\t').Append(r.Frame).Append('\t')
                    .Append(r.Kind).Append('\t').Append(r.CounterBefore).Append('\t').Append(r.CounterAfter)
                    .Append('\t').Append(r.Guid).Append('\t').Append(r.Type).Append('\t').Append(r.Name).Append('\t')
                    .Append(r.Note).Append('\t').Append(r.Stack).AppendLine();
            }

            // The inventory section. Its lines start with "inv" so a reader can tell them from the records above.
            text.AppendLine($"# inventory records={inventory.Count} dropped={inventoryDropped} " +
                            "(the ring's own count; dropped > 0: its first records are missing)");
            text.AppendLine("# inv\tseq\ttick\tframe\tkind\tscope\tsource\tcontainer\tcontainerName\towner\tslot" +
                            "\tindex\tbefore\tlastFilled\tminimum\ttarget\tafter\tcounterBefore\tcounterAfter" +
                            "\tactor\trepeats\tnote\tstack");

            foreach (var r in inventory.Where(x => x != null))
            {
                text.Append("inv\t").Append(r.Sequence).Append('\t').Append(r.Tick).Append('\t').Append(r.Frame)
                    .Append('\t').Append(r.Kind).Append('\t').Append(r.Scope).Append('\t').Append(r.Source)
                    .Append('\t').Append(r.ContainerId).Append('\t').Append(r.ContainerName).Append('\t')
                    .Append(r.Owner).Append('\t').Append(r.Slot).Append('\t').Append(r.Index).Append('\t')
                    .Append(r.Before).Append('\t').Append(r.LastFilled).Append('\t').Append(r.Minimum).Append('\t')
                    .Append(r.Target).Append('\t').Append(r.After).Append('\t').Append(r.CounterBefore).Append('\t')
                    .Append(r.CounterAfter).Append('\t').Append(r.Actor).Append('\t').Append(r.Repeats).Append('\t')
                    .Append(r.Note).Append('\t').Append(r.Stack).AppendLine();
            }

            Directory.CreateDirectory(folder);
            // Include the preceding departure even when this file covers only the return.
            GadgetFlowDiagnostics.AppendTo(text);
            File.WriteAllText(file, text.ToString());
            _filesWritten++;
            Main.Info($"[ObjectIds] {records.Count} records and {inventory.Count} inventory records ({label}) " +
                      $"written to {file}");
        }
        catch (Exception e)
        {
            Main.Error($"[ObjectIds] couldn't write the records: {e.Message}");
        }
    }

    private static string Sanitize(string label)
    {
        return new string(label.Select(c => char.IsLetterOrDigit(c) || c == '-' ? c : '-').ToArray());
    }

    #endregion

    // checks once a frame whether the window is over (kept across scene loads)
    private sealed class Driver : MonoBehaviour
    {
        private void Update()
        {
            CloseWindowIfDue();
        }
    }

    // A fit or an AddSubItem call in progress, and the IDs of the slots registered during it.
    private sealed class InventoryOperation
    {
        internal RulesetContainer Container;
        internal ulong CounterBefore;
        internal ulong FirstSlot;
        internal ulong LastSlot;
        internal string Source;
    }

    private sealed class InventoryRecord
    {
        internal int Actor;
        internal int After;
        internal int Before;

        // only until the record is added: the ring keeps the bag's ID and name, never the bag
        internal RulesetContainer Container;
        internal ulong ContainerId;
        internal string ContainerName;
        internal ulong CounterAfter;
        internal ulong CounterBefore;
        internal int Frame;
        internal int Index = -1;
        internal string Kind;
        internal int LastFilled = -1;
        internal int Minimum;
        internal string Note;
        internal string Owner;
        internal int Repeats = 1;
        internal string Scope;
        internal long Sequence;
        internal ulong Slot;
        internal string Source;
        internal string Stack;
        internal int Target;
        internal long Tick;

        // the same thing happening again, for counting repeats of records that aren't compared
        internal bool SameAs(InventoryRecord other)
        {
            return Kind == other.Kind && Scope == other.Scope && Source == other.Source &&
                   ContainerId == other.ContainerId && Before == other.Before && LastFilled == other.LastFilled &&
                   Target == other.Target && After == other.After && Note == other.Note;
        }
    }

    private sealed class Record
    {
        internal ulong CounterAfter;
        internal ulong CounterBefore;
        internal int Frame;
        internal ulong Guid;
        internal string Kind;
        internal string Name;
        internal string Note;
        internal long Sequence;
        internal string Stack;
        internal long Tick;
        internal string Type;
    }
}
