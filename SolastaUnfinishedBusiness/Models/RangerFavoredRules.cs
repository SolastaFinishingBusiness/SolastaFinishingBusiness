using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace SolastaUnfinishedBusiness.Models;

// The rules that keep a Ranger's favored enemy and favored terrain grants in line with the 2024 Favored Enemy option
// (issue #261), written without game types so Tests/RangerFavoredRulesChecks can run them headless. The game side
// (RangerFavoredUpdate) reads a hero into a RangerFavoredState, asks these rules what to do and carries it out.
//
// A Ranger has its own favored choices at fixed Ranger levels: favored enemy at 1, 6 and 14, favored terrain at 1, 6
// and 10 (RangerFavoredChoiceSchedule). Each choice is one effect, named by the definition that gives it (an
// AdditionalDamage for an enemy family, a TerrainTypeAffinity for a terrain). The same effect can be held in two forms:
// - the game's form: the effect itself in the Ranger class tag of its level (e.g. 03ClassRanger6), as the game's
//   choice feature set adds it;
// - the picker form (level-up features selection on): the mod's pool feature in that tag, and the invocation that
//   grants the effect in the hero's flat list of trained invocations.
// Under the 2024 option the Ranger has none of these, but the 2024 feature set in its Ranger 1 tag and a usable
// Hunter's Mark power.
//
// The record (RangerFavoredRecord) remembers each choice by slot, so switching the option back and forth asks for a
// choice only once, and which picker effects belong to the Expand the Hunt feat, whose picks are trained invocations
// too and never belong to the Ranger's slots. Grants other than the Ranger's own (the feat's, Oath of Hatred's
// Elevated Hate, unrelated features) are never compared or touched.
internal enum FavoredKind
{
    Enemy,
    Terrain
}

// The rules in force at a long rest: what a Ranger should hold.
internal readonly struct FavoredRules(bool use2024, bool picker, bool humanoid)
{
    internal readonly bool Use2024 = use2024;
    internal readonly bool Picker = picker;
    internal readonly bool Humanoid = humanoid;
}

// One of the Ranger's six choices: a kind and its index in that kind's level list.
internal readonly struct FavoredSlot(FavoredKind kind, int index) : IEquatable<FavoredSlot>
{
    internal readonly FavoredKind Kind = kind;
    internal readonly int Index = index;

    internal int Level => RangerFavoredRules.Levels(Kind)[Index];

    // stable short name used in saves and answers: E0..E2, T0..T2
    internal string Key => (Kind == FavoredKind.Enemy ? "E" : "T") + Index;

    internal static bool TryParse(string key, out FavoredSlot slot)
    {
        slot = default;

        if (key is not { Length: 2 } || (key[0] != 'E' && key[0] != 'T') || key[1] < '0' || key[1] > '2')
        {
            return false;
        }

        slot = new FavoredSlot(key[0] == 'E' ? FavoredKind.Enemy : FavoredKind.Terrain, key[1] - '0');

        return true;
    }

    public bool Equals(FavoredSlot other)
    {
        return Kind == other.Kind && Index == other.Index;
    }

    public override bool Equals(object obj)
    {
        return obj is FavoredSlot other && Equals(other);
    }

    public override int GetHashCode()
    {
        return ((int)Kind * 4) + Index;
    }
}

// Two different effects held for one slot: a Ranger made before 1.21.0 got the game's choice and the mod's pool at
// the same level, so it may hold two choices for one level. The player picks that level again.
internal readonly struct FavoredDouble(FavoredSlot slot, string first, string second)
{
    internal readonly FavoredSlot Slot = slot;
    internal readonly string First = first;
    internal readonly string Second = second;
}

// What the game side knows of a hero, read just before a decision. Levels are Ranger class levels.
internal sealed class RangerFavoredState
{
    // effects in the game's form, by the level of the Ranger tag holding them
    internal readonly List<(int Level, FavoredKind Kind, string Effect)> Members = [];

    // the mod's pool features in Ranger tags
    internal readonly List<(int Level, FavoredKind Kind)> PoolMarkers = [];

    // the levels of the Ranger tags holding the 2024 feature set (normally only 1)
    internal readonly List<int> Set2024Levels = [];

    // members of the 2024 set held on their own in a Ranger tag, by name
    internal readonly List<(int Level, string Name)> Loose2024 = [];

    // effects of the trained invocations of the two Ranger pools (the Ranger's and Expand the Hunt's alike)
    internal readonly List<(FavoredKind Kind, string Effect)> PoolEffects = [];

    // the Level Down history of the hero's level-ups, oldest first; null when the hero has none
    internal List<FavoredHistoryStep> History;

    internal bool HasFeat;
    internal bool HasPower;
    internal int RangerLevel;
}

// What one recorded level-up changed that matters here.
internal sealed class FavoredHistoryStep
{
    internal readonly List<(FavoredKind Kind, string Effect)> EffectsAdded = [];
    internal bool FeatAdded;
    internal bool FeatRemoved;

    // the Ranger level the level-up gave, or 0 when it gave a level in another class
    internal int RangerLevel;
}

internal sealed class RangerFavoredRecord
{
    private const string Version = "1";

    // longest saved text read back: a record is far shorter, so anything longer isn't one
    internal const int MaxSavedLength = 4096;

    // the remembered effect of each slot by kind and index, "" when none was chosen
    internal readonly string[] Enemy = ["", "", ""];
    internal readonly string[] Terrain = ["", "", ""];

