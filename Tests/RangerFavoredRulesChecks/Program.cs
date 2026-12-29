using System;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Models;
using static SolastaUnfinishedBusiness.Models.FavoredKind;

// Checks for the rules that keep a Ranger's favored enemy and terrain grants in line with the 2024 Favored Enemy
// option (issue #261), without the game running: building the record from old heroes (history, elimination, the
// Expand the Hunt question, two picks for one level, unclear picks), the target under each option and the decision,
// Update Hero's rows and answer checks, the saved text, and level-up and Level Down bookkeeping.
// Effect names are plain strings, as the rules only compare them.
// Usage: dotnet run --project Tests/RangerFavoredRulesChecks

namespace RangerFavoredRulesChecks
{
    internal static class Program
    {
        private static readonly FavoredRules Rules2024 = new(true, false, false);
        private static readonly FavoredRules RulesGame = new(false, false, false);
        private static readonly FavoredRules RulesPicker = new(false, true, false);

        private static readonly string[] OfferedEnemies = ["Undead", "Beast", "Fey", "Giant", "Dragon"];
        private static readonly string[] OfferedTerrains = ["Forest", "Desert", "Swamp", "Arctic"];

        private static int _count;

        private static void Check(bool value, string name)
        {
            if (!value)
            {
                throw new Exception("FAILED: " + name);
            }

            _count++;
        }

        private static IEnumerable<string> Offered(FavoredKind kind)
        {
            return kind == Enemy ? OfferedEnemies : OfferedTerrains;
        }

        // effect names in these checks belong to one kind each
        private static FavoredKind? KindOf(string effect)
        {
            return OfferedEnemies.Contains(effect) || effect is "Humanoid" ? Enemy :
                OfferedTerrains.Contains(effect) ? Terrain : null;
        }

        private static FavoredSlot Slot(string key)
        {
            FavoredSlot.TryParse(key, out var slot);

            return slot;
        }

        // a Ranger of this level in the game's form, one effect per earned slot
        private static RangerFavoredState GameForm(int level, string[] enemies, string[] terrains)
        {
            var state = new RangerFavoredState { RangerLevel = level };

            for (var i = 0; i < enemies.Length; i++)
            {
                state.Members.Add((RangerFavoredRules.EnemyLevels[i], Enemy, enemies[i]));
            }

            for (var i = 0; i < terrains.Length; i++)
            {
                state.Members.Add((RangerFavoredRules.TerrainLevels[i], Terrain, terrains[i]));
            }

            return state;
        }

        // a Ranger of this level under the 2024 option
        private static RangerFavoredState Form2024(int level)
        {
            var state = new RangerFavoredState { RangerLevel = level, HasPower = true };

            state.Set2024Levels.Add(1);

            return state;
        }

        // a Ranger of this level in the picker form, the pool features at each earned level
        private static RangerFavoredState PickerForm(int level, string[] enemies, string[] terrains)
        {
            var state = new RangerFavoredState { RangerLevel = level };

            for (var i = 0; i < enemies.Length; i++)
            {
                state.PoolMarkers.Add((RangerFavoredRules.EnemyLevels[i], Enemy));
                state.PoolEffects.Add((Enemy, enemies[i]));
            }

            for (var i = 0; i < terrains.Length; i++)
            {
                state.PoolMarkers.Add((RangerFavoredRules.TerrainLevels[i], Terrain));
                state.PoolEffects.Add((Terrain, terrains[i]));
            }

            return state;
        }

        // applies the plan to the state the way the game side does, so a second decision can be checked
        private static RangerFavoredState Applied(RangerFavoredState state, RangerFavoredRecord record,
            FavoredRules rules)
        {
            var result = new RangerFavoredState
            {
                RangerLevel = state.RangerLevel, HasFeat = state.HasFeat
            };

            result.PoolEffects.AddRange(state.PoolEffects.Where(x => record.FeatEffects.Contains(x.Effect)));

            foreach (var grant in RangerFavoredRules.TargetGrants(state.RangerLevel, record, rules))
            {
                switch (grant.Form)
                {
                    case 'M':
                        result.Members.Add((grant.Level, grant.Kind, grant.Name));
                        break;
                    case 'P':
                        result.PoolMarkers.Add((grant.Level, grant.Kind));
                        break;
                    case 'I':
                        result.PoolEffects.Add((grant.Kind, grant.Name));
                        break;
                    case 'S':
                        result.Set2024Levels.Add(grant.Level);
                        break;
                    case 'H':
                        result.HasPower = true;
                        break;
                }
            }

            return result;
        }

        private static void Slots()
        {
            Check(RangerFavoredRules.EarnedSlots(0).Count() == 0, "level 0 earns nothing");
            Check(string.Join(",", RangerFavoredRules.EarnedSlots(1).Select(x => x.Key)) == "E0,T0", "level 1");
            Check(string.Join(",", RangerFavoredRules.EarnedSlots(10).Select(x => x.Key)) == "E0,E1,T0,T1,T2",
                "level 10");
            Check(RangerFavoredRules.EarnedSlots(20).Count() == 6, "level 20 earns all six");
            Check(Slot("E2").Level == 14 && Slot("T2").Level == 10, "slot levels");
            Check(!FavoredSlot.TryParse("E3", out _) && !FavoredSlot.TryParse("X0", out _) &&
                  !FavoredSlot.TryParse("FE", out _), "bad slot keys");
        }

        // a 2014 Ranger in the game's form keeps its picks; switching to 2024 and back asks nothing
        private static void GameFormBothWays()
        {
            var state = GameForm(6, ["Undead", "Beast"], ["Forest", "Desert"]);
            var record = RangerFavoredRules.BuildRecord(state);

            Check(!record.HasQuestions, "game form: no questions");
            Check(record.Enemy[0] == "Undead" && record.Enemy[1] == "Beast" && record.Enemy[2] == "",
                "game form: enemies remembered by level");
            Check(record.Terrain[0] == "Forest" && record.Terrain[1] == "Desert", "game form: terrains remembered");
            Check(RangerFavoredRules.Decide(state, record, RulesGame) == FavoredOutcome.InLine, "game form in line");

            Check(RangerFavoredRules.Decide(state, record, Rules2024) == FavoredOutcome.Automatic,
                "game form under 2024 is changed without asking");

            var (remove, add) = RangerFavoredRules.Plan(
                RangerFavoredRules.ActualGrants(state, record),
                RangerFavoredRules.TargetGrants(6, record, Rules2024));

            Check(remove.Count == 4 && remove.All(x => x.Form == 'M'), "to 2024: the four effects go");
            Check(add.Count == 2 && add.Any(x => x.Form == 'S' && x.Level == 1) && add.Any(x => x.Form == 'H'),
                "to 2024: the set at level 1 and the power come");

            var as2024 = Applied(state, record, Rules2024);

            Check(RangerFavoredRules.Decide(as2024, record, Rules2024) == FavoredOutcome.InLine, "2024 then in line");
            Check(RangerFavoredRules.Decide(as2024, record, RulesGame) == FavoredOutcome.Automatic,
                "back to 2014: remembered, so no choice is due");

            var back = Applied(as2024, record, RulesGame);

            Check(RangerFavoredRules.Decide(back, record, RulesGame) == FavoredOutcome.InLine, "back in line");
            Check(back.Members.Count == 4 && back.Members.Contains((6, Enemy, "Beast")), "same picks back");

            // the picker form of the same picks
            Check(RangerFavoredRules.Decide(back, record, RulesPicker) == FavoredOutcome.Automatic,
                "game form to picker form without asking");

            var picker = Applied(back, record, RulesPicker);

            Check(picker.PoolMarkers.Count == 4 && picker.PoolEffects.Contains((Enemy, "Beast")),
                "picker form holds the markers and effects");
            Check(RangerFavoredRules.Decide(picker, record, RulesPicker) == FavoredOutcome.InLine, "picker in line");
        }

        // a Ranger made under 2024 has no choices yet: under 2014 they are due, asked once, and remembered
        private static void From2024()
        {
            var state = Form2024(6);
            var record = RangerFavoredRules.BuildRecord(state);

            Check(!record.HasQuestions && record.Enemy.All(x => x == ""), "2024 hero: empty record");
            Check(RangerFavoredRules.Decide(state, record, Rules2024) == FavoredOutcome.InLine, "2024 in line");
            Check(RangerFavoredRules.Decide(state, record, RulesGame) == FavoredOutcome.Due, "under 2014 it's due");
            Check(string.Join(",", RangerFavoredRules.AskedRows(state, record, RulesGame)) == "E0,E1,T0,T1",
                "asked the four earned slots");

            var answer = new Dictionary<string, string>
            {
                ["E0"] = "Undead", ["E1"] = "Fey", ["T0"] = "Forest", ["T1"] = "Swamp"
            };
            var answered = RangerFavoredRules.ApplyAnswer(state, record, answer, Offered, RulesGame, out var reason);

            Check(answered != null && reason == null, "a full answer is accepted");
            Check(answered.Revision == record.Revision + 1, "answer bumps the revision");
            Check(RangerFavoredRules.Decide(state, answered, RulesGame) == FavoredOutcome.Automatic,
                "after the answer the change is automatic");

            var as2014 = Applied(state, answered, RulesGame);

            Check(!as2014.HasPower && as2014.Set2024Levels.Count == 0 && as2014.Members.Count == 4,
                "2024 grants gone, the four picks held");

            // back to 2024 and to 2014 again: nothing is asked the second time
            var again = Applied(as2014, answered, Rules2024);

            Check(RangerFavoredRules.Decide(again, answered, RulesGame) == FavoredOutcome.Automatic,
                "switching back asks nothing");
        }

