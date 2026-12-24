using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using static SolastaUnfinishedBusiness.Models.LevelUpPreparationRules;

// Checks of the Prepare Spells step's arithmetic (LevelUpPreparationRules), which has no game types. Run with:
//   dotnet run --project Tests/LevelUpPreparationChecks
var count = 0;
void Check(bool value, string name)
{
    if (!value) { throw new Exception(name); }
    count++;
}

// Equipment and bag order must match the inventory after the shared grant.
var bag = new object[] { null, "first", new object(), null, "second" };
var carried = new[] { "equipped", "first", "second" };
Check(IncomingBookIndex(bag, carried, 0) == 1, "a Wizard with a pouch takes the first hole");
Check(IncomingBookIndex(bag, carried, 1) == 2, "the pending pouch takes the first hole before the book");
Check(IncomingBookIndex(new[] { "first", "second" }, carried, 0) == 3, "a full bag grows at its end");
Check(IncomingBookIndex(bag, Array.Empty<string>(), 1) == 0, "first book on an empty spell list");

bool Same(IEnumerable<string> a, params string[] b) => a.SequenceEqual(b);

Check(Same(Equipment([])) && Same(Equipment(["Wizard"])), "no multiclass equipment at creation");
Check(Same(Equipment(["Wizard", "Fighter", "Wizard"])), "returning to Wizard grants nothing");
Check(Same(Equipment(["Wizard", "Fighter"])), "a non-caster receives nothing");
Check(Same(Equipment(["Fighter", "Bard"]), "Flute"), "first Bard");
Check(Same(Equipment(["Fighter", "Druid"]), "DruidicFocus"), "first Druid");
foreach (var holy in new[] { "Cleric", "Paladin" })
{
    Check(Same(Equipment(["Fighter", holy]), "HolySymbolAmulet"), $"first {holy}");
    Check(Same(Equipment([holy, "Fighter", holy == "Cleric" ? "Paladin" : "Cleric"])), "shared symbol");
}

var pouchClasses = new[] { "Ranger", "Sorcerer", "Warlock", "Wizard", "Inventor" };
foreach (var next in pouchClasses)
{
    string[] extra = next == "Wizard" ? ["Spellbook", "ClothesWizard"] : [];
    Check(Same(Equipment(["Fighter", next]), ["ComponentPouch", .. extra]), $"first {next} in order");
    foreach (var prior in pouchClasses)
    {
        Check(Same(Equipment([prior, "Fighter", next]), prior == next ? [] : extra), $"{prior} to {next}");
    }
}

// Which lists get a step, and how many spells they must hold
Check(RequiredCount(5, 6, 5, 30) == 6 && HasStep(5, 6, 5, 30), "a full list whose limit rises by 1 needs 1 more");
Check(RequiredCount(5, 5, 3, 30) == 0 && !HasStep(5, 5, 3, 30), "an unchanged limit gives no step, vacancies or not");
Check(RequiredCount(6, 5, 5, 30) == 0 && !HasStep(6, 5, 5, 30), "a lower limit gives no step");
Check(RequiredCount(5, 6, 3, 30) == 4 && HasStep(5, 6, 3, 30), "earlier vacancies stay optional: only the new slot is required");
Check(RequiredCount(0, 4, 0, 30) == 4 && HasStep(0, 4, 0, 30), "a list the level-up creates needs every slot filled");
Check(RequiredCount(5, 7, 5, 30) == 7, "a limit that rises by 2 (a level and an ability increase) needs 2 more");
Check(RequiredCount(5, 6, 5, 5) == 5 && !HasStep(5, 6, 5, 5), "no step when every available spell is prepared already");
Check(RequiredCount(5, 8, 5, 6) == 6 && HasStep(5, 8, 5, 6), "the requirement stops at the spells there are");
Check(RequiredCount(5, 6, 4, 30) == 5, "a spell that became always prepared frees a slot that stays optional");
Check(RequiredCount(5, 6, 6, 30) == 6 && !HasStep(5, 6, 6, 30), "a list already at its new limit gives no step");
Check(RequiredCount(3, 4, 0, 0) == 0 && !HasStep(3, 4, 0, 0), "nothing to choose gives no step");

// Rebuilding a remembered or received choice
var eligible = new HashSet<string> { "Bless", "Bane", "Aid", "Shield", "Sleep" };
var mandatory = new HashSet<string> { "Bless" };
var dropped = new List<string>();
Check(Same(Rebuild(["Bane", "Aid"], eligible, mandatory, 3, dropped), "Bane", "Aid") && dropped.Count == 0,
    "an available choice is kept in order");