    // effects that Expand the Hunt owns
    internal readonly List<string> FeatEffects = [];

    // questions still to be answered before the record can be trusted
    internal readonly List<FavoredDouble> Doubles = [];
    internal bool AskFeat;
    internal bool Unclear;

    // the result of the last evaluation: a choice is due (or a question open), and nothing was changed for it
    internal bool Due;

    // raised on every change, so an answer made against an older record is refused
    internal int Revision;

    internal bool HasQuestions => AskFeat || Unclear || Doubles.Count > 0;

    internal string[] Slots(FavoredKind kind)
    {
        return kind == FavoredKind.Enemy ? Enemy : Terrain;
    }

    internal string Get(FavoredSlot slot)
    {
        return Slots(slot.Kind)[slot.Index];
    }

    internal void Set(FavoredSlot slot, string effect)
    {
        Slots(slot.Kind)[slot.Index] = effect ?? string.Empty;
    }

    internal void ClearQuestions()
    {
        Doubles.Clear();
        AskFeat = false;
        Unclear = false;
    }

    #region Saved text

    // One line of text, written as the hero's last element: "1;E=a,b,c;T=a,b,c;F=x,y;D=E1:a:b,T0:c:d;Q=fu;U=1;R=7".
    // Definition names hold none of the separators. Unknown fields are ignored, so a later version can add some.
    internal string ToText()
    {
        var text = new StringBuilder(Version);

        text.Append(";E=").Append(string.Join(",", Enemy));
        text.Append(";T=").Append(string.Join(",", Terrain));
        text.Append(";F=").Append(string.Join(",", FeatEffects));
        text.Append(";D=").Append(string.Join(",",
            Doubles.Select(x => $"{x.Slot.Key}:{x.First}:{x.Second}")));
        text.Append(";Q=").Append(AskFeat ? "f" : string.Empty).Append(Unclear ? "u" : string.Empty);
        text.Append(";U=").Append(Due ? "1" : "0");
        text.Append(";R=").Append(Revision);

        return text.ToString();
    }

    // null for empty, overlong or unreadable text: the hero is then treated as never processed
    internal static RangerFavoredRecord FromText(string text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > MaxSavedLength)
        {
            return null;
        }

        var fields = text.Split(';');

        if (fields[0] != Version)
        {
            return null;
        }

        var record = new RangerFavoredRecord();

        foreach (var field in fields.Skip(1))
        {
            var equals = field.IndexOf('=');

            if (equals < 1)
            {
                return null;
            }

            var name = field.Substring(0, equals);
            var value = field.Substring(equals + 1);

            switch (name)
            {
                case "E" when !ReadSlots(value, record.Enemy):
                case "T" when !ReadSlots(value, record.Terrain):
                    return null;
                case "F":
                    record.FeatEffects.AddRange(value.Split(',').Where(x => x.Length > 0));
                    break;
                case "D":
                    foreach (var entry in value.Split(',').Where(x => x.Length > 0))
                    {
                        var parts = entry.Split(':');

                        if (parts.Length != 3 || !FavoredSlot.TryParse(parts[0], out var slot))
                        {
                            return null;
                        }

                        record.Doubles.Add(new FavoredDouble(slot, parts[1], parts[2]));
                    }

                    break;
                case "Q":
                    record.AskFeat = value.Contains('f');
                    record.Unclear = value.Contains('u');
                    break;
                case "U":
                    record.Due = value == "1";
                    break;
                case "R" when !int.TryParse(value, out record.Revision):
                    return null;
            }
        }

        return record;
    }

    private static bool ReadSlots(string value, string[] slots)
    {
        var parts = value.Split(',');

        if (parts.Length != slots.Length)
        {
            return false;
        }

        Array.Copy(parts, slots, slots.Length);

        return true;
    }

    #endregion
}

// One grant the Ranger's own favored choices can consist of. Compared as whole values: two equal grants in the
// list mean the hero holds the same thing twice.
internal readonly struct FavoredGrant(char form, int level, FavoredKind kind, string name)
    : IEquatable<FavoredGrant>, IComparable<FavoredGrant>
{
    // M: an effect in the game's form; P: a pool feature; S: the 2024 set; X: a loose member of the 2024 set;
    // I: a Ranger-owned trained invocation, by its effect; H: the 2024 Hunter's Mark usable power
    internal readonly char Form = form;
    internal readonly int Level = level;
    internal readonly FavoredKind Kind = kind;
    internal readonly string Name = name ?? string.Empty;

    private string Text => $"{Form}|{Level}|{Kind}|{Name}";

    public bool Equals(FavoredGrant other)
    {
        return Text == other.Text;
    }

    public override bool Equals(object obj)
    {
        return obj is FavoredGrant other && Equals(other);
    }

    public override int GetHashCode()
    {
        return Text.GetHashCode();
    }

    public int CompareTo(FavoredGrant other)
    {
        return string.CompareOrdinal(Text, other.Text);
    }

    public override string ToString()
    {
        return Text;
    }
}

// The decision for one Ranger at a long rest.
internal enum FavoredOutcome
{
    // its grants already match the rules in force
    InLine,

    // its grants are changed during the rest to match, without asking
    Automatic,

    // a choice or question is due; nothing changes until the player finishes Update Hero
    Due
}