        private static void PickerHistory()
        {
            // the Level Down history shows which level-up added which pick, and the feat's own
            var state = PickerForm(6, ["Undead", "Beast"], ["Forest"]);

            state.HasFeat = true;
            state.PoolEffects.Add((Enemy, "Giant"));
            state.PoolEffects.Add((Terrain, "Arctic"));
            state.History =
            [
                Step(1, (Enemy, "Undead"), (Terrain, "Forest")),
                new FavoredHistoryStep { FeatAdded = true, EffectsAdded = { (Enemy, "Giant"), (Terrain, "Arctic") } },
                Step(6, (Enemy, "Beast"))
            ];

            var record = RangerFavoredRules.BuildRecord(state);

            Check(!record.HasQuestions, "history: no questions");
            Check(record.Enemy[0] == "Undead" && record.Enemy[1] == "Beast" && record.Terrain[0] == "Forest",
                "history: slots by level");
            Check(record.FeatEffects.Contains("Giant") && record.FeatEffects.Contains("Arctic") &&
                  record.FeatEffects.Count == 2, "history: the feat's picks");

            // T1 (level 6) has no marker and nothing remembered: a choice is due under 2014
            Check(RangerFavoredRules.Decide(state, record, RulesPicker) == FavoredOutcome.Due, "missing T1 due");
            Check(string.Join(",", RangerFavoredRules.AskedRows(state, record, RulesGame)) == "T1", "only T1 asked");

            // the feat's picks stay out of the Ranger's grants
            var actual = RangerFavoredRules.ActualGrants(state, record);

            Check(!actual.Any(x => x.Name is "Giant" or "Arctic"), "feat picks not compared");

            // under 2024 the feat's picks are kept and the Ranger's go
            var to2024 = RangerFavoredRules.Plan(actual, RangerFavoredRules.TargetGrants(6, record, Rules2024));

            Check(to2024.Remove.Any(x => x.Form == 'I' && x.Name == "Undead") &&
                  !to2024.Remove.Any(x => x.Name == "Giant"), "to 2024 keeps the feat's picks");
        }

        private static FavoredHistoryStep Step(int rangerLevel, params (FavoredKind, string)[] added)
        {
            var step = new FavoredHistoryStep { RangerLevel = rangerLevel };

            step.EffectsAdded.AddRange(added);

            return step;
        }

        private static void Elimination()
        {
            // one picker slot, one pick, no feat: settled
            var single = PickerForm(1, ["Undead"], ["Forest"]);
            var record = RangerFavoredRules.BuildRecord(single);

            Check(!record.HasQuestions && record.Enemy[0] == "Undead" && record.Terrain[0] == "Forest",
                "one slot one pick");

            // the history settles the slot; the one pick left is the feat's
            var feat = PickerForm(1, ["Undead"], []);

            feat.HasFeat = true;
            feat.PoolEffects.Add((Enemy, "Giant"));
            feat.History = [Step(1, (Enemy, "Undead"))];
            record = RangerFavoredRules.BuildRecord(feat);

            Check(!record.AskFeat && record.FeatEffects.SequenceEqual(["Giant"]) && record.Enemy[0] == "Undead",
                "the pick left over is the feat's");

            // a Ranger in the game's form with the feat: every picker effect is the feat's
            var game = GameForm(1, ["Undead"], ["Forest"]);

            game.HasFeat = true;
            game.PoolEffects.Add((Enemy, "Giant"));
            game.PoolEffects.Add((Terrain, "Arctic"));
            record = RangerFavoredRules.BuildRecord(game);

            Check(!record.HasQuestions && record.FeatEffects.Count == 2, "no pool in Ranger tags: all the feat's");
            Check(RangerFavoredRules.Decide(game, record, RulesGame) == FavoredOutcome.InLine,
                "the feat's picks don't make it out of line");
        }

        // D1: picks that can't be told apart from the feat's ask which belong to the feat
        private static void AskFeat()
        {
            var state = PickerForm(6, ["Undead", "Beast"], ["Forest", "Desert"]);

            state.HasFeat = true;
            state.PoolEffects.Add((Enemy, "Giant"));
            state.PoolEffects.Add((Terrain, "Arctic"));

            var record = RangerFavoredRules.BuildRecord(state);

            Check(record.AskFeat, "no history: the feat question");
            Check(RangerFavoredRules.Decide(state, record, Rules2024) == FavoredOutcome.Due,
                "the question is due under 2024 too");
            Check(string.Join(",", RangerFavoredRules.AskedRows(state, record, RulesGame)) == "FE,FT,E0,E1,T0,T1",
                "feat rows then every earned slot");
            Check(RangerFavoredRules.Prefill(record, "FE") == "", "feat rows start empty");

            var allowed = RangerFavoredRules.AllowedValues(state, record, "FE", OfferedEnemies);

            Check(allowed.SetEquals(["Undead", "Beast", "Giant"]), "feat row offers only held picks");

            var answer = new Dictionary<string, string>
            {
                ["FE"] = "Giant", ["FT"] = "Arctic",
                ["E0"] = "Undead", ["E1"] = "Beast", ["T0"] = "Forest", ["T1"] = "Desert"
            };
            var answered = RangerFavoredRules.ApplyAnswer(state, record, answer, Offered, RulesGame, out _);

            Check(answered != null && !answered.HasQuestions, "feat answer accepted");
            Check(answered.FeatEffects.SequenceEqual(["Giant", "Arctic"]), "feat picks taken from the answer");
            Check(RangerFavoredRules.Decide(state, answered, RulesPicker) == FavoredOutcome.InLine,
                "in line once the feat's picks are known");

            answer["FE"] = "Undead";
            Check(RangerFavoredRules.ApplyAnswer(state, record, answer, Offered, RulesGame, out var reason) == null &&
                  reason.Contains("twice"), "a Ranger pick can't also be the feat's");
        }

        // D1 with one kind already settled: a Ranger built under 2024 that later took two choices at Ranger 14 (the
        // game's and the picker's) and Expand the Hunt, without history. The enemy picks can't be told apart from
        // the feat's; the terrain pick can, as no Ranger tag holds a terrain pool, so only the enemy feat row is asked.
        private static void AskFeatOneKindKnown()
        {
            var state = new RangerFavoredState { RangerLevel = 16, HasFeat = true, HasPower = true };

            state.Set2024Levels.Add(1);
            state.Members.Add((14, Enemy, "Fey"));
            state.PoolMarkers.Add((14, Enemy));
            state.PoolEffects.Add((Enemy, "Giant"));
            state.PoolEffects.Add((Enemy, "Dragon"));
            state.PoolEffects.Add((Terrain, "Swamp"));

            var record = RangerFavoredRules.BuildRecord(state);

            Check(record.AskFeat && record.FeatEffects.SequenceEqual(["Swamp"]), "terrain settled, enemy asked");
            Check(string.Join(",", RangerFavoredRules.AskedRows(state, record, RulesGame)) == "FE,E0,E1,E2,T0,T1,T2",
                "no feat terrain row when the feat's terrain is known");
            Check(RangerFavoredRules.Prefill(record, "E0") == "" && RangerFavoredRules.Prefill(record, "E2") == "",
                "empty slots and the double start empty");

            var answer = new Dictionary<string, string>
            {
                ["FE"] = "Dragon", ["E0"] = "Undead", ["E1"] = "Beast", ["E2"] = "Giant",
                ["T0"] = "Forest", ["T1"] = "Desert", ["T2"] = "Arctic"
            };
            var answered = RangerFavoredRules.ApplyAnswer(state, record, answer, Offered, RulesGame, out var why);

            Check(answered != null && !answered.HasQuestions, $"answer accepted ({why})");
            Check(answered.FeatEffects.OrderBy(x => x).SequenceEqual(["Dragon", "Swamp"]),
                "the known terrain pick kept, the enemy pick taken from the answer");

            answer["T0"] = "Swamp";
            Check(RangerFavoredRules.ApplyAnswer(state, record, answer, Offered, RulesGame, out var twice) == null &&
                  twice.Contains("twice"), "the feat's known terrain can't also be a Ranger choice");
        }

        // D1 for one kind and D11 for the other together: the enemy feat pick isn't known, while the feat's known
        // terrain pick is also a remembered Ranger terrain choice under 2014. Each kind's feat row answers its own
        // question: FE which held enemy is the feat's, FT the feat's terrain picked again.
        private static void AskFeatAndRepickOfTheOtherKind()
        {
            var state = new RangerFavoredState { RangerLevel = 16, HasFeat = true, HasPower = true };

            state.Set2024Levels.Add(1);
            state.Members.Add((14, Enemy, "Fey"));
            state.PoolMarkers.Add((14, Enemy));
            state.PoolEffects.Add((Enemy, "Giant"));
            state.PoolEffects.Add((Enemy, "Dragon"));
            state.PoolEffects.Add((Terrain, "Swamp"));

            var record = RangerFavoredRules.BuildRecord(state);

            record.Terrain[0] = "Swamp";

            Check(RangerFavoredRules.AskedFeatKinds(state, record).SequenceEqual([Enemy]), "enemy feat pick asked");
            Check(RangerFavoredRules.FeatRepickKinds(state, record, RulesGame).SequenceEqual([Terrain]),
                "the terrain repick is kept while the enemy question is open");
            Check(string.Join(",", RangerFavoredRules.AskedRows(state, record, RulesGame)) ==
                  "FE,FT,E0,E1,E2,T0,T1,T2", "both feat rows asked");
            Check(RangerFavoredRules.AllowedValues(state, record, "FE", Offered(Enemy)).SetEquals(["Giant", "Dragon"]),
                "FE offers only the held enemies");
            Check(RangerFavoredRules.AllowedValues(state, record, "FT", Offered(Terrain))
                .SetEquals(OfferedTerrains), "FT offers every terrain");
            Check(RangerFavoredRules.FeatRepickKinds(state, record, Rules2024).Count == 0, "no repick under 2024");

            var answer = new Dictionary<string, string>
            {
                ["FE"] = "Dragon", ["FT"] = "Arctic", ["E0"] = "Undead", ["E1"] = "Beast", ["E2"] = "Giant",
                ["T0"] = "Swamp", ["T1"] = "Desert", ["T2"] = "Forest"
            };
            var answered = RangerFavoredRules.ApplyAnswer(state, record, answer, Offered, RulesGame, out var why);

            Check(answered != null && !answered.HasQuestions, $"answer accepted ({why})");
            Check(answered.FeatEffects.OrderBy(x => x).SequenceEqual(["Arctic", "Dragon"]),
                "the feat's enemy from the question, its terrain picked again");
            Check(answered.Terrain[0] == "Swamp", "the Ranger keeps its terrain choice");
            Check(RangerFavoredRules.Decide(state, answered, RulesGame) != FavoredOutcome.Due, "nothing left to ask");

            answer["T2"] = "Arctic";
            Check(RangerFavoredRules.ApplyAnswer(state, record, answer, Offered, RulesGame, out var twice) == null &&
                  twice.Contains("twice"), "the feat's new terrain can't also be a Ranger choice");
        }

        private static string PlanOrder(List<FavoredStepPlan> plans)
        {
            return string.Join(",", plans.Select(x => x.Row));
        }

