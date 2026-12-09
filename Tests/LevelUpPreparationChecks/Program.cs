using System;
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

bool Same(IEnumerable<string> a, params string[] b) => a.SequenceEqual(b);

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
Check(Same(Auto([], 6, [4, 3, 2], ranks, none), "A1", "B1", "C1", "D1", "A2", "B2"),
    "each level takes its best spells up to its slots, lowest level first, until the limit");
Check(Same(Auto([], 9, [4, 3, 2], ranks, none), "A1", "B1", "C1", "D1", "A2", "B2", "C2", "A3", "B3"),
    "a limit equal to the slots fills every level's share");
Check(Same(Auto([], 10, [4, 3, 2], ranks, none), "A1", "B1", "C1", "D1", "A2", "B2", "C2", "A3", "B3", "E1"),
    "slots left after the shares take one more spell per level");
Check(Same(Auto(["B1", "A2"], 5, [4, 3, 2], ranks, none), "A1", "C1", "D1"),
    "chosen spells are kept and count against their level's share");
Check(Same(Auto(["B1"], 4, [2, 1, 0], ranks, new HashSet<string> { "A1" }), "A2", "C1", "B2"),
    "an always prepared spell uses its level's share but no slot of the limit");
Check(Auto(["A1", "B1"], 2, [4, 3, 2], ranks, none).Count == 0, "a full list gets nothing");
Check(Same(Auto([], 5, [1, 1, 1], ranks, none), "A1", "A2", "A3", "B1", "B2"),
    "spell points (one slot per level) spread the choice over the levels");
Check(Same(Auto([], 5, [4, 2], ranks.Take(2).ToList(), none), "A1", "B1", "C1", "D1", "A2"),
    "the same hero with spell slots prefers the levels with more slots");
Check(Same(Auto([], 20, [4, 3, 2], ranks, none), "A1", "B1", "C1", "D1", "A2", "B2", "C2", "A3", "B3", "E1"),
    "Auto stops when no spell is left");
Check(Same(Auto([], 3, [], ranks, none), "A1", "A2", "A3"), "no slot table still fills level by level");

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

Console.WriteLine($"LevelUpPreparationChecks: {count} checks passed");