// One step of an Update Hero session for a Ranger (RangerFavoredRules.StepPlan): the row it answers, its kind, the
// effects it may take, the one it starts on ("" for none), whether it may be left empty, and the picks of its kind
// held by something with no step, each with its holder: a Ranger slot, or null for Expand the Hunt.
internal sealed class FavoredStepPlan
{
    internal readonly Dictionary<string, FavoredSlot?> Reserved = [];
    internal HashSet<string> Allowed = [];
    internal FavoredKind Kind;
    internal bool MayStayEmpty;
    internal string Row;
    internal string Start = string.Empty;
}

internal static class RangerFavoredRules
{
    internal static readonly int[] EnemyLevels = RangerFavoredChoiceSchedule.FavoredEnemyLevels;
    internal static readonly int[] TerrainLevels = RangerFavoredChoiceSchedule.FavoredTerrainLevels;

    internal static readonly FavoredKind[] Kinds = [FavoredKind.Enemy, FavoredKind.Terrain];

    internal static int[] Levels(FavoredKind kind)
    {
        return kind == FavoredKind.Enemy ? EnemyLevels : TerrainLevels;
    }

    // every slot a Ranger of this level has earned, enemies first
    internal static IEnumerable<FavoredSlot> EarnedSlots(int rangerLevel)
    {
        foreach (var kind in Kinds)
        {
            var levels = Levels(kind);

            for (var i = 0; i < levels.Length; i++)
            {
                if (levels[i] <= rangerLevel)
                {
                    yield return new FavoredSlot(kind, i);
                }
            }
        }
    }

    private static bool TrySlotAt(FavoredKind kind, int level, out FavoredSlot slot)
    {
        var index = Array.IndexOf(Levels(kind), level);

        slot = new FavoredSlot(kind, Math.Max(0, index));

        return index >= 0;
    }

    #region Building the record from an old hero

    // Builds the record of a Ranger that has none, from what it holds and its Level Down history. Nothing is removed
    // here. Every assignment is conclusive or left as a question:
    // - an effect in the game's form belongs to the slot of its tag's level, for certain;
    // - a picker effect belongs to Expand the Hunt when the history shows it added with the feat, and to a Ranger
    //   slot when the history shows it added by the level-up that gave that slot; a slot or the feat left without
    //   history is filled by elimination only when exactly one way remains;
    // - anything else becomes a question: which picks are the feat's (AskFeat), two picks for one level (Doubles),
    //   or picks whose levels or sources can't be worked out (Unclear, with the best guesses pre-filled).
    internal static RangerFavoredRecord BuildRecord(RangerFavoredState state)
    {
        var record = new RangerFavoredRecord();
        var candidates = new Dictionary<FavoredSlot, List<string>>();

        foreach (var slot in EarnedSlots(state.RangerLevel))
        {
            candidates[slot] = [];
        }

        // the game's form is certain; a member at a level that isn't one of its kind's levels can't be placed
        foreach (var (level, kind, effect) in state.Members)
        {
            if (TrySlotAt(kind, level, out var slot) && candidates.TryGetValue(slot, out var list))
            {
                AddDistinct(list, effect);
            }
            else
            {
                record.Unclear = true;
            }
        }

        foreach (var kind in Kinds)
        {
            AssignPickerEffects(state, kind, record, candidates);
        }

        foreach (var pair in candidates)
        {
            switch (pair.Value.Count)
            {
                case 1:
                    record.Set(pair.Key, pair.Value[0]);
                    break;
                case > 1:
                    record.Doubles.Add(new FavoredDouble(pair.Key, pair.Value[0], pair.Value[1]));
                    break;
            }
        }

        return record;
    }

    // Splits one kind's picker effects between Expand the Hunt and the Ranger slots whose tags hold that kind's pool.
    private static void AssignPickerEffects(
        RangerFavoredState state,
        FavoredKind kind,
        RangerFavoredRecord record,
        Dictionary<FavoredSlot, List<string>> candidates)
    {
        var held = state.PoolEffects.Where(x => x.Kind == kind).Select(x => x.Effect).Distinct().ToList();
        var markerSlots = state.PoolMarkers
            .Where(x => x.Kind == kind)
            .Select(x => TrySlotAt(kind, x.Level, out var slot) && candidates.ContainsKey(slot)
                ? slot
                : (FavoredSlot?)null)
            .ToList();

        // a pool feature at a level that isn't one of its kind's levels can't be placed
        if (markerSlots.Any(x => x == null))
        {
            record.Unclear = true;
        }

        var slots = markerSlots.Where(x => x != null).Select(x => x.Value).Distinct().ToList();
        var assigned = new Dictionary<FavoredSlot, string>();
        var featEffects = new List<string>();
        var featKnown = !state.HasFeat;

        // the history settles what it recorded
        foreach (var step in state.History ?? [])
        {
            var added = step.EffectsAdded.Where(x => x.Kind == kind).Select(x => x.Effect).ToList();

            if (step.FeatAdded)
            {
                featKnown = true;
                featEffects.Clear();
                featEffects.AddRange(added.Where(held.Contains));
            }
            else if (step.FeatRemoved)
            {
                featEffects.Clear();
            }
            else if (step.RangerLevel > 0 && TrySlotAt(kind, step.RangerLevel, out var slot) &&
                     slots.Contains(slot) && added.Count == 1 && held.Contains(added[0]))
            {
                assigned[slot] = added[0];
            }
        }

        // with no pool feature in any Ranger tag, every picker effect is the feat's
        if (slots.Count == 0 && state.HasFeat)
        {
            featKnown = true;
            featEffects.Clear();
            featEffects.AddRange(held);
        }

        var left = held.Where(x => !featEffects.Contains(x) && !assigned.ContainsValue(x)).ToList();
        var open = slots.Where(x => !assigned.ContainsKey(x)).ToList();

        if (!featKnown)
        {
            // Expand the Hunt gives one pick of each kind; when the Ranger's slots are all settled, the one effect
            // left is the feat's, and otherwise the player is asked
            if (open.Count == 0 && left.Count == 1)
            {
                featEffects.Add(left[0]);
                left.Clear();
            }
            else if (left.Count > 0)
            {
                record.AskFeat = true;
            }
        }

        if (open.Count == 1 && left.Count == 1)
        {
            assigned[open[0]] = left[0];
            left.Clear();
            open.Clear();
        }
        else if (open.Count > 0 || (left.Count > 0 && !record.AskFeat))
        {
            // levels or sources can't be worked out: the open slots get the remaining picks as guesses, to confirm
            record.Unclear = true;

            foreach (var slot in open)
            {
                if (left.Count == 0)
                {
                    break;
                }

                // the feat's question decides the left-over pick; the guess only pre-fills the window
                assigned[slot] = left[0];
                left.RemoveAt(0);
            }
        }

        foreach (var pair in assigned)
        {
            AddDistinct(candidates[pair.Key], pair.Value);
        }

        foreach (var effect in featEffects)
        {
            AddDistinct(record.FeatEffects, effect);
        }
    }