        // The Update Hero session's steps for the Ranger cases: their order, starting picks, what each offers, which
        // may stay empty and which picks each finds reserved
        private static void StepPlans()
        {
            // D1 for enemies and D11 for terrains: the feat's question first, the Ranger's rows by level, the feat's
            // repick last
            var state = new RangerFavoredState { RangerLevel = 16, HasFeat = true, HasPower = true };

            state.Set2024Levels.Add(1);
            state.Members.Add((14, Enemy, "Fey"));
            state.PoolMarkers.Add((14, Enemy));
            state.PoolEffects.Add((Enemy, "Giant"));
            state.PoolEffects.Add((Enemy, "Dragon"));
            state.PoolEffects.Add((Terrain, "Swamp"));

            var record = RangerFavoredRules.BuildRecord(state);

            record.Terrain[0] = "Swamp";

            var plans = RangerFavoredRules.StepPlan(state, record, RulesGame, Offered, KindOf);
            var fe = plans.First(x => x.Row == "FE");
            var ft = plans.First(x => x.Row == "FT");
            var t0 = plans.First(x => x.Row == "T0");

            Check(PlanOrder(plans) == "FE,E0,T0,E1,T1,T2,E2,FT", "D1 first, levels in order, D11 last");
            Check(fe.Allowed.SetEquals(["Giant", "Dragon"]) && !fe.MayStayEmpty, "D1 offers the held picks");
            Check(fe.Start.Length > 0 && plans.Where(x => x.Kind == Enemy && x != fe).All(x => x.Start != fe.Start),
                "D1 starts on a held pick no Ranger step starts on");
            Check(ft.Start == "" && ft.Allowed.SetEquals(OfferedTerrains) && !ft.MayStayEmpty,
                "D11 starts empty and offers every terrain");
            Check(t0.Start == "Swamp" && !t0.Reserved.ContainsKey("Swamp"),
                "the Ranger step keeps the choice the feat gives up");
            Check(ft.Reserved.Count == 0, "the given-up choice isn't reserved as the feat's on the repick");
            Check(record.Doubles.Any(x => x.Slot.Key == "E2") && plans.First(x => x.Row == "E2").Start == "Fey",
                "Ranger 14's double starts on its first choice");

            // D11 alone: the kept Ranger choice is reserved for its slot on the feat's repick
            var game = GameForm(1, ["Undead"], ["Forest"]);

            game.HasFeat = true;
            game.PoolEffects.Add((Terrain, "Forest"));

            var kept = RangerFavoredRules.BuildRecord(game);
            var repick = RangerFavoredRules.StepPlan(game, kept, RulesGame, Offered, KindOf);

            Check(PlanOrder(repick) == "FT", "D11 alone asks only the feat's terrain");
            Check(repick[0].Reserved.TryGetValue("Forest", out var holder) && holder is { Key: "T0" },
                "the kept choice is reserved for Ranger 1");
            Check(RangerFavoredRules.StepPlan(game, kept, Rules2024, Offered, KindOf).Count == 0,
                "nothing asked for the overlap under 2024");

            // a known feat pick is reserved on the Ranger steps of its kind
            var known = PickerForm(6, ["Undead", "Beast"], ["Forest"]);

            known.HasFeat = true;
            known.PoolEffects.Add((Enemy, "Giant"));
            known.History = [new FavoredHistoryStep { FeatAdded = true, EffectsAdded = { (Enemy, "Giant") } }];

            var knownRecord = RangerFavoredRules.BuildRecord(known);
            var knownPlans = RangerFavoredRules.StepPlan(known, knownRecord, RulesGame, Offered, KindOf);

            Check(knownRecord.FeatEffects.Contains("Giant"), "the feat's pick known from the history");
            Check(knownPlans.Where(x => x.Kind == Enemy).All(x => x.Reserved.TryGetValue("Giant", out var h) &&
                                                                   h == null),
                "the feat's known enemy is reserved on every enemy step");

            // D5: the level's step starts on the first of its two choices and may not stay empty, even under 2024
            var doubled = GameForm(1, ["Undead"], ["Forest"]);

            doubled.Members.Add((1, Enemy, "Beast"));

            var doubleRecord = RangerFavoredRules.BuildRecord(doubled);
            var doublePlans = RangerFavoredRules.StepPlan(doubled, doubleRecord, Rules2024, Offered, KindOf);

            Check(PlanOrder(doublePlans) == "E0" && doublePlans[0].Start == "Undead" && !doublePlans[0].MayStayEmpty,
                "D5 starts on the first choice and needs a pick");

            // D1 where the guesses use up every held pick (two open slots, two held picks, no history): the last
            // Ranger step gives its guess to the question and starts empty, so the question has a choice to make
            var used = PickerForm(6, ["Giant", "Dragon"], ["Forest"]);

            used.HasFeat = true;

            var usedRecord = RangerFavoredRules.BuildRecord(used);
            var usedPlans = RangerFavoredRules.StepPlan(used, usedRecord, RulesGame, Offered, KindOf);
            var question = usedPlans.First(x => x.Row == "FE");

            Check(usedRecord.AskFeat && usedRecord.Enemy[0] == "Giant" && usedRecord.Enemy[1] == "Dragon",
                "both held picks guessed for the Ranger");
            Check(question.Start == "Dragon" && usedPlans.First(x => x.Row == "E1").Start == "" &&
                  usedPlans.First(x => x.Row == "E0").Start == "Giant",
                "the last Ranger guess moves to the question");

            var draft = new HeroUpdateDraft(usedPlans.Select(x =>
            {
                var step = new HeroUpdateStep { Id = x.Row, MayStayEmpty = x.MayStayEmpty };

                step.Allowed.AddRange(x.Allowed);
                step.Start.Add(x.Start);

                foreach (var pair in x.Reserved)
                {
                    step.Reserved[pair.Key] = pair.Key;
                }

                return step;
            }));

            Check(draft.IsComplete("FE"), "the question can be left on its start");
            Check(!draft.IsComplete("E1"), "the step that gave its guess away needs a pick");

            // the player picks every step left empty (Ranger 6's enemy, and the terrains, whose feat question took
            // the one held terrain the same way) and finishes: the draft's answer is one Finish's check accepts
            Check(draft.FirstIncomplete() is { Id: "T0" } && draft.Picks("FT").SequenceEqual(["Forest"]),
                "the terrain question took the held terrain too");
            Check(draft.Toggle("E1", "Undead") && draft.Toggle("T0", "Desert") && draft.Toggle("T1", "Swamp"),
                "the empty steps picked");
            Check(draft.FirstIncomplete() == null, "every step complete");

            var finished = RangerFavoredRules.ApplyAnswer(used, usedRecord,
                draft.Steps.ToDictionary(x => x.Id, x => draft.Picks(x.Id).FirstOrDefault() ?? ""),
                Offered, RulesGame, out var refused);

            Check(finished != null && finished.FeatEffects.Contains("Dragon") && finished.Enemy[1] == "Undead",
                $"the session's answer is accepted ({refused})");

            // D1 under 2024: the Ranger's steps may stay empty, except the level holding two choices; the feat's
            // question may not
            var plans2024 = RangerFavoredRules.StepPlan(state, record, Rules2024, Offered, KindOf);

            Check(plans2024.Where(x => x.Row is not ("FE" or "FT" or "E2")).All(x => x.MayStayEmpty) &&
                  plans2024.Where(x => x.Row is "FE" or "FT" or "E2").All(x => !x.MayStayEmpty),
                "under 2024 the Ranger's steps may stay empty, but not the double or the feat's question");
            Check(!plans2024.Any(x => x.Row == "FT"), "no repick under 2024");
        }

        // D5: two picks for one level are asked again
        private static void Doubles()
        {
            var state = GameForm(1, ["Undead"], ["Forest"]);

            state.Members.Add((1, Enemy, "Beast"));

            var record = RangerFavoredRules.BuildRecord(state);

            Check(record.Doubles.Count == 1 && record.Doubles[0].Slot.Key == "E0", "a double at E0");
            Check(record.Doubles[0].First == "Undead" && record.Doubles[0].Second == "Beast", "both picks named");
            Check(RangerFavoredRules.Decide(state, record, RulesGame) == FavoredOutcome.Due, "a double is due");
            Check(string.Join(",", RangerFavoredRules.AskedRows(state, record, RulesGame)) == "E0", "only E0 asked");
            Check(RangerFavoredRules.Prefill(record, "E0") == "", "a double starts empty");

            var answered = RangerFavoredRules.ApplyAnswer(state, record,
                new Dictionary<string, string> { ["E0"] = "Beast" }, Offered, RulesGame, out _);

            Check(answered != null && answered.Enemy[0] == "Beast" && answered.Doubles.Count == 0, "double answered");

            var (remove, add) = RangerFavoredRules.Plan(
                RangerFavoredRules.ActualGrants(state, answered),
                RangerFavoredRules.TargetGrants(1, answered, RulesGame));

            Check(remove.Count == 1 && remove[0].Name == "Undead" && add.Count == 0, "the other pick goes");
        }

        // D7: picks whose levels or sources can't be worked out are confirmed, pre-filled
        private static void Unclear()
        {
            var state = PickerForm(6, ["Undead", "Beast"], ["Forest"]);
            var record = RangerFavoredRules.BuildRecord(state);

            Check(record.Unclear && !record.AskFeat, "two picks for two slots without history: unclear");
            Check(RangerFavoredRules.Prefill(record, "E0") == "Undead" && RangerFavoredRules.Prefill(record, "E1") ==
                "Beast", "guesses pre-filled");
            Check(string.Join(",", RangerFavoredRules.AskedRows(state, record, RulesGame)) == "E0,E1,T0,T1",
                "every earned slot asked");

            // an effect in a tag at a level the schedule doesn't have
            var odd = new RangerFavoredState { RangerLevel = 3 };

            odd.Members.Add((2, Enemy, "Undead"));
            Check(RangerFavoredRules.BuildRecord(odd).Unclear, "a member at level 2 is unclear");
        }