Check(Same(Rebuild(["Bane", "Fly", "Aid"], eligible, mandatory, 3, dropped), "Bane", "Aid") && Same(dropped, "Fly"),
    "a spell no longer available drops out and is reported");
dropped.Clear();
Check(Same(Rebuild(["Bless", "Bane"], eligible, mandatory, 3, dropped), "Bane") && dropped.Count == 0,
    "an always prepared spell takes no slot and isn't reported");
Check(Same(Rebuild(["Bane", "Bane", "Aid"], eligible, mandatory, 3, dropped), "Bane", "Aid") && dropped.Count == 0,
    "a repeat is left out");
Check(Same(Rebuild(["Bane", "Aid", "Shield", "Sleep"], eligible, mandatory, 2, dropped), "Bane", "Aid") &&
      Same(dropped, "Shield", "Sleep"), "a choice past the limit is cut from the end and reported");
Check(Rebuild(null, eligible, mandatory, 2, null).Count == 0, "no choice rebuilds to an empty list");
Check(Rebuild(["Bane"], eligible, mandatory, 0, null).Count == 0, "a limit of 0 keeps nothing");

// Auto
var ranks = new List<IReadOnlyList<string>>
{
    new List<string> { "A1", "B1", "C1", "D1", "E1" },
    new List<string> { "A2", "B2", "C2" },
    new List<string> { "A3", "B3" }
};
var none = new HashSet<string>();
Check(Same(Auto([], 6, [4, 3, 2], ranks, [0, 0, 0], none), "A1", "B1", "C1", "D1", "A2", "B2"),
    "each level takes its best spells up to its slots, lowest level first, until the limit");
Check(Same(Auto([], 9, [4, 3, 2], ranks, [0, 0, 0], none), "A1", "B1", "C1", "D1", "A2", "B2", "C2", "A3", "B3"),
    "a limit equal to the slots fills every level's share");
Check(Same(Auto([], 10, [4, 3, 2], ranks, [0, 0, 0], none),
        "A1", "B1", "C1", "D1", "A2", "B2", "C2", "A3", "B3", "E1"),
    "slots left after the shares take one more spell per level");
Check(Same(Auto(["B1", "A2"], 5, [4, 3, 2], ranks, [1, 1, 0], none), "A1", "C1", "B2"),
    "a chosen spell keeps its place in the order: it uses up one of its level's looks, as in the game's loop");
Check(Same(Auto(["B1"], 4, [2, 1, 0], ranks, [2, 0, 0], new HashSet<string> { "A1" }), "A2", "C1", "B2"),
    "an always prepared spell uses its level's share but no slot of the limit");
Check(Auto(["A1", "B1"], 2, [4, 3, 2], ranks, [2, 0, 0], none).Count == 0, "a full list gets nothing");
Check(Same(Auto([], 5, [1, 1, 1], ranks, [0, 0, 0], none), "A1", "A2", "A3", "B1", "B2"),
    "spell points (one slot per level) spread the choice over the levels");
Check(Same(Auto([], 5, [4, 2], ranks.Take(2).ToList(), [0, 0], none), "A1", "B1", "C1", "D1", "A2"),
    "the same hero with spell slots prefers the levels with more slots");
Check(Same(Auto([], 20, [4, 3, 2], ranks, [0, 0, 0], none),
        "A1", "B1", "C1", "D1", "A2", "B2", "C2", "A3", "B3", "E1"),
    "Auto stops when no spell is left");
Check(Same(Auto([], 3, [0, 0, 0], ranks, [0, 0, 0], none), "A1", "A2", "A3"),
    "a row with no slots still fills level by level");
Check(Auto([], 20, [4, 3], ranks, [0, 0], none).All(x => x.EndsWith("1") || x.EndsWith("2")),
    "only the levels the slot row covers are looked at");
var unavailableFirst = new List<IReadOnlyList<string>>
{
    new List<string> { "X1", "A1", "B1" },
    new List<string> { "A2", "B2" }
};
Check(Same(Auto([], 2, [2, 1], unavailableFirst, [1, 0], new HashSet<string> { "X1" }), "A2", "A1"),
    "an always prepared spell first in the order takes the level's only look, so its level fills in the second pass");
Check(Same(Auto([], 3, [2, 2], ranks.Take(2).ToList(), [1, 0], none), "A1", "A2", "B2"),
    "a prepared spell that isn't a candidate (a domain spell) still takes its level's share");