    private static void AddDistinct(List<string> list, string value)
    {
        if (!string.IsNullOrEmpty(value) && !list.Contains(value))
        {
            list.Add(value);
        }
    }

    #endregion

    #region Target and decision

    // A remembered Ranger choice that is also one of Expand the Hunt's picks (effect names belong to one kind, so the
    // name alone decides). This happens when the feat picks an effect while the Ranger's own choice of it is dormant
    // under 2024: the hero can hold it only once. The Ranger keeps its choice; under 2014 the feat's pick of that kind
    // has to be picked again (FeatRepickKinds), and until then the effect stays the feat's.
    internal static bool IsClaimedByFeat(RangerFavoredRecord record, FavoredSlot slot)
    {
        var effect = record.Get(slot);

        return effect.Length > 0 && record.FeatEffects.Contains(effect);
    }

    // The kinds whose Expand the Hunt pick Update Hero asks for again: under 2014, every kind where an earned Ranger
    // choice is one the feat holds. Under 2024 the Ranger's choices are dormant, so the overlap does no harm and
    // nothing is asked. A kind whose feat pick isn't known yet (AskFeatKinds) has its feat row answer that question
    // instead; the other kind can still need its pick again, as the two kinds are settled apart.
    internal static List<FavoredKind> FeatRepickKinds(
        RangerFavoredState state, RangerFavoredRecord record, FavoredRules rules)
    {
        if (rules.Use2024)
        {
            return [];
        }

        var unknown = AskedFeatKinds(state, record);

        return Kinds
            .Where(kind => !unknown.Contains(kind) &&
                           EarnedSlots(state.RangerLevel).Any(x => x.Kind == kind && IsClaimedByFeat(record, x)))
            .ToList();
    }

    // the kinds whose feat row asks which held pick is the feat's: none unless that question is open
    internal static List<FavoredKind> AskedFeatKinds(RangerFavoredState state, RangerFavoredRecord record)
    {
        return record.AskFeat ? AskFeatKinds(state, record) : [];
    }

    // The Ranger's own favored grants as the hero holds them, sorted. Picker effects owned by Expand the Hunt are left
    // out; the feat's pool features sit in its own tag and are never read.
    internal static List<FavoredGrant> ActualGrants(RangerFavoredState state, RangerFavoredRecord record)
    {
        var grants = new List<FavoredGrant>();

        grants.AddRange(state.Members.Select(x => new FavoredGrant('M', x.Level, x.Kind, x.Effect)));
        grants.AddRange(state.PoolMarkers.Select(x => new FavoredGrant('P', x.Level, x.Kind, string.Empty)));
        grants.AddRange(state.Set2024Levels.Select(x => new FavoredGrant('S', x, FavoredKind.Enemy, string.Empty)));
        grants.AddRange(state.Loose2024.Select(x => new FavoredGrant('X', x.Level, FavoredKind.Enemy, x.Name)));
        grants.AddRange(state.PoolEffects
            .Where(x => !record.FeatEffects.Contains(x.Effect))
            .Select(x => new FavoredGrant('I', 0, x.Kind, x.Effect)));

        if (state.HasPower)
        {
            grants.Add(new FavoredGrant('H', 0, FavoredKind.Enemy, string.Empty));
        }

        grants.Sort();

        return grants;
    }

    // The Ranger's own favored grants the rules in force call for, sorted. Under 2024: the 2024 set once in the Ranger
    // 1 tag and its usable power, whatever the record remembers. Otherwise every remembered choice the Ranger has
    // earned, in the picker's form or the game's; a slot with nothing remembered adds nothing (the caller has made
    // such a Ranger due under 2014 before asking for a target).
    internal static List<FavoredGrant> TargetGrants(int rangerLevel, RangerFavoredRecord record, FavoredRules rules)
    {
        var grants = new List<FavoredGrant>();

        if (rangerLevel <= 0)
        {
            return grants;
        }

        if (rules.Use2024)
        {
            grants.Add(new FavoredGrant('S', 1, FavoredKind.Enemy, string.Empty));
            grants.Add(new FavoredGrant('H', 0, FavoredKind.Enemy, string.Empty));
            grants.Sort();

            return grants;
        }

        foreach (var slot in EarnedSlots(rangerLevel))
        {
            var effect = record.Get(slot);

            if (effect.Length == 0)
            {
                continue;
            }

            if (rules.Picker)
            {
                grants.Add(new FavoredGrant('P', slot.Level, slot.Kind, string.Empty));
                grants.Add(new FavoredGrant('I', 0, slot.Kind, effect));
            }
            else
            {
                grants.Add(new FavoredGrant('M', slot.Level, slot.Kind, effect));
            }
        }

        grants.Sort();

        return grants;
    }