        private static void AnswerChecks()
        {
            var state = Form2024(1);
            var record = RangerFavoredRules.BuildRecord(state);
            var good = new Dictionary<string, string> { ["E0"] = "Undead", ["T0"] = "Forest" };

            Check(RangerFavoredRules.ApplyAnswer(state, record, good, Offered, RulesGame, out _) != null,
                "good answer");
            Check(RangerFavoredRules.ApplyAnswer(state, record,
                    new Dictionary<string, string> { ["E0"] = "Undead" }, Offered, RulesGame, out var reason) == null &&
                reason.Contains("T0"), "a missing row is refused");
            Check(RangerFavoredRules.ApplyAnswer(state, record,
                    new Dictionary<string, string> { ["E0"] = "Undead", ["T0"] = "Forest", ["E1"] = "Fey" },
                    Offered, RulesGame, out _) == null, "a row not asked is refused");
            Check(RangerFavoredRules.ApplyAnswer(state, record,
                    new Dictionary<string, string> { ["E0"] = "Humanoid", ["T0"] = "Forest" },
                    Offered, RulesGame, out _) == null, "a choice not offered is refused");
            Check(RangerFavoredRules.ApplyAnswer(state, record,
                    new Dictionary<string, string> { ["E0"] = "Forest", ["T0"] = "Forest" },
                    Offered, RulesGame, out _) == null, "a terrain for an enemy row is refused");

            // a Humanoid already held stays allowed when the option no longer offers it
            var held = GameForm(1, ["Humanoid"], ["Forest"]);

            Check(RangerFavoredRules.AllowedValues(held, RangerFavoredRules.BuildRecord(held), "E0", OfferedEnemies)
                .Contains("Humanoid"), "a held pick stays allowed");

            var text = RangerFavoredRules.AnswerText(good);

            Check(text == "E0=Undead,T0=Forest", "answer text");
            Check(RangerFavoredRules.ParseAnswer(text).Count == 2 && RangerFavoredRules.ParseAnswer(text)["T0"] ==
                "Forest", "answer parsed");
            Check(RangerFavoredRules.ParseAnswer("E0") == null && RangerFavoredRules.ParseAnswer("=x") == null,
                "bad answer text");
            Check(RangerFavoredRules.ParseAnswer("").Count == 0, "empty answer text");
        }

        private static void SavedText()
        {
            var record = new RangerFavoredRecord { AskFeat = true, Unclear = true, Due = true, Revision = 7 };

            record.Enemy[0] = "Undead";
            record.Terrain[2] = "Arctic";
            record.FeatEffects.Add("Giant");
            record.Doubles.Add(new FavoredDouble(Slot("E1"), "Beast", "Fey"));

            var text = record.ToText();
            var read = RangerFavoredRecord.FromText(text);

            Check(read != null, "saved text reads back");
            Check(read.ToText() == text, "round trip is exact");
            Check(read.Enemy[0] == "Undead" && read.Terrain[2] == "Arctic" && read.FeatEffects[0] == "Giant",
                "fields kept");
            Check(read.Doubles[0].Slot.Key == "E1" && read.Doubles[0].Second == "Fey", "double kept");
            Check(read.AskFeat && read.Unclear && read.Due && read.Revision == 7, "flags kept");

            var plain = RangerFavoredRecord.FromText(new RangerFavoredRecord().ToText());

            Check(plain != null && !plain.HasQuestions && !plain.Due && plain.Enemy.All(x => x == ""), "empty record");
            Check(RangerFavoredRecord.FromText(text + ";Z=later") != null, "unknown fields ignored");
            Check(RangerFavoredRecord.FromText("") == null, "empty text");
            Check(RangerFavoredRecord.FromText("2" + text.Substring(1)) == null, "other version");
            Check(RangerFavoredRecord.FromText(text.Replace("E=Undead,,", "E=Undead,")) == null, "wrong slot count");
            Check(RangerFavoredRecord.FromText(text.Replace("R=7", "R=x")) == null, "bad revision");
            Check(RangerFavoredRecord.FromText(text + ";junk") == null, "field without a value");
            Check(RangerFavoredRecord.FromText(text + ";F=" + new string('a', 5000)) == null, "overlong text");
        }

        private static void LevelUp()
        {
            // game form: the level's effect fills its slot
            var state = GameForm(6, ["Undead", "Beast"], ["Forest"]);
            var record = RangerFavoredRules.BuildRecord(GameForm(1, ["Undead"], ["Forest"]));

            RangerFavoredRules.RecordLevelUp(state, record, Step(6));
            Check(record.Enemy[1] == "Beast" && record.Terrain[1] == "", "level 6: enemy from its tag");
            Check(RangerFavoredRules.Decide(state, record, RulesGame) == FavoredOutcome.Due,
                "a terrain not chosen at 6 is due");

            // picker form: the one pick the level-up added of each kind
            var picker = PickerForm(6, ["Undead", "Beast"], ["Forest", "Desert"]);
            var pickerRecord = RangerFavoredRules.BuildRecord(PickerForm(1, ["Undead"], ["Forest"]));

            RangerFavoredRules.RecordLevelUp(picker, pickerRecord, Step(6, (Enemy, "Beast"), (Terrain, "Desert")));
            Check(pickerRecord.Enemy[1] == "Beast" && pickerRecord.Terrain[1] == "Desert", "picker level 6");
            Check(RangerFavoredRules.Decide(picker, pickerRecord, RulesPicker) == FavoredOutcome.InLine,
                "picker in line after level-up");

            // the feat taken at a level that also gives Ranger picks: the Ranger's slot claims its own pick
            var withFeat = PickerForm(6, ["Undead", "Beast"], ["Forest", "Desert"]);

            withFeat.HasFeat = true;
            withFeat.PoolEffects.Add((Enemy, "Giant"));
            withFeat.PoolEffects.Add((Terrain, "Arctic"));

            var featRecord = RangerFavoredRules.BuildRecord(PickerForm(1, ["Undead"], ["Forest"]));
            var step = Step(6, (Enemy, "Beast"), (Terrain, "Desert"), (Enemy, "Giant"), (Terrain, "Arctic"));

            step.FeatAdded = true;
            RangerFavoredRules.RecordLevelUp(withFeat, featRecord, step);
            Check(featRecord.Enemy[1] == "Beast" && featRecord.FeatEffects.SequenceEqual(["Giant", "Arctic"]),
                "feat and slot picks told apart");

            // the feat given up (respec of the feat choice): the feat owns nothing any more
            RangerFavoredRules.RecordLevelUp(withFeat, featRecord, new FavoredHistoryStep { FeatRemoved = true });
            Check(featRecord.FeatEffects.Count == 0 && featRecord.Enemy[1] == "Beast", "feat removed");

            // under 2024 a level-up records no choice
            var as2024 = Form2024(6);
            var record2024 = RangerFavoredRules.BuildRecord(Form2024(1));

            RangerFavoredRules.RecordLevelUp(as2024, record2024, Step(6));
            Check(record2024.Enemy[1] == "" && record2024.Terrain[1] == "", "2024 level-up remembers nothing");
            Check(RangerFavoredRules.Decide(as2024, record2024, Rules2024) == FavoredOutcome.InLine, "2024 in line");
        }

        private static void LevelDown()
        {
            // D4: from 14 to 13 the level 14 enemy is forgotten and its invocation goes
            var record = new RangerFavoredRecord();

            record.Enemy[0] = "Undead";
            record.Enemy[1] = "Beast";
            record.Enemy[2] = "Fey";
            record.Terrain[0] = "Forest";

            var state = PickerForm(13, ["Undead", "Beast", "Fey"], ["Forest"]);

            state.PoolMarkers.RemoveAll(x => x == (14, Enemy));

            var (result, remove, add) = RangerFavoredRules.AfterLevelDown(state, record, KindOf);

            Check(result != null && result.Enemy[2] == "" && result.Enemy[1] == "Beast", "level 14 pick forgotten");
            Check(remove.SequenceEqual([(Enemy, "Fey")]) && add.Count == 0, "its invocation goes");
            Check(result.Revision == record.Revision + 1, "level down bumps the revision");

            // the same pick owned by the feat stays trained
            var featState = PickerForm(13, ["Undead", "Beast", "Fey"], ["Forest"]);

            featState.PoolMarkers.RemoveAll(x => x == (14, Enemy));
            featState.HasFeat = true;

            var featRecord = RangerFavoredRules.Copy(record);

            featRecord.FeatEffects.Add("Fey");

            var (_, featRemove, _) = RangerFavoredRules.AfterLevelDown(featState, featRecord, KindOf);

            Check(featRemove.Count == 0, "a pick the feat owns isn't removed");

            // the feat undone with the level: its ownership goes too
            featState.HasFeat = false;

            var (noFeat, _, _) = RangerFavoredRules.AfterLevelDown(featState, featRecord, KindOf);

            Check(noFeat.FeatEffects.Count == 0, "feat ownership goes with the feat");

            // the last Ranger level undone: no record is kept
            var (gone, _, _) = RangerFavoredRules.AfterLevelDown(new RangerFavoredState(), record, KindOf);

            Check(gone == null, "no Ranger level, no record");
        }