// The command's text
var lists = new List<KeyValuePair<string, List<string>>>
{
    new("CastSpellCleric", ["Bless", "CureWounds", "Aid"]),
    new("CastSpellWizard", ["Shield"])
};
var text = Encode(lists);
Check(text == "CastSpellCleric=Bless,CureWounds,Aid;CastSpellWizard=Shield", "plain names are written as they are");
Check(TryDecode(text, out var decoded) && decoded.Count == 2 && decoded[0].Key == "CastSpellCleric" &&
      Same(decoded[0].Value, "Bless", "CureWounds", "Aid") && decoded[1].Key == "CastSpellWizard" &&
      Same(decoded[1].Value, "Shield"), "the lists and their spells come back in order");

Check(Encode([]) == "" && TryDecode("", out decoded) && decoded.Count == 0,
    "a level-up with no step is the empty text, which is still a command");
Check(!TryDecode(null, out _), "no text is no command");

var odd = new List<KeyValuePair<string, List<string>>>
{
    new("Cast Spell: A=B;C,D", ["Spell, the first", "x=y;z:w", "Zauber%20ä"]),
    new("Empty", [])
};
text = Encode(odd);
Check(!text.Contains(':') && text.Count(c => c == ';') == 1 && text.Count(c => c == '=') == 2,
    "names can't add separators or the marker's colon");
Check(TryDecode(text, out decoded) && decoded.Count == 2 && decoded[0].Key == odd[0].Key &&
      decoded[0].Value.SequenceEqual(odd[0].Value) && decoded[1].Key == "Empty" && decoded[1].Value.Count == 0,
    "names with separators, spaces and other letters round trip, and so does a list with no spell");
Check((Marker + text).Split([':'], 2)[1] == text, "the marker ends at its own colon");

Check(!TryDecode("NoEquals", out _), "an entry without '=' is refused");
Check(!TryDecode("=Bless", out _), "a list without a name is refused");
Check(!TryDecode("A=Bless;A=Bane", out _), "a list named twice is refused");
Check(!TryDecode("A=Bless,,Bane", out _), "an empty spell name is refused");
Check(!TryDecode("A=Bless;", out _), "a trailing separator is refused");

// A list's limit from its parts, with the game's floor of 1 applied after the sum
Check(Limit(2, -2, 1, true) == 1 && Limit(2, -1, 1, true) == 1,
    "2014 Paladin 4, Charisma 7 to 8: the sum goes from 0 to 1 and the limit stays 1, no new slot");
Check(Limit(2, -1, 1, true) == 1 && Limit(2, 0, 1, true) == 2,
    "the same Paladin from Charisma 9 to 10: the sum passes 1 and the limit rises");
Check(Limit(1, -3, 1, true) == 1 && Limit(1, -1, 1, true) == 1, "a sum still below 1 after the rise stays at 1");
Check(Limit(5, 3, 1, true) == 8 && Limit(5, 4, 1, true) == 9, "an unfloored limit rises with the modifier");
Check(Limit(5, 3, 2, true) == 11 && Limit(5, 4, 2, true) == 13,
    "a feature that adds the modifier again doubles the rise");
Check(Limit(4, -1, 1, false) == 3 && Limit(4, 0, 1, false) == 4 && Limit(0, -2, 1, false) == -2,
    "the 2024 tables are summed without a floor");
Check(Limit(6, 3, 0, false) == 6, "a table limit with no feature adding the modifier ignores it");
Check(!HasStep(Limit(2, -2, 1, true), Limit(2, -1, 1, true), 1, 30),
    "a rise hidden under the floor gives no step");

// Prepared spells that stay without being part of the step hold their slots
Check(StageLimit(7, 1) == 6 && StageLimit(7, 0) == 7 && StageLimit(2, 5) == 0, "the step's own limit");
Check(RequiredCount(6, 7, 5, 30, 1) == 6 && HasStep(6, 7, 5, 30, 1),
    "a full list with one spell kept aside still needs exactly its one new slot filled");
Check(Auto(["A1", "B1", "C1", "D1", "E1"], StageLimit(7, 1), [4, 3, 2], ranks, [5, 0, 0], none).Count == 1,
    "Auto adds one spell there, not the two the whole limit would allow");
Check(Auto(["A1", "B1", "C1", "D1", "E1"], 7, [4, 3, 2], ranks, [5, 0, 0], none).Count == 2,
    "(the whole limit would have promised two, one more than can be kept)");
Check(Same(Auto([], StageLimit(4, 1), [2, 2], ranks.Take(2).ToList(), [1, 0], none), "A1", "A2", "B2"),
    "a level-1 spell kept aside fills one of that level's two slots, so Auto takes level 2 before a second level 1");