    // One ordered decision: an open question is due; under 2014 a choice earned but not remembered is due; otherwise
    // the hero's own grants are compared with the target and any difference is corrected without asking.
    internal static FavoredOutcome Decide(RangerFavoredState state, RangerFavoredRecord record, FavoredRules rules)
    {
        if (record.HasQuestions)
        {
            return FavoredOutcome.Due;
        }

        if (!rules.Use2024 &&
            EarnedSlots(state.RangerLevel).Any(x => record.Get(x).Length == 0 || IsClaimedByFeat(record, x)))
        {
            return FavoredOutcome.Due;
        }

        return ActualGrants(state, record).SequenceEqual(TargetGrants(state.RangerLevel, record, rules))
            ? FavoredOutcome.InLine
            : FavoredOutcome.Automatic;
    }

    // The changes that turn the actual grants into the target: what to take away and what to add, each once per
    // surplus or missing copy.
    internal static (List<FavoredGrant> Remove, List<FavoredGrant> Add) Plan(
        List<FavoredGrant> actual, List<FavoredGrant> target)
    {
        var remove = new List<FavoredGrant>(actual);
        var add = new List<FavoredGrant>();

        foreach (var grant in target)
        {
            if (!remove.Remove(grant))
            {
                add.Add(grant);
            }
        }

        return (remove, add);
    }

    #endregion

    #region Update Hero answers

    // The rows Update Hero asks for, by key: "FE" and "FT" for Expand the Hunt's picks, then E0..T2 for the Ranger's
    // slots. The feat's rows say which held picks are the feat's (AskFeatKinds), or pick the feat's choice of a kind
    // again where it holds a Ranger choice (FeatRepickKinds); a kind is asked one way or the other, never both. A
    // double asks its slot again; an unclear or feat question asks every earned slot (pre-filled with the guesses);
    // otherwise only the earned slots with nothing remembered.
    internal static List<string> AskedRows(RangerFavoredState state, RangerFavoredRecord record, FavoredRules rules)
    {
        var rows = new List<string>();
        var featKinds = AskedFeatKinds(state, record).Concat(FeatRepickKinds(state, record, rules));

        foreach (var kind in Kinds.Where(featKinds.Contains))
        {
            rows.Add(kind == FavoredKind.Enemy ? "FE" : "FT");
        }

        var all = record.Unclear || record.AskFeat;

        foreach (var slot in EarnedSlots(state.RangerLevel))
        {
            if (all || record.Doubles.Any(x => x.Slot.Equals(slot)) || record.Get(slot).Length == 0)
            {
                rows.Add(slot.Key);
            }
        }

        return rows;
    }

    // The kinds the "which picks are the feat's" question asks about: those whose picker effects the hero holds, and
    // whose feat pick the record doesn't already know. AskFeat is one flag for the hero, but BuildRecord settles each
    // kind on its own: a kind with no Ranger pool feature, for one, has all its picker effects in FeatEffects already.
    internal static List<FavoredKind> AskFeatKinds(RangerFavoredState state, RangerFavoredRecord record)
    {
        return Kinds
            .Where(kind => state.PoolEffects.Any(x => x.Kind == kind) &&
                           !state.PoolEffects.Any(x => x.Kind == kind && record.FeatEffects.Contains(x.Effect)))
            .ToList();
    }

    // The value a row starts with in the window: the remembered pick or guess; nothing for a double (it must be picked
    // again) or for the feat's rows (the player says which pick is the feat's, or picks the feat's choice again).
    internal static string Prefill(RangerFavoredRecord record, string row)
    {
        if (!FavoredSlot.TryParse(row, out var slot) || record.Doubles.Any(x => x.Slot.Equals(slot)))
        {
            return string.Empty;
        }

        return record.Get(slot);
    }

    internal static FavoredKind RowKind(string row)
    {
        return row is "FE" || row.StartsWith("E") ? FavoredKind.Enemy : FavoredKind.Terrain;
    }

    // The effects a row may take: a feat row saying which pick is the feat's, only the picker effects the hero holds
    // of that kind; a feat row picked again, the choices the rules in force offer; a Ranger row, those choices plus
    // whatever that kind the hero already holds or remembers (a Humanoid already chosen stays allowed with Humanoid
    // off).
    internal static HashSet<string> AllowedValues(
        RangerFavoredState state, RangerFavoredRecord record, string row, IEnumerable<string> offered)
    {
        var kind = RowKind(row);

        if (row is "FE" or "FT")
        {
            return AskedFeatKinds(state, record).Contains(kind)
                ? [..state.PoolEffects.Where(x => x.Kind == kind).Select(x => x.Effect)]
                : [..offered];
        }

        var allowed = new HashSet<string>(offered);

        allowed.UnionWith(state.Members.Where(x => x.Kind == kind).Select(x => x.Effect));
        allowed.UnionWith(state.PoolEffects.Where(x => x.Kind == kind).Select(x => x.Effect));
        allowed.UnionWith(record.Slots(kind).Where(x => x.Length > 0));
        allowed.UnionWith(record.Doubles.Where(x => x.Slot.Kind == kind).SelectMany(x => new[] { x.First, x.Second }));

        return allowed;
    }