        // a Ranger choice the feat also picked: who keeps it under each rule set, what is asked, and the feat undone
        private static void ReviewFindings()
        {
            // a dormant Ranger choice the feat picked again under 2024 stays the Ranger's; under 2014 the feat's pick
            // of that kind is asked again
            var record = new RangerFavoredRecord();

            record.Enemy[0] = "Undead";
            record.Terrain[0] = "Forest";

            var state = Form2024(6);

            state.HasFeat = true;
            state.PoolEffects.Add((Enemy, "Undead"));
            state.PoolEffects.Add((Terrain, "Arctic"));

            var step = Step(6, (Enemy, "Undead"), (Terrain, "Arctic"));

            step.FeatAdded = true;
            RangerFavoredRules.RecordLevelUp(state, record, step);
            Check(record.Enemy[0] == "Undead" && record.FeatEffects.SequenceEqual(["Undead", "Arctic"]),
                "overlap: the Ranger's Undead is kept");
            Check(RangerFavoredRules.IsClaimedByFeat(record, Slot("E0")) &&
                  !RangerFavoredRules.IsClaimedByFeat(record, Slot("T0")), "overlap: only E0 is held by the feat");
            Check(RangerFavoredRules.Decide(state, record, Rules2024) == FavoredOutcome.InLine,
                "overlap: nothing due under 2024");
            Check(RangerFavoredRules.Decide(state, record, RulesGame) == FavoredOutcome.Due, "overlap: due under 2014");
            Check(string.Join(",", RangerFavoredRules.AskedRows(state, record, Rules2024)) == "E1,T1",
                "overlap: no feat row under 2024");
            Check(string.Join(",", RangerFavoredRules.AskedRows(state, record, RulesGame)) == "FE,E1,T1",
                "overlap: the feat's enemy asked again with the missing level 6 rows");
            Check(RangerFavoredRules.Prefill(record, "FE") == "", "overlap: the feat row starts empty");
            Check(RangerFavoredRules.AllowedValues(state, record, "FE", OfferedEnemies).SetEquals(OfferedEnemies),
                "overlap: the feat row offers every enemy the rules offer");
            Check(RangerFavoredRules.ApplyAnswer(state, record,
                    new Dictionary<string, string> { ["FE"] = "Beast", ["E0"] = "Beast", ["E1"] = "Fey",
                        ["T1"] = "Swamp" },
                    Offered, RulesGame, out _) == null, "overlap: the Ranger's own row isn't asked");
            Check(RangerFavoredRules.ApplyAnswer(state, record,
                    new Dictionary<string, string> { ["FE"] = "Undead", ["E1"] = "Fey", ["T1"] = "Swamp" },
                    Offered, RulesGame, out _) == null, "overlap: the feat can't keep the Ranger's choice");
            Check(RangerFavoredRules.ApplyAnswer(state, record,
                    new Dictionary<string, string> { ["FE"] = "Fey", ["E1"] = "Fey", ["T1"] = "Swamp" },
                    Offered, RulesGame, out _) == null, "overlap: the new feat pick can't be another Ranger choice");

            var answered = RangerFavoredRules.ApplyAnswer(state, record,
                new Dictionary<string, string> { ["FE"] = "Beast", ["E1"] = "Fey", ["T1"] = "Swamp" },
                Offered, RulesGame, out var reason);

            Check(answered != null && answered.Enemy[0] == "Undead" &&
                  answered.FeatEffects.SequenceEqual(["Arctic", "Beast"]) &&
                  !RangerFavoredRules.IsClaimedByFeat(answered, Slot("E0")),
                "overlap: the feat picks Beast, Undead stays the Ranger's (" + reason + ")");
            Check(answered != null && RangerFavoredRules.Decide(state, answered, RulesGame) != FavoredOutcome.Due,
                "overlap: nothing due once answered");

            // the feat undone with its level: the kept choice counts again and nothing is asked for it
            var undone = Form2024(5);
            var (afterUndo, _, _) = RangerFavoredRules.AfterLevelDown(undone, record, KindOf);

            Check(afterUndo.FeatEffects.Count == 0 && afterUndo.Enemy[0] == "Undead" &&
                  !RangerFavoredRules.IsClaimedByFeat(afterUndo, Slot("E0")), "feat undone: Undead is the Ranger's");
            Check(string.Join(",", RangerFavoredRules.AskedRows(undone, afterUndo, RulesGame)) == "",
                "feat undone: nothing asked at Ranger 5");

            // the same after the feat's pick was replaced: the feat's new pick goes with it, Undead stays the Ranger's
            var (afterAnswerUndo, _, _) = RangerFavoredRules.AfterLevelDown(undone, answered, KindOf);

            Check(afterAnswerUndo.FeatEffects.Count == 0 && afterAnswerUndo.Enemy[0] == "Undead",
                "feat undone after the repick: Undead is the Ranger's");

            // a Ranger level undone with the feat kept: the feat's new pick stays trained
            var keptFeat = PickerForm(5, ["Undead"], ["Forest"]);

            keptFeat.HasFeat = true;
            keptFeat.PoolEffects.Add((Terrain, "Arctic"));

            var (afterRangerUndo, undoRemove, undoAdd) = RangerFavoredRules.AfterLevelDown(keptFeat, answered, KindOf);

            Check(afterRangerUndo.FeatEffects.SequenceEqual(["Arctic", "Beast"]) && afterRangerUndo.Enemy[1] == "" &&
                  undoRemove.Count == 0 && undoAdd.SequenceEqual([(Enemy, "Beast")]),
                "Ranger level undone after the repick: the feat keeps Beast");

            // under 2024 with other questions open, an empty answer keeps the choice the feat holds
            var held = Form2024(1);

            held.HasFeat = true;
            held.PoolEffects.Add((Enemy, "Undead"));

            var heldRecord = new RangerFavoredRecord { Unclear = true };

            heldRecord.Enemy[0] = "Undead";
            heldRecord.FeatEffects.Add("Undead");

            var keptHeld = RangerFavoredRules.ApplyAnswer(held, heldRecord,
                new Dictionary<string, string> { ["E0"] = "", ["T0"] = "" }, Offered, Rules2024, out reason);

            Check(keptHeld != null && keptHeld.Enemy[0] == "Undead" && keptHeld.Terrain[0] == "",
                "2024: empty answer keeps the feat-held choice (" + reason + ")");

            // under 2024 a new answer can't give the feat and the Ranger's slots the same pick, nor two slots one pick
            var ambiguous = PickerForm(6, ["Undead", "Beast"], ["Forest"]);

            ambiguous.HasFeat = true;
            ambiguous.PoolEffects.Add((Enemy, "Giant"));

            var askRecord = RangerFavoredRules.BuildRecord(ambiguous);

            Check(askRecord.AskFeat, "ambiguous feat ownership asks");
            Check(RangerFavoredRules.ApplyAnswer(ambiguous, askRecord,
                    new Dictionary<string, string> { ["FE"] = "Undead", ["E0"] = "Undead", ["E1"] = "Undead",
                        ["FT"] = "Forest", ["T0"] = "Desert" },
                    Offered, Rules2024, out _) == null, "2024: feat and Ranger slots can't share a new pick");
            Check(RangerFavoredRules.ApplyAnswer(ambiguous, askRecord,
                    new Dictionary<string, string> { ["FE"] = "Giant", ["E0"] = "Undead", ["E1"] = "Undead",
                        ["FT"] = "Forest", ["T0"] = "Desert" },
                    Offered, Rules2024, out _) == null, "2024: two Ranger slots can't share a pick");
            Check(RangerFavoredRules.ApplyAnswer(ambiguous, askRecord,
                    new Dictionary<string, string>
                    {
                        ["FE"] = "Undead", ["E0"] = "Undead", ["E1"] = "Beast", ["FT"] = "Forest", ["T0"] = "Desert"
                    },
                    Offered, Rules2024, out var overlapReason) == null && overlapReason.Contains("twice"),
                "2024: a new Ranger pick can't be the feat's");
            Check(RangerFavoredRules.ApplyAnswer(ambiguous, askRecord,
                    new Dictionary<string, string> { ["FE"] = "Giant", ["E0"] = "Undead", ["E1"] = "Beast",
                        ["FT"] = "Forest", ["T0"] = "Desert" },
                    Offered, Rules2024, out _) != null, "2024: distinct picks accepted");

            // Level Down whose undone level removed a pick the feat owns: it is trained again
            var owned = new RangerFavoredRecord();

            owned.Enemy[0] = "Undead";
            owned.FeatEffects.Add("Beast");

            var down = PickerForm(5, ["Undead"], []);

            down.HasFeat = true;

            var (kept, remove, add) = RangerFavoredRules.AfterLevelDown(down, owned, KindOf);

            Check(kept.FeatEffects.SequenceEqual(["Beast"]) && remove.Count == 0 &&
                  add.SequenceEqual([(Enemy, "Beast")]), "level down: the feat's removed pick comes back");

            // under 2024 an unclear Ranger may leave a slot empty; a double still needs its pick
            var unclear = PickerForm(6, ["Undead"], ["Forest"]);

            unclear.PoolMarkers.Add((6, Enemy));

            var unclearRecord = RangerFavoredRules.BuildRecord(unclear);

            Check(unclearRecord.Unclear, "one pick for two slots is unclear");

            var partial = new Dictionary<string, string> { ["E0"] = "Undead", ["E1"] = "", ["T0"] = "Forest" };

            Check(RangerFavoredRules.ApplyAnswer(unclear, unclearRecord, partial, Offered, RulesGame, out _) == null,
                "under 2014 the empty slot is refused");

            var as2024 = RangerFavoredRules.ApplyAnswer(unclear, unclearRecord, partial, Offered, Rules2024, out _);

            Check(as2024 != null && as2024.Enemy[1] == "" && !as2024.HasQuestions, "under 2024 it may stay empty");
            Check(RangerFavoredRules.Decide(unclear, as2024, Rules2024) == FavoredOutcome.Automatic,
                "then the 2024 feature is given without asking");
            Check(RangerFavoredRules.Decide(unclear, as2024, RulesGame) == FavoredOutcome.Due,
                "and under 2014 the empty slot is asked later");

            var twice = GameForm(1, ["Undead"], ["Forest"]);

            twice.Members.Add((1, Enemy, "Beast"));
            Check(RangerFavoredRules.ApplyAnswer(twice, RangerFavoredRules.BuildRecord(twice),
                    new Dictionary<string, string> { ["E0"] = "" }, Offered, Rules2024, out _) == null,
                "a double must be picked again under 2024 too");
            Check(!RangerFavoredRules.MayStayEmpty(unclearRecord, "FE", Rules2024), "feat rows never stay empty");
        }

        // a feature step of one group, offering every effect in OfferedEnemies
        private static HeroUpdateStep EnemyStep(string id, string start = null, bool mayStayEmpty = false)
        {
            var step = new HeroUpdateStep { Id = id, PoolName = "Pool", MayStayEmpty = mayStayEmpty };

            step.Allowed.AddRange(OfferedEnemies);

            if (start != null)
            {
                step.Start.Add(start);
            }

            return step;
        }