Check(Same(Auto([], StageLimit(4, 1), [2, 2], ranks.Take(2).ToList(), [0, 0], none), "A1", "B1", "A2"),
    "(without counting it, Auto would take a second level-1 spell)");
Check(RequiredCount(6, 7, 4, 30, 1) == 5, "an earlier vacancy stays optional beside a spell kept aside");
Check(RequiredCount(6, 8, 5, 30, 1) == 7 && RequiredCount(6, 8, 5, 30, 3) == 5 && !HasStep(6, 8, 5, 30, 3),
    "the requirement stops at the room left, and no room for a new spell gives no step");
Check(RequiredCount(6, 6, 5, 30, 1) == 0, "an unchanged limit still gives no step");
Check(RequiredCount(1, 3, 0, 30, 4) == 0 && !HasStep(1, 3, 0, 30, 4), "more kept aside than the limit leaves no step");
Check(RequiredCount(5, 6, 5, 30, 0) == RequiredCount(5, 6, 5, 30), "nothing kept aside changes nothing");

// Which pending spells the carried spellbooks take (name and spell level; books as owner rank and pages left)
List<KeyValuePair<int, int>> Books(params (int rank, int pages)[] books) =>
    books.Select(x => new KeyValuePair<int, int>(x.rank, x.pages)).ToList();
List<KeyValuePair<string, int>> Picks(params (string name, int level)[] picks) =>
    picks.Select(x => new KeyValuePair<string, int>(x.name, x.level)).ToList();

Check(Same(Scribed(Books((0, 10)), Picks(("Fly", 3), ("Haste", 3)), true), "Fly", "Haste"),
    "a book with room takes every pick");
Check(Same(Scribed(Books((0, 5)), Picks(("Fly", 3), ("Haste", 3)), true), "Fly"),
    "the second pick doesn't fit once the first took its pages");
Check(Same(Scribed(Books((0, 6)), Picks(("Fly", 3), ("Haste", 3), ("Blur", 2)), true), "Fly", "Haste"),
    "a school pool's pick after the class pool finds the book full");
Check(Same(Scribed(Books((0, 4)), Picks(("Fly", 3), ("Haste", 3), ("Sleep", 1)), true), "Fly", "Sleep"),
    "a later, smaller spell still fits where a bigger one didn't");
Check(Same(Scribed(Books((0, 2), (2, 10)), Picks(("Fly", 3), ("Sleep", 1)), true), "Fly", "Sleep"),
    "a spell the first book can't take goes to the next");
Check(Same(Scribed(Books((2, 3), (0, 3)), Picks(("Fly", 3), ("Haste", 3), ("Slow", 3)), true), "Fly", "Haste"),
    "two books are filled one after the other, whatever order they are listed in");
Check(Same(Scribed(Books((0, 8), (0, 3)), Picks(("Fly", 3), ("Sleep", 1), ("Wall", 5), ("Slow", 3)), true),
        "Fly", "Sleep", "Wall"),
    "the book with fewer pages left is filled first, and the last pick finds neither book with room");
Check(Same(Scribed(Books((1, 3), (0, 9)), Picks(("Fly", 3), ("Wall", 5), ("Sleep", 1), ("Slow", 3)), true),
        "Fly", "Wall", "Sleep", "Slow"),
    "the caster's own book comes before another owner's, even with more pages left");
Check(Scribed(Books(), Picks(("Fly", 3)), true).Count == 0 && Scribed(Books(), Picks(("Fly", 3)), false).Count == 0,
    "no spellbook scribes nothing, pages counted or not");
Check(Same(Scribed(Books((0, 0)), Picks(("Fly", 3), ("Haste", 3)), false), "Fly", "Haste"),
    "with the pages setting off a full book takes everything");
Check(Scribed(Books((0, 2)), Picks(("Fly", 3), ("Haste", 3)), true).Count == 0, "no room at all scribes nothing");
var chosen = new List<int>();
Scribed(Books((2, 3), (0, 3)), Picks(("Fly", 3), ("Haste", 3), ("Slow", 3)), true, chosen);
Check(chosen.SequenceEqual([1, 0, -1]), "each pick names the listed book that takes it, or -1");
chosen.Clear();
Scribed(Books((0, 8), (0, 3)), Picks(("Fly", 3), ("Sleep", 1), ("Wall", 5), ("Slow", 3)), true, chosen);
Check(chosen.SequenceEqual([1, 0, 0, -1]), "a book filled up is no longer named");