    // Adds to a step's reserved choices the effects other sources give the hero (other classes' features, its
    // ancestry), each with its source's label. A step's own reservations (the feat's picks, a Ranger choice without a
    // step, a choice kept under D11) come first and are never replaced. An effect the hero already holds as its own
    // Ranger or feat pick (holdsOwn) isn't reserved for another source: the level-up's picker allows that overlap (it
    // checks only the hero's own trained invocations), so a held pick can be confirmed and the feat's question always
    // has its held picks to choose from. This only lets the other source's copy through; the step's own reservation of
    // that effect stays.
    internal static void AddOtherSources(
        Dictionary<string, string> reserved, IEnumerable<KeyValuePair<string, string>> others,
        Func<string, bool> holdsOwn)
    {
        foreach (var pair in others.Where(x => !reserved.ContainsKey(x.Key) && !holdsOwn(x.Key)))
        {
            reserved[pair.Key] = pair.Value;
        }
    }

    // The Update Hero session's steps, one per row AskedRows asks, in the order the session shows them:
    // - first, the feat rows asking which held pick is the feat's (AskedFeatKinds), each starting on a held pick no
    //   Ranger step starts on (see the end);
    // - then the Ranger's own rows by Ranger level, a favored enemy before a favored terrain of the same level, as a
    //   level-up makes them, each starting on its remembered choice or guess, a double on its first choice;
    // - last, the feat rows picking the feat's choice again (FeatRepickKinds), starting empty.
    // Each step offers exactly what its row may take (AllowedValues). Its reserved picks are those of its kind held by
    // something with no step: Expand the Hunt's known picks (a null holder) and the Ranger's remembered choices whose
    // rows aren't asked (their slot), the one the feat gives up included, which stays the Ranger's. A Ranger step
    // whose own remembered choice the feat also holds keeps it on offer: under 2014 the feat picks again in its own
    // step, and under 2024 the choice is dormant and may stay as it is (IsKeptDormant). Picks the session's other
    // steps hold aren't reserved: no two steps of a session share a choice (HeroUpdateDraft). kindOf names an effect's
    // kind, as the record keeps effect names only.
    internal static List<FavoredStepPlan> StepPlan(
        RangerFavoredState state,
        RangerFavoredRecord record,
        FavoredRules rules,
        Func<FavoredKind, IEnumerable<string>> offered,
        Func<string, FavoredKind?> kindOf)
    {
        var rows = AskedRows(state, record, rules);
        var askedFeat = AskedFeatKinds(state, record);
        var repickKinds = FeatRepickKinds(state, record, rules);
        var featRows = rows.Where(x => x is "FE" or "FT").ToList();
        var slotRows = rows
            .Select(x => FavoredSlot.TryParse(x, out var slot) ? slot : (FavoredSlot?)null)
            .Where(x => x != null)
            .Select(x => x.Value)
            .OrderBy(x => x.Level)
            .ThenBy(x => x.Kind)
            .Select(x => x.Key);
        var ordered = featRows.Where(x => askedFeat.Contains(RowKind(x)))
            .Concat(slotRows)
            .Concat(featRows.Where(x => !askedFeat.Contains(RowKind(x))));
        var plans = new List<FavoredStepPlan>();

        foreach (var row in ordered)
        {
            var kind = RowKind(row);
            var isSlot = FavoredSlot.TryParse(row, out var slot);
            var plan = new FavoredStepPlan
            {
                Row = row,
                Kind = kind,
                MayStayEmpty = MayStayEmpty(record, row, rules),
                Allowed = AllowedValues(state, record, row, offered(kind))
            };

            if (isSlot)
            {
                var twice = record.Doubles.FirstOrDefault(x => x.Slot.Equals(slot));

                plan.Start = twice.First ?? record.Get(slot);
            }

            // a choice the feat gives up when it picks again is the Ranger's, held by its slot's step or reserved
            // for its slot below, never the feat's
            var givenUp = repickKinds.Contains(kind)
                ? EarnedSlots(state.RangerLevel).Where(x => x.Kind == kind && IsClaimedByFeat(record, x))
                    .Select(record.Get)
                    .ToList()
                : [];

            foreach (var effect in record.FeatEffects.Where(x => kindOf(x) == kind && !givenUp.Contains(x)))
            {
                if (!isSlot || effect != record.Get(slot))
                {
                    plan.Reserved[effect] = null;
                }
            }

            foreach (var other in EarnedSlots(state.RangerLevel)
                         .Where(x => x.Kind == kind && !rows.Contains(x.Key) && record.Get(x).Length > 0))
            {
                plan.Reserved[record.Get(other)] = other;
            }

            plans.Add(plan);
        }

        // A feat question starts on a held pick that no Ranger step starts on, so it always has a choice to make
        // and Next takes it as it is (D22). Guesses can use up every held pick (two open slots and two held picks
        // with no history), which would leave the question first in the session with every choice greyed by later
        // steps; the last Ranger step of that kind starting on a held pick then gives its guess to the question and
        // starts empty, to be picked again.
        foreach (var question in plans.Where(x => askedFeat.Contains(x.Kind) && x.Row is "FE" or "FT"))
        {
            var held = state.PoolEffects.Where(x => x.Kind == question.Kind).Select(x => x.Effect).Distinct().ToList();
            var ranger = plans.Where(x => x.Kind == question.Kind && x != question && x.Row is not ("FE" or "FT"))
                .ToList();
            var free = held.FirstOrDefault(x => ranger.All(step => step.Start != x));

            if (free != null)
            {
                question.Start = free;

                continue;
            }

            var giver = ranger.LastOrDefault(x => held.Contains(x.Start));

            if (giver != null)
            {
                question.Start = giver.Start;
                giver.Start = string.Empty;
            }
        }

        return plans;
    }