        // Update Hero's draft: starting picks, another step's pick refused, the row's button, and what Finish needs
        private static void Draft()
        {
            // starting picks: the second step can't start with the first's pick, nor with one it doesn't allow
            var first = EnemyStep("E1", "Undead");
            var second = EnemyStep("E6", "Undead");
            var draft = new HeroUpdateDraft([first, second]);

            Check(draft.Picks("E1").SequenceEqual(["Undead"]), "draft: first step starts with its pick");
            Check(draft.Picks("E6").Count == 0, "draft: a starting pick held by an earlier step is left out");
            Check(draft.IsComplete("E1") && draft.StateOf("E1") == HeroUpdateDraft.State.Untouched,
                "draft: an untouched starting pick counts");
            Check(!draft.IsComplete("E6") && draft.FirstIncomplete() == second, "draft: an empty step must be picked");
            Check(new HeroUpdateDraft([EnemyStep("X", "Humanoid")]).Picks("X").Count == 0,
                "draft: a starting pick that isn't allowed is left out");

            // a full step refuses another pick; a held pick is taken back
            Check(!draft.Toggle("E1", "Beast"), "draft: a full step refuses another pick");
            Check(draft.Toggle("E1", "Undead") && draft.Picks("E1").Count == 0 && !draft.IsComplete("E1"),
                "draft: a held pick is taken back and the step needs a pick again");
            Check(draft.Toggle("E1", "Beast") && draft.IsComplete("E1"), "draft: a new pick completes the step");

            // another step's pick can't be taken, either way, and the holder keeps it
            Check(!draft.Toggle("E6", "Beast"), "draft: another step's pick is refused");
            Check(draft.Picks("E1").SequenceEqual(["Beast"]) && draft.IsComplete("E1") &&
                  draft.HolderOf(draft.Steps[0], "Beast") == "E1", "draft: the holding step keeps its pick");
            Check(draft.Toggle("E6", "Fey") && draft.FirstIncomplete() == null, "draft: a free pick, all complete");
            Check(!draft.Toggle("E1", "Fey") && draft.HolderOf(draft.Steps[0], "Fey") == "E6",
                "draft: an earlier step can't take a later step's pick either");
            Check(!draft.Toggle("E1", "Unknown"), "draft: a pick that isn't allowed is refused");

            // swapping two picks: one step lets its pick go first
            Check(draft.Toggle("E1", "Beast") && draft.Toggle("E6", "Fey") && draft.Toggle("E1", "Fey") &&
                  draft.Toggle("E6", "Beast") && draft.HolderOf(draft.Steps[0], "Fey") == "E1" &&
                  draft.HolderOf(draft.Steps[0], "Beast") == "E6", "draft: two picks swap once one is let go");

            // reserved picks
            var reserved = EnemyStep("R", "Giant");

            reserved.Reserved.Add("Giant", "Feat");
            Check(new HeroUpdateDraft([reserved]).Picks("R").Count == 0, "draft: a reserved starting pick is left out");
            Check(!new HeroUpdateDraft([reserved]).Toggle("R", "Giant"), "draft: a reserved pick can't be taken");

            // the row's button: an optional step is chosen empty; any other must be picked again
            var optional = EnemyStep("O", "Dragon", true);
            var plain = EnemyStep("P", "Fey");
            var buttons = new HeroUpdateDraft([optional, plain]);

            buttons.Clear("O");
            buttons.Clear("P");
            Check(buttons.StateOf("O") == HeroUpdateDraft.State.ChosenEmpty && buttons.IsComplete("O"),
                "draft: an optional step's button chooses empty");
            Check(!buttons.IsComplete("P") && buttons.FirstIncomplete() == plain,
                "draft: a required step's button leaves it to be picked");
            Check(new HeroUpdateDraft([EnemyStep("U", null, true)]).IsComplete("U"),
                "draft: an untouched optional step with no start counts as empty");

            // an optional step's pick stays its own: another step can't take it
            var optional2 = EnemyStep("O2", "Dragon", true);
            var taker = EnemyStep("T");
            var kept = new HeroUpdateDraft([optional2, taker]);

            Check(!kept.Toggle("T", "Dragon") && kept.IsComplete("O2") && !kept.IsComplete("T"),
                "draft: an optional step keeps its pick");
        }

        // a step of one synthetic corrector whose picks are invocation-like ids ("<prefix>.<effect>") granting effects
        private static HeroUpdateStep ChoiceStep(
            string id, string corrector, string prefix, IEnumerable<string> effects, string start = null,
            bool mayStayEmpty = false)
        {
            var step = new HeroUpdateStep
            {
                Id = id, AnswerKey = id, CorrectorKey = corrector, Title = $"Title {id}", MayStayEmpty = mayStayEmpty
            };

            foreach (var effect in effects)
            {
                step.Allowed.Add($"{prefix}.{effect}");
                step.Choices[$"{prefix}.{effect}"] = effect;
            }

            if (start != null)
            {
                step.Start.Add($"{prefix}.{start}");
            }

            return step;
        }

        // An answer with two correctors, one step taking several picks, for HeroUpdateAnswerCheck
        private static HeroUpdateAnswer TwoCorrectorAnswer(int serial, int revisionA, int revisionB)
        {
            var answer = new HeroUpdateAnswer { RestSerial = serial, Nonce = "2-7" };
            var a = new HeroUpdateAnswer.CorrectorAnswer { Key = "A", Revision = revisionA };
            var b = new HeroUpdateAnswer.CorrectorAnswer { Key = "B", Revision = revisionB };

            a.Steps.Add(("a1", ["a.Beast"]));
            b.Steps.Add(("b1", ["b.Fey", "b.Giant"]));
            answer.Correctors.Add(a);
            answer.Correctors.Add(b);

            return answer;
        }

        private sealed class TestChange(
            string key, List<string> log, bool failWrite = false, bool failPublish = false, bool failAfter = false)
            : IHeroChange
        {
            public string CorrectorKey => key;

            public void Write()
            {
                log.Add($"write {key}");

                if (failWrite)
                {
                    throw new InvalidOperationException("write");
                }
            }

            public void Publish()
            {
                log.Add($"publish {key}");

                if (failPublish)
                {
                    throw new InvalidOperationException("publish");
                }
            }

            public void AfterRefresh()
            {
                log.Add($"after {key}");

                if (failAfter)
                {
                    throw new InvalidOperationException("after");
                }
            }
        }

        private sealed class TestImage(List<string> log, bool failRestore = false) : IHeroImage
        {
            public void Restore()
            {
                log.Add("restore");

                if (failRestore)
                {
                    throw new InvalidOperationException("restore");
                }
            }
        }