// The spells sent for a list, and what every computer makes of them
Check(Same(Payload(["Dlc"], ["Bane", "Aid"]), "Dlc", "Bane", "Aid"), "hidden prepared spells are named first");
Check(Same(Payload([], ["Bane", "Aid"]), "Bane", "Aid"), "nothing hidden sends the selection as it is");
Check(Same(Payload(["Dlc", "Dlc"], ["Dlc", "Bane"]), "Dlc", "Bane"), "no spell is named twice");
var withDlc = new HashSet<string> { "Bless", "Bane", "Aid", "Shield", "Sleep", "Dlc" };
dropped.Clear();
Check(Same(Rebuild(Payload(["Dlc"], ["Bane", "Aid"]), withDlc, mandatory, 3, dropped), "Dlc", "Bane", "Aid") &&
      dropped.Count == 0, "a computer applying the choice keeps the hidden spell prepared");
Check(Same(Rebuild(["Bane", "Aid"], withDlc, mandatory, 3, dropped), "Bane", "Aid"),
    "(a choice that left it out would have unprepared it)");
Check(Same(Rebuild(Payload(["Dlc"], ["Bane", "Aid", "Shield"]), withDlc, mandatory, 3, dropped), "Dlc", "Bane", "Aid") &&
      Same(dropped, "Shield"), "a cut for the limit takes the selection's end, never the hidden spell");
text = Encode([new("CastSpellCleric", Payload(["Dlc"], ["Bane"]))]);
Check(TryDecode(text, out decoded) && Same(decoded[0].Value, "Dlc", "Bane"), "the hidden spell travels in the command");

// A command whose hero wasn't found yet, held by hero id for the finalization
var held = new HeldChoices();
List<KeyValuePair<string, List<string>>> first = [new("CastSpellCleric", ["Bane"])];
List<KeyValuePair<string, List<string>>> second = [new("CastSpellCleric", ["Aid"])];
Check(!held.TryTake(7, out _), "nothing is held for a hero without a command");
held.Hold(7, first);
Check(!held.TryTake(8, out _) && held.Count == 1, "another hero's finalization doesn't take it");
Check(held.TryTake(7, out var taken) && ReferenceEquals(taken, first), "the hero's finalization gets the choices");
Check(!held.TryTake(7, out _) && held.Count == 0, "a held command acts once");
held.Hold(7, first);
held.Hold(7, second);
Check(held.Count == 1 && held.TryTake(7, out taken) && ReferenceEquals(taken, second),
    "a later command for the hero replaces the held one");
held.Hold(7, first);
held.Hold(8, second);
held.Drop(7);
Check(!held.TryTake(7, out _) && held.Count == 1, "an aborted or restarted level-up drops only its hero's command");
held.Clear();
Check(held.Count == 0 && !held.TryTake(8, out _), "the end of the session drops them all");

// A held command ends with its hero's finalize command, however that command ends
static IEnumerator Steps(int count, bool fail)
{
    for (var i = 0; i < count; i++)
    {
        yield return i;
    }

    if (fail)
    {
        throw new InvalidOperationException("finalization failed");
    }
}

held.Hold(7, first);
held.Hold(8, second);

var bound = held.UntilDone(7, Steps(2, false));
var values = new List<object>();

Check(held.Count == 2, "binding alone drops nothing");

while (bound.MoveNext())
{
    values.Add(bound.Current);
    Check(held.Count == 2, "the command is still held while the finalization runs");
}

Check(values.Count == 2 && (int)values[0] == 0 && (int)values[1] == 1, "the finalization's steps pass through unchanged");
Check(!held.TryTake(7, out _) && held.Count == 1, "a finished finalization drops its hero's held command only");

held.Hold(7, first);
bound = held.UntilDone(7, Steps(0, true));

var threw = false;

try
{
    bound.MoveNext();
}
catch (InvalidOperationException)
{
    threw = true;
}

Check(threw && !held.TryTake(7, out _), "a failed finalization passes its error on and drops the held command");

held.Hold(7, first);
bound = held.UntilDone(7, Steps(3, false));
bound.MoveNext();
((IDisposable)bound).Dispose();
Check(!held.TryTake(7, out _), "a finalization given up part-way drops the held command");

held.Hold(7, first);
bound = held.UntilDone(7, Steps(1, false));
held.Clear();
Check(held.Count == 0, "a network reset drops a command whose finalization never ran a step");
while (bound.MoveNext()) { }
held.Hold(7, second);
Check(held.TryTake(7, out taken) && ReferenceEquals(taken, second), "a later command for the same hero is held afresh");

Console.WriteLine($"LevelUpPreparationChecks: {count} checks passed");