    // Checks a whole answer against the record and the hero, and returns the record it leads to, or null with the
    // reason. Feat rows come first, then every Ranger row; rows not asked keep their remembered value. Every asked row
    // needs a value it may take, and within a kind the Ranger's choices and the feat's pick must all differ. A feat row
    // picked again replaces the feat's pick that was a Ranger choice; that choice stays the Ranger's.
    internal static RangerFavoredRecord ApplyAnswer(
        RangerFavoredState state,
        RangerFavoredRecord record,
        IReadOnlyDictionary<string, string> answer,
        Func<FavoredKind, IEnumerable<string>> offered,
        FavoredRules rules,
        out string reason)
    {
        reason = null;

        var rows = AskedRows(state, record, rules);
        var result = Copy(record);

        if (answer.Keys.Any(x => !rows.Contains(x)))
        {
            reason = "answer has a row that isn't asked";

            return null;
        }

        foreach (var row in rows)
        {
            answer.TryGetValue(row, out var value);

            if (string.IsNullOrEmpty(value))
            {
                if (MayStayEmpty(record, row, rules))
                {
                    continue;
                }

                reason = $"no value for {row}";

                return null;
            }

            if (!AllowedValues(state, record, row, offered(RowKind(row))).Contains(value))
            {
                reason = $"{value} not allowed for {row}";

                return null;
            }
        }

        var featRows = rows.Where(x => x is "FE" or "FT").ToList();
        var askedKinds = AskedFeatKinds(state, record);

        // Each kind's feat row is one of two questions. Which held pick is the feat's: the kind's held picker
        // effects are taken off the feat and the answer put back, so only the kinds asked change and a kind whose
        // feat pick was already known keeps it. The feat's pick made again: the feat's pick that was a Ranger choice
        // is replaced by the answer, and that choice stays the Ranger's.
        foreach (var row in featRows)
        {
            var kind = RowKind(row);

            if (askedKinds.Contains(kind))
            {
                result.FeatEffects.RemoveAll(effect =>
                    state.PoolEffects.Any(x => x.Effect == effect && x.Kind == kind));
            }
            else
            {
                var claimed = EarnedSlots(state.RangerLevel)
                    .Where(x => x.Kind == kind && IsClaimedByFeat(record, x))
                    .Select(record.Get)
                    .ToList();

                result.FeatEffects.RemoveAll(claimed.Contains);
            }

            result.FeatEffects.Add(answer[row]);
        }

        foreach (var row in rows)
        {
            if (!FavoredSlot.TryParse(row, out var slot))
            {
                continue;
            }

            answer.TryGetValue(row, out var value);

            if (!string.IsNullOrEmpty(value))
            {
                result.Set(slot, value);
            }
            else if (!IsClaimedByFeat(record, slot))
            {
                result.Set(slot, string.Empty);
            }
        }

        foreach (var kind in Kinds)
        {
            var slots = EarnedSlots(state.RangerLevel)
                .Where(x => x.Kind == kind && result.Get(x).Length > 0)
                .ToList();
            var ranger = slots.Select(result.Get).ToList();
            // the feat's picks of this kind: those the hero holds, and a new pick from this answer (not trained yet)
            var picked = featRows.Where(x => RowKind(x) == kind).Select(x => answer[x]).ToList();
            var feat = result.FeatEffects
                .Where(x => picked.Contains(x) || state.PoolEffects.Any(held => held.Kind == kind && held.Effect == x))
                .ToList();

            // the Ranger's own choices always differ from each other, and from the feat's picks, except a choice
            // that the feat already held before this answer and that is kept unchanged under 2024 (dormant there;
            // under 2014 it must be replaced)
            var clash = ranger.Count != ranger.Distinct().Count() ||
                        slots.Any(x => feat.Contains(result.Get(x)) && !IsKeptDormant(record, result, x, rules));

            if (clash)
            {
                reason = $"the same {kind} chosen twice";

                return null;
            }
        }

        result.ClearQuestions();
        result.Revision = record.Revision + 1;

        return result;
    }

    // A remembered choice the feat held before the answer, left as it was, while 2024 is in force.
    private static bool IsKeptDormant(
        RangerFavoredRecord before, RangerFavoredRecord after, FavoredSlot slot, FavoredRules rules)
    {
        return rules.Use2024 && IsClaimedByFeat(before, slot) && after.Get(slot) == before.Get(slot);
    }

    // Under 2024 the Ranger's own slots aren't used, so a slot whose pick can't be worked out may be left empty: the
    // player isn't made to invent a legacy choice before getting the 2024 feature. A double must still be picked again
    // and the feat's rows always need an answer, as they decide which trained picks are the feat's.
    internal static bool MayStayEmpty(RangerFavoredRecord record, string row, FavoredRules rules)
    {
        return rules.Use2024 && FavoredSlot.TryParse(row, out var slot) &&
               !record.Doubles.Any(x => x.Slot.Equals(slot));
    }