        // Step 4: Update Hero's own answer format, the checks before any corrector reads it, the all-or-nothing
        // transaction and which automatic corrections a rest applies
        private static void AnswersAndTransaction()
        {
            // the format: several picks per step, an empty step, and names holding the separators
            var answer = new HeroUpdateAnswer { RestSerial = 3, Nonce = "1-42" };
            var odd = new HeroUpdateAnswer.CorrectorAnswer { Key = "K|~;=,%", Revision = 9 };

            odd.Steps.Add(("s|1", ["p~1", "p;2", "p=3"]));
            odd.Steps.Add(("s,2", []));
            answer.Correctors.Add(odd);
            answer.Correctors.Add(new HeroUpdateAnswer.CorrectorAnswer { Key = "Other", Revision = 0 });

            var read = HeroUpdateAnswer.Decode(answer.Encode(), out var error);

            Check(error == null && read != null, "answer: round trip reads");
            Check(read!.RestSerial == 3 && read.Nonce == "1-42" && read.Correctors.Count == 2,
                "answer: round trip keeps serial, nonce and correctors");
            Check(read.Corrector("K|~;=,%") is { Revision: 9 } k &&
                  k.PicksOf("s|1").SequenceEqual(["p~1", "p;2", "p=3"]) && k.PicksOf("s,2").Count == 0 &&
                  k.PicksOf("missing") == null,
                "answer: round trip keeps several picks, an empty step and escaped names");
            Check(read.Corrector("Other") is { Steps.Count: 0 }, "answer: a corrector with no steps");
            Check(read.Encode() == answer.Encode(), "answer: encoding is stable");

            Check(HeroUpdateAnswer.Decode("1|3|n|A~1~x=a|A~1~y=b", out _) == null,
                "answer: repeated corrector refused");
            Check(HeroUpdateAnswer.Decode("1|3|n|A~1~x=a;x=b", out _) == null, "answer: repeated step refused");
            Check(HeroUpdateAnswer.Decode("2|3|n|A~1~x=a", out _) == null, "answer: other format refused");
            Check(HeroUpdateAnswer.Decode("1|three|n", out _) == null, "answer: no serial refused");
            Check(HeroUpdateAnswer.Decode("1|3|n|A~x~x=a", out _) == null, "answer: bad revision refused");
            Check(HeroUpdateAnswer.Decode("1|3|n|A~1~x", out _) == null, "answer: malformed step refused");
            Check(HeroUpdateAnswer.Decode(null, out _) == null, "answer: nothing refused");

            // the membership check against two due correctors, one with a step taking two picks; both offer Fey, so
            // the session holds it only once (choice keys across correctors)
            var a1 = ChoiceStep("a1", "A", "a", ["Beast", "Fey"]);
            var b1 = ChoiceStep("b1", "B", "b", ["Fey", "Giant", "Dragon"]);

            b1.Count = 2;

            var due = new List<HeroUpdateAnswerCheck.Due>
            {
                new() { Key = "A", Revision = 4, Steps = [a1] }, new() { Key = "B", Revision = 7, Steps = [b1] }
            };

            Check(HeroUpdateAnswerCheck.Check(TwoCorrectorAnswer(5, 4, 7), 5, due) == null,
                "membership: a whole answer for two correctors accepted");
            Check(HeroUpdateAnswerCheck.Check(TwoCorrectorAnswer(4, 4, 7), 5, due) is
                    { Reason: HeroUpdateRefusal.Kind.Stale },
                "membership: an answer from another rest refused");
            Check(HeroUpdateAnswerCheck.Check(TwoCorrectorAnswer(5, 4, 6), 5, due) is
                    { Reason: HeroUpdateRefusal.Kind.Stale, StepId: "B" },
                "membership: an older revision refused, naming its corrector");

            var missingCorrector = TwoCorrectorAnswer(5, 4, 7);

            missingCorrector.Correctors.RemoveAt(1);
            Check(HeroUpdateAnswerCheck.Check(missingCorrector, 5, due) is
                    { Reason: HeroUpdateRefusal.Kind.Missing, StepId: "B" },
                "membership: a due corrector left out refused");
            Check(HeroUpdateAnswerCheck.Check(TwoCorrectorAnswer(5, 4, 7), 5, [due[0]]) is
                    { Reason: HeroUpdateRefusal.Kind.UnexpectedEntry, StepId: "B" },
                "membership: a corrector that isn't due refused");

            var missingStep = TwoCorrectorAnswer(5, 4, 7);

            missingStep.Corrector("A").Steps.Clear();
            Check(HeroUpdateAnswerCheck.Check(missingStep, 5, due) is
                    { Reason: HeroUpdateRefusal.Kind.Missing, StepId: "a1" },
                "membership: a step left out refused");

            var extraStep = TwoCorrectorAnswer(5, 4, 7);

            extraStep.Corrector("A").Steps.Add(("a9", []));
            Check(HeroUpdateAnswerCheck.Check(extraStep, 5, due) is
                    { Reason: HeroUpdateRefusal.Kind.UnexpectedEntry, StepId: "a9" },
                "membership: a step the corrector doesn't have refused");

            var shortPick = TwoCorrectorAnswer(5, 4, 7);

            shortPick.Corrector("B").Steps[0] = ("b1", ["b.Giant"]);
            Check(HeroUpdateAnswerCheck.Check(shortPick, 5, due) is
                    { Reason: HeroUpdateRefusal.Kind.Count, StepId: "b1" },
                "membership: a step taking two refuses one pick");

            var sameChoice = TwoCorrectorAnswer(5, 4, 7);

            sameChoice.Corrector("A").Steps[0] = ("a1", ["a.Fey"]);
            Check(HeroUpdateAnswerCheck.Check(sameChoice, 5, due) is
                    { Reason: HeroUpdateRefusal.Kind.TakenByStep, StepId: "b1", Detail: "b.Fey held by a1" },
                "membership: one choice from two correctors refused at the later step, naming the earlier");

            // the answer's entries in another order give the same result
            var reversed = TwoCorrectorAnswer(5, 4, 7);

            reversed.Correctors.Reverse();
            reversed.Corrector("B").Steps[0] = ("b1", ["b.Giant", "b.Fey"]);
            Check(HeroUpdateAnswerCheck.Check(reversed, 5, due) == null,
                "membership: the order of correctors and picks in the answer doesn't matter");

            // another answer applied first leaves nothing due: neither an empty answer nor the original is accepted
            Check(HeroUpdateAnswerCheck.Check(new HeroUpdateAnswer { RestSerial = 5, Nonce = "3-1" }, 5, []) is
                  { Reason: HeroUpdateRefusal.Kind.Stale },
                "membership: an empty answer with nothing due is refused, not applied as nothing");
            Check(HeroUpdateAnswerCheck.Check(TwoCorrectorAnswer(5, 4, 7), 5, []) != null,
                "membership: an answer with nothing due any more is refused");

            // settling a sender's answer: its own note first, then another winner, the freeze, the rest's end
            Check(HeroUpdateSettle.Decide("2-1", 5, null, null, false, 4) == null,
                "settle: nothing known yet leaves the answer in flight");
            Check(HeroUpdateSettle.Decide("2-1", 5, HeroUpdateOutcome.Applied, "2-1", false, 4) ==
                  HeroUpdateOutcome.Applied, "settle: the answer's own note decides");
            Check(HeroUpdateSettle.Decide("2-1", 5, null, "3-4", false, 4) == HeroUpdateOutcome.Beaten,
                "settle: another answer applied first beats it before its own note comes");
            Check(HeroUpdateSettle.Decide("2-1", 5, HeroUpdateOutcome.Beaten, "3-4", false, 4) ==
                  HeroUpdateOutcome.Beaten,
                "settle: a competing winner then its refusal at the tick reads as beaten, not refused");
            Check(HeroUpdateSettle.Decide("2-1", 5, null, null, true, 4) == HeroUpdateOutcome.Failed,
                "settle: a frozen hero fails an unsettled answer");
            Check(HeroUpdateSettle.Decide("2-1", 5, null, null, false, 5) == HeroUpdateOutcome.NotApplied,
                "settle: the rest's end before the answer ran means not applied");
            Check(HeroUpdateSettle.Decide("2-1", 5, HeroUpdateOutcome.Failed, null, false, 5) ==
                  HeroUpdateOutcome.Failed, "settle: a note written before the rest's end still decides");

            // an unreadable answer's nonce is still read, so its refusal reaches the sender
            Check(HeroUpdateAnswer.ReadNonce("1|x|2-9|A~4~broken") == "2-9" &&
                  HeroUpdateAnswer.ReadNonce("junk") == null,
                "answer: the nonce of an unreadable answer is read");

            // the transaction: everything written, then recomputed, then published, then refreshed
            var log = new List<string>();
            var result = HeroUpdateTransaction.Run(
                [new TestChange("A", log), new TestChange("B", log)],
                () =>
                {
                    log.Add("capture");

                    return new TestImage(log);
                },
                () => log.Add("recompute"),
                () => log.Add("refresh"),
                out var failure);

            Check(result == HeroUpdateTransaction.Result.Applied && failure == null &&
                  log.SequenceEqual([
                      "capture", "write A", "write B", "recompute", "publish A", "publish B", "refresh", "after A",
                      "after B"
                  ]),
                "transaction: writes, recompute, publishes, one refresh, then what follows the refresh, in order");

            // the second corrector's write fails: the first one's write is undone by the before-image, nothing is
            // published, and the hero is refreshed back to its old lists
            log.Clear();
            result = HeroUpdateTransaction.Run(
                [new TestChange("A", log), new TestChange("B", log, failWrite: true)],
                () => new TestImage(log), () => log.Add("recompute"), () => log.Add("refresh"), out failure);
            Check(result == HeroUpdateTransaction.Result.Restored && failure is InvalidOperationException &&
                  log.SequenceEqual(["write A", "write B", "restore", "refresh"]),
                "transaction: a failed write restores and publishes nothing");

            log.Clear();
            result = HeroUpdateTransaction.Run(
                [new TestChange("A", log), new TestChange("B", log, failPublish: true)],
                () => new TestImage(log), null, () => log.Add("refresh"), out _);
            Check(result == HeroUpdateTransaction.Result.Restored &&
                  log.SequenceEqual(["write A", "write B", "publish A", "publish B", "restore", "refresh"]),
                "transaction: a failed publish restores every record too");

            log.Clear();
            result = HeroUpdateTransaction.Run(
                [new TestChange("A", log)], () => new TestImage(log), () => throw new InvalidOperationException("auto"),
                () => log.Add("refresh"), out _);
            Check(result == HeroUpdateTransaction.Result.Restored && !log.Contains("publish A"),
                "transaction: a failure recomputing the auto-prepared spells restores before publishing");

            log.Clear();
            result = HeroUpdateTransaction.Run(
                [new TestChange("A", log)], () => new TestImage(log), null,
                () => throw new InvalidOperationException("refresh"), out failure);
            Check(result == HeroUpdateTransaction.Result.AppliedRefreshFailed && failure != null &&
                  log.SequenceEqual(["write A", "publish A"]),
                "transaction: a failed final refresh keeps the change and says so");

            log.Clear();
            result = HeroUpdateTransaction.Run(
                [new TestChange("A", log, failWrite: true)], () => new TestImage(log, failRestore: true), null,
                null, out failure);
            Check(result == HeroUpdateTransaction.Result.RestoreFailed && failure is AggregateException,
                "transaction: a failed restore is reported with both errors");

            // a refresh that throws after the restore leaves the hero's derived values unknown: not a clean restore
            log.Clear();
            result = HeroUpdateTransaction.Run(
                [new TestChange("A", log, failWrite: true)], () => new TestImage(log), null,
                () => throw new InvalidOperationException("refresh"), out failure);
            Check(result == HeroUpdateTransaction.Result.RestoreFailed && failure is AggregateException &&
                  !log.Contains("after A"),
                "transaction: a refresh failing after the restore is reported as a failed restore");

            log.Clear();
            result = HeroUpdateTransaction.Run(
                [new TestChange("A", log), new TestChange("B", log, failAfter: true)], () => new TestImage(log), null,
                () => log.Add("refresh"), out failure);
            Check(result == HeroUpdateTransaction.Result.AppliedRefreshFailed && failure != null &&
                  !log.Contains("restore"),
                "transaction: a failure after the refresh keeps the change and says so");

            log.Clear();
            HeroUpdateTransaction.Run(
                [new TestChange("A", log), new TestChange("B", log, failWrite: true)], () => new TestImage(log),
                null, () => log.Add("refresh"), out _);
            Check(!log.Contains("after A"), "transaction: nothing that follows the refresh runs after a restore");

            log.Clear();
            result = HeroUpdateTransaction.Run(
                [new TestChange("A", log)], () => throw new InvalidOperationException("capture"), null,
                () => log.Add("refresh"), out _);
            Check(result == HeroUpdateTransaction.Result.Restored && !log.Contains("write A"),
                "transaction: no write without a before-image");

            // automatic corrections at a rest: all together when nothing is due, none when anything is
            Check(HeroUpdateTransaction.AutomaticNow([
                    ("A", HeroUpdateEvaluation.Automatic), ("B", HeroUpdateEvaluation.InLine),
                    ("C", HeroUpdateEvaluation.Automatic)
                ]).SequenceEqual(["A", "C"]),
                "rest: every automatic correction applied together");
            Check(HeroUpdateTransaction.AutomaticNow([
                    ("A", HeroUpdateEvaluation.Automatic), ("B", HeroUpdateEvaluation.Due)
                ]).Count == 0,
                "rest: one corrector due holds back every automatic correction");
            Check(HeroUpdateTransaction.AutomaticNow([("A", HeroUpdateEvaluation.InLine)]).Count == 0,
                "rest: nothing to apply when in line");
        }

        // HeroUpdateSourceLabels: the label shapes, the ancestry lookup through feature sets, and the one definition
        // chosen for a choice several give
        private static void SourceLabels()
        {
            string Fake(string term, string[] args)
            {
                return $"{term}|{string.Join("|", args)}";
            }

            Check(HeroUpdateSourceLabels.Format(
                    new HeroUpdateSource(HeroUpdateSourceKind.Class, "Ranger", 6, "Favored Enemy"), Fake) ==
                  $"{HeroUpdateSourceLabels.LevelDetailTerm}|Ranger|6|Favored Enemy",
                "label: a Ranger slot names class, level and pool");
            Check(HeroUpdateSourceLabels.Format(
                    new HeroUpdateSource(HeroUpdateSourceKind.Subclass, "Oath of Hatred", 3, "Elevated Hate"), Fake) ==
                  $"{HeroUpdateSourceLabels.LevelDetailTerm}|Oath of Hatred|3|Elevated Hate",
                "label: a subclass level with the listing feature set");
            Check(HeroUpdateSourceLabels.Format(
                    new HeroUpdateSource(HeroUpdateSourceKind.Class, "Paladin", 2), Fake) ==
                  $"{HeroUpdateSourceLabels.LevelTerm}|Paladin|2",
                "label: a class level with no feature set");
            Check(HeroUpdateSourceLabels.Format(
                    new HeroUpdateSource(HeroUpdateSourceKind.Feat, "Expand the Hunt", detail: "Favored Enemy"),
                    Fake) == $"{HeroUpdateSourceLabels.DetailTerm}|Expand the Hunt|Favored Enemy",
                "label: the feat's step names the feat and the pool");
            Check(HeroUpdateSourceLabels.Format(
                    new HeroUpdateSource(HeroUpdateSourceKind.Feat, "Expand the Hunt"), Fake) == "Expand the Hunt",
                "label: a pick reserved by the feat names the feat alone");
            Check(HeroUpdateSourceLabels.Format(
                    new HeroUpdateSource(HeroUpdateSourceKind.Ancestry, "Marsh Halfling"), Fake) == "Marsh Halfling",
                "label: the ancestry alone");
            Check(HeroUpdateSourceLabels.Format(
                    new HeroUpdateSource(HeroUpdateSourceKind.Background, "Occultist"), Fake) == "Occultist",
                "label: the background alone");
            Check(HeroUpdateSourceLabels.Format(
                    new HeroUpdateSource(HeroUpdateSourceKind.Feature, "Terrain Affinity: Swamp"), Fake) ==
                  "Terrain Affinity: Swamp",
                "label: an unknown source is the feature's own title");

            // a race's unlocks: a set holding Swamp and another set, which lists the first back (a cycle), a direct
            // feature, and one that comes only at level 3
            var members = new Dictionary<string, string[]>
            {
                ["SetA"] = ["Swamp", "SetB"],
                ["SetB"] = ["SetA", "Deep"]
            };
            (string, int)[] unlocks = [("SetA", 1), ("Darkvision", 1), ("Late", 3)];

            IEnumerable<string> Members(string x)
            {
                return members.TryGetValue(x, out var list) ? list : [];
            }

            Check(HeroUpdateSourceLabels.Unlocks(unlocks, "Darkvision", 1, Members), "ancestry: a direct unlock");
            Check(HeroUpdateSourceLabels.Unlocks(unlocks, "Swamp", 1, Members), "ancestry: inside a feature set");
            Check(HeroUpdateSourceLabels.Unlocks(unlocks, "Deep", 1, Members), "ancestry: inside a nested set");
            Check(!HeroUpdateSourceLabels.Unlocks(unlocks, "Late", 2, Members) &&
                  HeroUpdateSourceLabels.Unlocks(unlocks, "Late", 3, Members),
                "ancestry: an unlock above the hero's level doesn't count");
            Check(!HeroUpdateSourceLabels.Unlocks(unlocks, "SpellPointsPower", 20, Members),
                "ancestry: a feature the race doesn't unlock (filed under its tag by something else)");

            Check(HeroUpdateSourceLabels.FirstByName(["InvZ", "InvA"]) == "InvA" &&
                  HeroUpdateSourceLabels.FirstByName(["InvA", "InvZ"]) == "InvA",
                "one definition for a choice, whatever the listing order");

            // the step's pick for a choice: an allowed one first, else the first by name of the picks giving it
            var twoForOne = new HeroUpdateStep { Id = "S" };

            twoForOne.Choices["InvZ"] = "Beast";
            twoForOne.Choices["InvA"] = "Beast";
            Check(twoForOne.PickOf("Beast") == "InvA", "pick for a choice: first by name when none is allowed");
            twoForOne.Allowed.Add("InvZ");
            Check(twoForOne.PickOf("Beast") == "InvZ", "pick for a choice: the allowed one");
        }

        // HeroUpdateValidation and the draft across correctors: choices keyed by what a pick gives, reserved choices,
        // prerequisites, the receiver's check of an answer on its own, swaps, and the display order
        private static void SharedValidation()
        {
            // two correctors offering the same effect through different picks: the second step can't take it
            var fighter = ChoiceStep("A", "Barbarian", "Barb", ["Dueling", "Defense"]);
            var monk = ChoiceStep("B", "Monk", "Monk", ["Dueling", "Archery"]);
            var draft = new HeroUpdateDraft([fighter, monk]);

            Check(draft.Toggle("A", "Barb.Dueling"), "cross: the first step takes Dueling");
            Check(!draft.Toggle("B", "Monk.Dueling") && draft.HeldBy(monk, "Monk.Dueling") == "Title A",
                "cross: the other corrector's step can't, and names the step holding it");

            var both = new Dictionary<string, IReadOnlyList<string>>
            {
                ["A"] = ["Barb.Dueling"], ["B"] = ["Monk.Dueling"]
            };
            var refusal = HeroUpdateValidation.Validate([fighter, monk], x => both[x]);

            Check(refusal is { StepId: "B", Reason: HeroUpdateRefusal.Kind.TakenByStep } &&
                  refusal.Detail.Contains("A"), "cross: validation refuses the later step, naming the first");

            // a choice another source holds (a Marsh Halfling's Swamp), refused by the picker, Finish's check and the
            // receiver alone; a free choice accepted
            var terrain = ChoiceStep("T0", "RangerFavored", "Inv", ["Forest", "Swamp", "Desert"]);

            terrain.Reserved["Swamp"] = "Marsh Halfling";

            var terrainDraft = new HeroUpdateDraft([terrain]);

            Check(!terrainDraft.Toggle("T0", "Inv.Swamp") &&
                  terrainDraft.HeldBy(terrain, "Inv.Swamp") == "Marsh Halfling",
                "reserved: the picker refuses it, naming its source");
            Check(HeroUpdateValidation.PicksFromAnswer([terrain], new Dictionary<string, string> { ["T0"] = "Swamp" },
                      out var swampPicks) == null &&
                  HeroUpdateValidation.Validate([terrain], x => swampPicks[x]) is
                      { Reason: HeroUpdateRefusal.Kind.Reserved },
                "reserved: an answer naming it (as the revision 8 window sends) is refused at the receiver");
            Check(HeroUpdateValidation.PicksFromAnswer([terrain], new Dictionary<string, string> { ["T0"] = "Forest" },
                      out var forestPicks) == null &&
                  HeroUpdateValidation.Validate([terrain], x => forestPicks[x]) == null,
                "reserved: a valid answer from the window is accepted");

            // the hero's own held pick isn't reserved for another source's copy, but a step's own reservation of the
            // same effect (a choice kept under D11) stays
            var reserved = new Dictionary<string, string> { ["Giant"] = "Ranger 6, Favored Enemy" };

            RangerFavoredRules.AddOtherSources(reserved,
                new Dictionary<string, string>
                {
                    ["Giant"] = "Oath of Hatred 3, Elevated Hate",
                    ["Beast"] = "Oath of Hatred 3, Elevated Hate",
                    ["Fey"] = "Oath of Hatred 3, Elevated Hate"
                }, x => x is "Giant" or "Beast");
            Check(reserved["Giant"] == "Ranger 6, Favored Enemy" && !reserved.ContainsKey("Beast") &&
                  reserved["Fey"] == "Oath of Hatred 3, Elevated Hate",
                "other sources: own reservation kept, own held pick let through, a new pick reserved");

            // prerequisites not met: refused by the picker and by validation
            var unmet = ChoiceStep("U", "X", "Inv", ["Beast", "Fey"]);

            unmet.Unmet.Add("Inv.Fey");
            Check(!new HeroUpdateDraft([unmet]).Toggle("U", "Inv.Fey"), "prerequisites: the picker refuses it");
            Check(HeroUpdateValidation.Validate([unmet], _ => ["Inv.Fey"]) is { Reason: HeroUpdateRefusal.Kind.Unmet },
                "prerequisites: validation refuses it");

            // a swap: two steps' starting picks exchanged in the answer are accepted as they end up
            var first = ChoiceStep("E0", "RangerFavored", "Inv", OfferedEnemies, "Beast");
            var second = ChoiceStep("E1", "RangerFavored", "Inv", OfferedEnemies, "Fey");
            var swap = new Dictionary<string, string> { ["E0"] = "Fey", ["E1"] = "Beast" };

            Check(HeroUpdateValidation.PicksFromAnswer([first, second], swap, out var swapPicks) == null &&
                  HeroUpdateValidation.Validate([first, second], x => swapPicks[x]) == null,
                "swap: picks exchanged between two steps are accepted");

            // the answer's own shape: an entry no step reads, a missing pick, an optional step left empty
            Check(HeroUpdateValidation.PicksFromAnswer([first], new Dictionary<string, string> { ["E9"] = "Beast" },
                    out _) is { Reason: HeroUpdateRefusal.Kind.UnexpectedEntry },
                "answer: an entry for no step is refused");
            Check(HeroUpdateValidation.PicksFromAnswer([first], new Dictionary<string, string>(), out var none) ==
                  null && HeroUpdateValidation.Validate([first], x => none[x]) is
                      { Reason: HeroUpdateRefusal.Kind.Count },
                "answer: a step with no pick is refused");

            var optional = ChoiceStep("E2", "RangerFavored", "Inv", OfferedEnemies, mayStayEmpty: true);

            Check(HeroUpdateValidation.PicksFromAnswer([optional], new Dictionary<string, string> { ["E2"] = "" },
                      out var empty) == null && HeroUpdateValidation.Validate([optional], x => empty[x]) == null,
                "answer: an optional step left empty is accepted");

            // display order: the same steps listing their choices in reverse give the same results
            var reversed = ChoiceStep("E0", "RangerFavored", "Inv", OfferedEnemies.Reverse(), "Beast");
            var reversed2 = ChoiceStep("E1", "RangerFavored", "Inv", OfferedEnemies.Reverse(), "Fey");

            foreach (var answer in new[]
                     {
                         swap, new Dictionary<string, string> { ["E0"] = "Beast", ["E1"] = "Beast" },
                         new Dictionary<string, string> { ["E0"] = "Humanoid", ["E1"] = "Fey" }
                     })
            {
                HeroUpdateValidation.PicksFromAnswer([first, second], answer, out var forward);
                HeroUpdateValidation.PicksFromAnswer([reversed, reversed2], answer, out var backward);

                Check(HeroUpdateValidation.Validate([first, second], x => forward[x])?.ToString() ==
                      HeroUpdateValidation.Validate([reversed, reversed2], x => backward[x])?.ToString(),
                    "display order never changes a result");
            }
        }

        private static int Main()
        {
            try
            {
                Slots();
                GameFormBothWays();
                From2024();
                PickerHistory();
                Elimination();
                AskFeat();
                AskFeatOneKindKnown();
                AskFeatAndRepickOfTheOtherKind();
                StepPlans();
                Doubles();
                Unclear();
                AnswerChecks();
                SavedText();
                LevelUp();
                LevelDown();
                ReviewFindings();
                Draft();
                SourceLabels();
                SharedValidation();
                AnswersAndTransaction();
            }
            catch (Exception e)
            {
                Console.WriteLine(e.Message);

                return 1;
            }

            Console.WriteLine($"RangerFavoredRulesChecks: {_count} checks passed");

            return 0;
        }
    }
}