    internal static RangerFavoredRecord Copy(RangerFavoredRecord record)
    {
        var copy = new RangerFavoredRecord
        {
            AskFeat = record.AskFeat, Unclear = record.Unclear, Due = record.Due, Revision = record.Revision
        };

        Array.Copy(record.Enemy, copy.Enemy, 3);
        Array.Copy(record.Terrain, copy.Terrain, 3);
        copy.FeatEffects.AddRange(record.FeatEffects);
        copy.Doubles.AddRange(record.Doubles);

        return copy;
    }

    // "E0=name,E1=name": the answer as sent in the ordered command
    internal static string AnswerText(IReadOnlyDictionary<string, string> answer)
    {
        return string.Join(",", answer.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key}={x.Value}"));
    }

    internal static Dictionary<string, string> ParseAnswer(string text)
    {
        var answer = new Dictionary<string, string>();

        foreach (var entry in (text ?? string.Empty).Split(',').Where(x => x.Length > 0))
        {
            var equals = entry.IndexOf('=');

            if (equals < 1)
            {
                return null;
            }

            answer[entry.Substring(0, equals)] = entry.Substring(equals + 1);
        }

        return answer;
    }

    #endregion

    #region Level-up and Level Down

    // A finished level-up of a Ranger that already has a record: a scheduled Ranger choice fills its slot (from the
    // game's form in that level's tag, or the one picker effect the level-up added of that kind), and Expand the Hunt
    // gained or lost changes which picker effects the feat owns. Under 2024 no choice is made and the slot stays empty.
    internal static void RecordLevelUp(RangerFavoredState state, RangerFavoredRecord record, FavoredHistoryStep step)
    {
        var claimed = new List<string>();

        if (step.RangerLevel > 0)
        {
            foreach (var kind in Kinds)
            {
                if (!TrySlotAt(kind, step.RangerLevel, out var slot))
                {
                    continue;
                }

                var member = state.Members
                    .FirstOrDefault(x => x.Level == step.RangerLevel && x.Kind == kind).Effect;
                var picked = step.EffectsAdded.Where(x => x.Kind == kind).Select(x => x.Effect).ToList();
                var effect = !string.IsNullOrEmpty(member)
                    ? member
                    : state.PoolMarkers.Any(x => x.Level == step.RangerLevel && x.Kind == kind) && picked.Count > 0
                        ? picked[0]
                        : string.Empty;

                record.Set(slot, effect);
                claimed.Add(effect);
            }
        }

        if (step.FeatRemoved)
        {
            record.FeatEffects.Clear();
        }

        if (step.FeatAdded)
        {
            record.FeatEffects.Clear();
            record.FeatEffects.AddRange(step.EffectsAdded.Select(x => x.Effect).Where(x => !claimed.Contains(x)));
        }

        record.Revision++;
    }

    // Brings the record in line after a level was undone (the level's own grants already reverted): slots above the
    // new Ranger level are forgotten, the feat's ownership goes with the feat, and the picker invocations are fixed so
    // that each remaining picker slot and the feat's picks are trained and a forgotten slot's pick no one else needs
    // isn't. Returns the picker effects to take away and to add; a Ranger with no level left keeps no record (null).
    // kindOf gives an effect's kind from its name: the undone level can have removed a pick the feat still owns (its
    // level-up added it, and the record later gave it to the feat), so the feat's picks can't be read from what is
    // still trained.
    internal static (RangerFavoredRecord Record, List<(FavoredKind, string)> Remove, List<(FavoredKind, string)> Add)
        AfterLevelDown(RangerFavoredState state, RangerFavoredRecord record, Func<string, FavoredKind?> kindOf)
    {
        var forgotten = new List<(FavoredKind, string)>();
        var result = state.RangerLevel <= 0 ? null : Copy(record);

        foreach (var kind in Kinds)
        {
            var levels = Levels(kind);

            for (var i = 0; i < levels.Length; i++)
            {
                if (levels[i] <= state.RangerLevel || record.Slots(kind)[i].Length == 0)
                {
                    continue;
                }

                forgotten.Add((kind, record.Slots(kind)[i]));
                result?.Set(new FavoredSlot(kind, i), string.Empty);
            }
        }

        if (result != null && !state.HasFeat)
        {
            result.FeatEffects.Clear();
        }

        var needed = new List<(FavoredKind, string)>();

        if (result != null)
        {
            foreach (var slot in EarnedSlots(state.RangerLevel))
            {
                if (result.Get(slot).Length > 0 &&
                    state.PoolMarkers.Any(x => x.Level == slot.Level && x.Kind == slot.Kind))
                {
                    needed.Add((slot.Kind, result.Get(slot)));
                }
            }

            // the feat's picks stay trained as long as it is held
            foreach (var effect in result.FeatEffects)
            {
                if (kindOf(effect) is { } kind)
                {
                    needed.Add((kind, effect));
                }
            }
        }

        var remove = forgotten
            .Where(x => state.PoolEffects.Contains(x) && !needed.Contains(x))
            .Distinct()
            .ToList();
        var add = needed.Where(x => !state.PoolEffects.Contains(x)).Distinct().ToList();

        if (result != null)
        {
            result.Revision++;
        }

        return (result, remove, add);
    }

    #endregion
}
