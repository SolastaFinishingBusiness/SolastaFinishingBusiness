using System;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Subclasses;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.CharacterClassDefinitions;

namespace SolastaUnfinishedBusiness.Models;

// Brings existing Rangers in line with the 2024 Favored Enemy option at a long rest (issue #261): the game side of
// RangerFavoredRules, and the first of HeroUpdateContext's correctors.
//
// At each real long rest every Ranger the rest applies to (party heroes and guests) is read into a
// RangerFavoredState, given a record if it has none (built from what it holds and its Level Down history), and
// decided on with the rules in force when the rest started:
// - in line: nothing changes;
// - automatic (nothing to choose): its own favored grants are replaced during the rest, before the rest refills
//   powers, so a Hunter's Mark power it gets starts full (PrepareAutomatic);
// - due (a choice or question open): it keeps exactly what it has, and Update Hero offers the choices; the answer
//   comes back as one ordered command, and the change it makes (Prepare) is applied at once.
// Changes are prepared here and applied by HeroUpdateContext, together with the hero's other correctors' changes, in
// one transaction that puts the hero back as it was if any write fails.
// Everything here runs on every computer from game state only: the rest is the game's ordered rest command, and the
// answer is an ordered command, so all computers make the same decision. The record is saved with the hero
// (Serialize) and sent with it over the network.
internal sealed class RangerFavoredUpdate : IHeroCorrector, IHeroCorrectorLifecycle
{
    internal const string RecordElement = "FbRangerFavoredRecord";

    private const string ExpandTheHuntName = "FeatExpandTheHunt";
    private const string Set2024Name = "FeatureSetRangerFavoredEnemy";
    private const string PowerName = "PowerFavoredEnemyHuntersMark";

    internal static readonly RangerFavoredUpdate Instance = new();

    // A record holds only names and numbers, so it never reaches its hero (WeakKeyTable needs that).
    private static readonly WeakKeyTable<RulesetCharacterHero, RangerFavoredRecord> Records = new();

    // the definitions read and written here, found once the database is loaded
    private static Catalog _catalog;

    // the rules in force when the open long rest started, for its evaluations and its answers
    private FavoredRules _rules;

    public string Key => "RangerFavored";

    private static Catalog Definitions => _catalog ??= new Catalog();

    private static FavoredRules CurrentRules()
    {
        return new FavoredRules(
            Main.Settings.EnableRangerFavoredEnemy2024,
            Main.Settings.EnableLevelUpFeaturesSelection,
            Main.Settings.AddHumanoidFavoredEnemyToRanger);
    }

    #region The rest

    public void BeginRest()
    {
        _rules = CurrentRules();
    }

    // RulesetCharacter.ApplyRest of a real long rest, before the rest refills anything: gives a Ranger without a
    // record one, and latches the outcome of this evaluation on the record (its due state, and a new revision, so an
    // answer made in an earlier rest is refused). Changes nothing else: an automatic correction is made by
    // HeroUpdateContext through PrepareAutomatic, in one transaction with the hero's other correctors.
    public HeroUpdateEvaluation Evaluate(RulesetCharacterHero hero)
    {
        var state = ReadState(hero);

        if (state.RangerLevel <= 0)
        {
            return HeroUpdateEvaluation.InLine;
        }

        if (!Records.TryGetValue(hero, out var record))
        {
            record = RangerFavoredRules.BuildRecord(state);
            Records.Add(hero, record);
            Main.Info($"[HeroUpdate] {hero.Name}: Ranger record built: {record.ToText()}");
        }

        var outcome = RangerFavoredRules.Decide(state, record, _rules);

        record.Revision++;
        record.Due = outcome == FavoredOutcome.Due;
        Main.Info($"[HeroUpdate] {hero.Name}: Ranger {outcome} under {Describe(_rules)}");

        return outcome switch
        {
            FavoredOutcome.Automatic => HeroUpdateEvaluation.Automatic,
            FavoredOutcome.Due => HeroUpdateEvaluation.Due,
            _ => HeroUpdateEvaluation.InLine
        };
    }

    // The automatic correction for the rules of the open rest, or null when the Ranger is in line or has a choice
    // due. Worked out from the hero and its record as they are now, so it can be prepared again at an Update Hero
    // answer in the same rest, when another corrector's choice held it back at the rest itself.
    public IHeroChange PrepareAutomatic(RulesetCharacterHero hero)
    {
        if (!Records.TryGetValue(hero, out var record) || record.Due)
        {
            return null;
        }

        var state = ReadState(hero);

        if (state.RangerLevel <= 0 || RangerFavoredRules.Decide(state, record, _rules) != FavoredOutcome.Automatic)
        {
            return null;
        }

        var added = new List<RulesetUsablePower>();

        return new Change(Key, () => added.AddRange(Apply(hero, state, record, _rules)), null,
            () => FillNewPowers(hero, added));
    }

    // The record as it is now, put back by the returned action when an Update Hero transaction fails. A transaction
    // only replaces records (Change.Publish), never changes one in place, so the object itself is what was there.
    public Action CaptureRecord(RulesetCharacterHero hero)
    {
        Records.TryGetValue(hero, out var record);

        return () =>
        {
            Records.Remove(hero);

            if (record != null)
            {
                Records.Add(hero, record);
            }
        };
    }

    public bool IsDue(RulesetCharacterHero hero)
    {
        return hero != null && Records.TryGetValue(hero, out var record) && record.Due;
    }

    private static string Describe(FavoredRules rules)
    {
        return rules.Use2024 ? "2024" : rules.Picker ? "2014 picker" : "2014";
    }

    #endregion

    #region Update Hero window and answer

    public int Revision(RulesetCharacterHero hero)
    {
        return Records.TryGetValue(hero, out var record) ? record.Revision : -1;
    }

    public List<HeroUpdateRow> Rows(RulesetCharacterHero hero)
    {
        var rows = new List<HeroUpdateRow>();

        if (!Records.TryGetValue(hero, out var record) || !record.Due)
        {
            return rows;
        }

        var state = ReadState(hero);

        foreach (var key in RangerFavoredRules.AskedRows(state, record, _rules))
        {
            var kind = RangerFavoredRules.RowKind(key);
            var allowed = RangerFavoredRules.AllowedValues(state, record, key, Offered(kind, _rules));
            var row = new HeroUpdateRow
            {
                Key = key,
                Value = RangerFavoredRules.Prefill(record, key),
                Options = Definitions.Ordered(kind)
                    .Where(x => allowed.Contains(x))
                    .Select(x => (x, Definitions.Title(kind, x)))
                    .ToList()
            };

            // a slot that may stay empty offers "not chosen" first
            if (RangerFavoredRules.MayStayEmpty(record, key, _rules))
            {
                row.Options.Insert(0, (string.Empty, Gui.Localize("ModUi/&HeroUpdateNotChosen")));
            }

            if (key is "FE" or "FT")
            {
                row.Title = Gui.Localize(kind == FavoredKind.Enemy
                    ? "ModUi/&HeroUpdateFeatEnemyRow"
                    : "ModUi/&HeroUpdateFeatTerrainRow");
                row.Note = RangerFavoredRules.AskedFeatKinds(state, record).Contains(kind)
                    ? Gui.Localize("ModUi/&HeroUpdateFeatNote")
                    : FeatRepickNote(record, kind, state.RangerLevel);
            }
            else if (FavoredSlot.TryParse(key, out var slot))
            {
                row.Title = Gui.Format(kind == FavoredKind.Enemy
                    ? "ModUi/&HeroUpdateFavoredEnemyRow"
                    : "ModUi/&HeroUpdateFavoredTerrainRow", slot.Level.ToString());

                var twice = record.Doubles.FirstOrDefault(x => x.Slot.Equals(slot));

                if (twice.First != null)
                {
                    row.Note = Gui.Format("ModUi/&HeroUpdateDoubleNote",
                        Definitions.Title(kind, twice.First), Definitions.Title(kind, twice.Second));
                }
                // the note asks the player to check a guess, so a row that starts empty has nothing to check
                else if ((record.Unclear || record.AskFeat) && row.Value.Length > 0)
                {
                    row.Note = Gui.Localize("ModUi/&HeroUpdateUnclearNote");
                }
            }

            rows.Add(row);
        }

        return rows;
    }

    // The Update Hero session's steps for a Ranger with a choice due, from RangerFavoredRules.StepPlan (their order,
    // starting picks, what each may take and the picks reserved by the feat or the Ranger's other choices), as the
    // pool invocations the level-up's picker shows for those choices. Each pick's choice key is the effect its
    // invocation grants, which is also what the answer and the record name, so no two steps of the session hold one
    // effect. Each step is named where its choice is made ("Ranger 6, Favored Enemy", or "Expand the Hunt, Favored
    // Enemy" for the feat's rows), through HeroUpdateSourceLabels. The same effects granted by features other than the
    // Ranger's levels (Oath of Hatred's Elevated Hate, or a Marsh Halfling's Swamp) are reserved too for new picks, as
    // the hero would otherwise hold them twice.
    public List<HeroUpdateStep> Steps(RulesetCharacterHero hero)
    {
        var steps = new List<HeroUpdateStep>();

        if (!Records.TryGetValue(hero, out var record) || !record.Due)
        {
            return steps;
        }

        var defs = Definitions;
        var state = ReadState(hero);
        var others = OtherSourceEffects(hero);
        var rangerTitle = Ranger.FormatTitle();
        var featTitle = Gui.Localize("Feat/&FeatExpandTheHuntTitle");

        foreach (var plan in RangerFavoredRules.StepPlan(state, record, _rules, x => Offered(x, _rules),
                     defs.KindOfEffect))
        {
            var kind = plan.Kind;
            var poolTitle = Gui.Localize(defs.Pool(kind).GuiPresentation.Title);
            var step = new HeroUpdateStep
            {
                Id = $"HeroUpdate{Key}{plan.Row}",
                AnswerKey = plan.Row,
                CorrectorKey = Key,
                MayStayEmpty = plan.MayStayEmpty,
                PoolName = kind == FavoredKind.Enemy
                    ? InvocationPoolTypeCustom.Pools.RangerPreferredEnemy.Name
                    : InvocationPoolTypeCustom.Pools.RangerTerrainTypeAffinity.Name,
                Title = FavoredSlot.TryParse(plan.Row, out var slot)
                    ? SlotTitle(slot, rangerTitle, poolTitle)
                    : HeroUpdateSourceLabels.Label(
                        new HeroUpdateSource(HeroUpdateSourceKind.Feat, featTitle, detail: poolTitle))
            };

            foreach (var effect in defs.Ordered(kind).Where(plan.Allowed.Contains))
            {
                if (defs.Invocation(kind, effect) is { } invocation)
                {
                    step.Allowed.Add(invocation.Name);
                    step.Choices[invocation.Name] = effect;
                }
            }

            if (defs.Invocation(kind, plan.Start) is { } start)
            {
                step.Start.Add(start.Name);
                step.Choices[start.Name] = plan.Start;
            }

            // reserved choices by effect, the step's choice key: the feat's picks name the feat, a Ranger choice
            // without a step names its slot
            var reserved = plan.Reserved.ToDictionary(
                x => x.Key,
                x => x.Value is { } holder
                    ? SlotTitle(holder, rangerTitle, poolTitle)
                    : HeroUpdateSourceLabels.Label(new HeroUpdateSource(HeroUpdateSourceKind.Feat, featTitle)));

            RangerFavoredRules.AddOtherSources(reserved, others[(int)kind], HoldsOwn);

            foreach (var pair in reserved)
            {
                step.Reserved[pair.Key] = pair.Value;
            }

            steps.Add(step);
        }

        return steps;

        bool HoldsOwn(string effect)
        {
            return state.Members.Any(x => x.Effect == effect) || state.PoolEffects.Any(x => x.Effect == effect);
        }
    }

    // "Ranger 6, Favored Enemy": where a Ranger choice was made
    private static string SlotTitle(FavoredSlot slot, string rangerTitle, string poolTitle)
    {
        return HeroUpdateSourceLabels.Label(
            new HeroUpdateSource(HeroUpdateSourceKind.Class, rangerTitle, slot.Level, poolTitle));
    }

    // The favored enemy and terrain effects the hero has from features other than its Ranger levels, by kind, each
    // with the label of the source that grants it (HeroUpdateSourceLabels: "Oath of Hatred 3, Elevated Hate", "Marsh
    // Halfling"). Trained invocations aren't in the hero's tagged features (the game adds their features when it
    // browses the hero's features, RulesetCharacterHero.EnumerateFeaturesToBrowse), so the Ranger's and Expand the
    // Hunt's picker picks aren't read here; the 2024 set's members aren't choices and are left out.
    private static Dictionary<string, string>[] OtherSourceEffects(RulesetCharacterHero hero)
    {
        var defs = Definitions;
        var result = new Dictionary<string, string>[] { [], [] };

        hero.ClassesAndLevels.TryGetValue(Ranger, out var rangerLevel);

        var rangerTags = new HashSet<string>(Enumerable.Range(1, rangerLevel)
            .Select(x => AttributeDefinitions.GetClassTag(Ranger, x)));

        foreach (var pair in hero.ActiveFeatures)
        {
            // the Ranger's own levels are the corrector's to read (ReadState)
            if (rangerTags.Contains(pair.Key))
            {
                continue;
            }

            foreach (var feature in pair.Value)
            {
                if (defs.Set2024Members.Contains(feature) || defs.KindOfEffect(feature.Name) is not { } kind ||
                    result[(int)kind].ContainsKey(feature.Name))
                {
                    continue;
                }

                result[(int)kind][feature.Name] = HeroUpdateSourceLabels.Label(hero, pair.Key, feature);
            }
        }

        return result;
    }

    // The summary page's entries for a Ranger with a choice due:
    // - the setting: the 2024 Favored Enemy option and its value in force at this rest;
    // - added and removed: the main features the hero gains or loses, comparing the main features its own grants
    //   belong to with those the rules in force call for (the 2024 feature set, or the Favored Enemy and Favored
    //   Terrain features of the slots its Ranger level has earned). Only features with choices are listed as added,
    //   so the 2024 set, which has none, never is. The 2024 set's Hunter's Mark power and its loose members belong
    //   to that set, so they aren't listed apart;
    // - clash: each level holding two choices (from before 1.21.0), the first kept and the second cancelled, as the
    //   first is where that level's step starts.
    // Main features are compared rather than single grants, so a choice that is only made again (a level's double,
    // or a choice asked to be confirmed) is no gain or loss: a Favored Enemy feature the hero keeps is under neither
    // header, and a double shows only under Clash.
    // Picks of Expand the Hunt are asked about in their own steps; the feat isn't added or removed, so it isn't here.
    public void Summarize(RulesetCharacterHero hero, HeroUpdateSummary summary)
    {
        if (!Records.TryGetValue(hero, out var record) || !record.Due)
        {
            return;
        }

        var defs = Definitions;
        var state = ReadState(hero);

        summary.Settings.Add((
            Gui.Localize("ModUi/&EnableRangerFavoredEnemy2024"),
            Gui.Localize(_rules.Use2024 ? "ModUi/&HeroUpdateSettingOn" : "ModUi/&HeroUpdateSettingOff")));

        foreach (var twice in record.Doubles)
        {
            var kind = twice.Slot.Kind;
            var group = new HeroUpdateSummary.ClashGroup
            {
                Title = SlotTitle(twice.Slot, Ranger.FormatTitle(), Gui.Localize(defs.Pool(kind).GuiPresentation.Title))
            };

            group.Lines.Add((defs.Title(kind, twice.First), EffectDescription(kind, twice.First), true));
            group.Lines.Add((defs.Title(kind, twice.Second), EffectDescription(kind, twice.Second), false));
            summary.Clashes.Add(group);
        }

        // the main features held, in a fixed order: the 2024 set, then Favored Enemy, then Favored Terrain
        var held = new List<FeatureDefinition>();

        foreach (var grant in RangerFavoredRules.ActualGrants(state, record))
        {
            switch (grant.Form)
            {
                case 'S' or 'X':
                    AddMain(held, defs.Set2024);
                    break;
                case 'M' or 'P' or 'I':
                    AddMain(held, defs.Pool(grant.Kind));
                    break;
            }
        }

        var target = new List<FeatureDefinition>();

        if (state.RangerLevel > 0)
        {
            if (_rules.Use2024)
            {
                AddMain(target, defs.Set2024);
            }
            else
            {
                foreach (var slot in RangerFavoredRules.EarnedSlots(state.RangerLevel))
                {
                    AddMain(target, defs.Pool(slot.Kind));
                }
            }
        }

        foreach (var feature in target.Where(x => !held.Contains(x) && x != defs.Set2024))
        {
            HeroUpdateSummary.AddOnce(summary.Added, feature);
        }

        foreach (var feature in held.Where(x => !target.Contains(x)))
        {
            HeroUpdateSummary.AddOnce(summary.Removed, feature);
        }
    }

    private static void AddMain(List<FeatureDefinition> features, FeatureDefinition feature)
    {
        if (feature && !features.Contains(feature))
        {
            features.Add(feature);
        }
    }

    // a choice's own description: its invocation's, the text the level-up's picker shows for it
    private static string EffectDescription(FavoredKind kind, string effect)
    {
        return Definitions.Invocation(kind, effect) is { } invocation
            ? Gui.Localize(invocation.GuiPresentation.Description)
            : string.Empty;
    }

    // The note on a feat row picked again: which Ranger choice the feat's pick was, and at which Ranger level.
    private static string FeatRepickNote(RangerFavoredRecord record, FavoredKind kind, int rangerLevel)
    {
        var slot = RangerFavoredRules.EarnedSlots(rangerLevel)
            .FirstOrDefault(x => x.Kind == kind && RangerFavoredRules.IsClaimedByFeat(record, x));

        return Gui.Format("ModUi/&HeroUpdateFeatOverlapNote",
            Definitions.Title(kind, record.Get(slot)), slot.Level.ToString());
    }

    // The change an Update Hero answer makes for this corrector, or null with the reason when the Ranger's own rules
    // refuse it (RangerFavoredRules.ApplyAnswer: the rows asked, the values each may take, D5 and D11). The shared
    // checks (rest, revision, step membership, HeroUpdateValidation) have already passed. Each step takes one pick,
    // read back into the row form the rules use: the row's answer key, holding the effect the pick's invocation
    // grants (HeroUpdateStep.ChoiceOf), or "" for a step left empty. Nothing changes until the transaction runs the
    // change: it trains the feat's new picks, brings the grants in line where the answer leaves nothing due, then
    // publishes the new record, which clears the due state. Run with nothing changed, it is the check the sender makes
    // before sending.
    public IHeroChange Prepare(
        RulesetCharacterHero hero,
        IReadOnlyList<HeroUpdateStep> steps,
        HeroUpdateAnswer.CorrectorAnswer answer,
        out string reason)
    {
        reason = null;

        if (!Records.TryGetValue(hero, out var record) || !record.Due || record.Revision != answer.Revision)
        {
            reason = $"record {(record == null ? "missing" : $"revision {record.Revision}, due {record.Due}")}";

            return null;
        }

        var rows = new Dictionary<string, string>();

        foreach (var step in steps)
        {
            var picks = answer.PicksOf(step.Id) ?? [];

            if (picks.Count > 1)
            {
                reason = $"{step.Id}: {picks.Count} picks for one choice";

                return null;
            }

            rows[step.AnswerKey] = picks.Count == 0 ? string.Empty : step.ChoiceOf(picks[0]);
        }

        var state = ReadState(hero);
        var result = RangerFavoredRules.ApplyAnswer(state, record, rows, x => Offered(x, _rules), _rules, out reason);

        if (result == null)
        {
            return null;
        }

        var outcome = RangerFavoredRules.Decide(state, result, _rules);

        result.Due = outcome == FavoredOutcome.Due;

        var added = new List<RulesetUsablePower>();

        return new Change(Key,
            () =>
            {
                TrainNewFeatPicks(hero, record, result);

                if (outcome == FavoredOutcome.Automatic)
                {
                    added.AddRange(Apply(hero, state, result, _rules));
                }
            },
            () =>
            {
                Records.Remove(hero);
                Records.Add(hero, result);
                Main.Info($"[HeroUpdate] {hero.Name}: Ranger answer applied ({outcome}): {result.ToText()}");
            },
            () => FillNewPowers(hero, added));
    }

    // A power Apply added starts full. The game creates a usable power with no uses left, and its number of uses
    // follows the Ranger level (HasModifiedUses), read through the 2024 set in the hero's features, so it is filled
    // only after the transaction's one refresh has brought the power's maximum up to date.
    private static void FillNewPowers(RulesetCharacterHero hero, List<RulesetUsablePower> added)
    {
        foreach (var power in added.Where(x => hero.UsablePowers.Contains(x)))
        {
            power.remainingUses = hero.GetMaxUsesOfPower(power);
        }
    }

    // A prepared change: what it writes to the hero, how it publishes its record (null when the record stays), and
    // what it sets once the hero is refreshed (null when nothing)
    private sealed class Change(string key, Action write, Action publish, Action afterRefresh) : IHeroChange
    {
        public string CorrectorKey => key;

        public void Write()
        {
            write();
        }

        public void Publish()
        {
            publish?.Invoke();
        }

        public void AfterRefresh()
        {
            afterRefresh?.Invoke();
        }
    }

    // A feat pick the answer gave Expand the Hunt in place of a Ranger choice is trained as an invocation, and recorded
    // against the level that added the feat, so a Level Down that undoes the feat takes it away again. The replaced
    // pick stays trained where the Ranger's choice is in the picker's form, and Apply turns it into the game's form
    // otherwise. Picks the hero already holds (an answer saying which picks are the feat's) change nothing.
    private static void TrainNewFeatPicks(
        RulesetCharacterHero hero, RangerFavoredRecord before, RangerFavoredRecord after)
    {
        var feat = hero.TrainedFeats.FirstOrDefault(x => x.Name == ExpandTheHuntName);

        foreach (var effect in after.FeatEffects.Where(x => !before.FeatEffects.Contains(x)))
        {
            if (Definitions.KindOfEffect(effect) is not { } kind ||
                Definitions.Invocation(kind, effect) is not { } invocation ||
                !FeatureDefinitionGrantInvocations.AddInvocation(hero, invocation))
            {
                continue;
            }

            if (feat != null)
            {
                LevelDownContext.RecordGrantedInvocation(hero, feat, invocation);
            }

            Main.Info($"[HeroUpdate] {hero.Name}: {ExpandTheHuntName} now picks {effect}");
        }
    }

    // The choices the rules offer for a new pick of this kind: every enemy family but Humanoid unless it is offered,
    // and every terrain.
    private static IEnumerable<string> Offered(FavoredKind kind, FavoredRules rules)
    {
        return Definitions.Ordered(kind).Where(x => kind == FavoredKind.Terrain || rules.Humanoid ||
                                                    x != CommonBuilders.AdditionalDamageMarshalFavoredEnemyHumanoid
                                                        .Name);
    }

    #endregion

    #region Level-up, Level Down

    // LevelDownContext.RecordLevelUp, once a level-up is finalized and recorded: a Ranger with a record remembers
    // the choice that level made and the picks Expand the Hunt brought or took. A Ranger without a record is left
    // alone; its first rest reads its history.
    public void OnLevelUpRecorded(
        RulesetCharacterHero hero,
        CharacterClassDefinition gainedClass,
        int classLevel,
        IEnumerable<FeatDefinition> featsAdded,
        IEnumerable<FeatDefinition> featsRemoved,
        IEnumerable<InvocationDefinition> invocationsAdded)
    {
        if (!Records.TryGetValue(hero, out var record))
        {
            return;
        }

        var step = ToStep(gainedClass, classLevel, featsAdded, featsRemoved, invocationsAdded);

        RangerFavoredRules.RecordLevelUp(ReadState(hero), record, step);
        Main.Info($"[HeroUpdate] {hero.Name}: level-up recorded: {record.ToText()}");
    }

    // LevelDownContext.LevelDown, after the level's own changes are undone and its class level removed, before the
    // hero's invocations and powers are rebuilt from its lists: forgets the choices above the new Ranger level and
    // fixes the trained picker invocations to match (GrantInvocations then rebuilds the runtime ones).
    public void AfterLevelDown(RulesetCharacterHero hero)
    {
        if (!Records.TryGetValue(hero, out var record))
        {
            return;
        }

        var (result, remove, add) =
            RangerFavoredRules.AfterLevelDown(ReadState(hero), record, Definitions.KindOfEffect);

        foreach (var (kind, effect) in remove)
        {
            if (Definitions.Invocation(kind, effect) is { } invocation)
            {
                hero.TrainedInvocations.Remove(invocation);
            }
        }

        foreach (var (kind, effect) in add)
        {
            if (Definitions.Invocation(kind, effect) is { } invocation && !hero.TrainedInvocations.Contains(invocation))
            {
                hero.TrainedInvocations.Add(invocation);
            }
        }

        Records.Remove(hero);

        if (result != null)
        {
            Records.Add(hero, result);
        }

        Main.Info($"[HeroUpdate] {hero.Name}: Level Down: {result?.ToText() ?? "no Ranger level left, record dropped"}");
    }

    // A respec makes a new hero object (ToolsContext.FinalizeRespec), which has no record, while the old one keeps its
    // own until it is collected. Both are dropped here, so neither can be read for the rebuilt hero: the first rest of
    // the new hero reads its history as it is.
    public void Forget(RulesetCharacterHero hero)
    {
        if (Records.TryGetValue(hero, out _))
        {
            Records.Remove(hero);
            Main.Info($"[HeroUpdate] {hero.Name}: respec, Ranger record dropped");
        }
    }

    #endregion

    #region Reading and changing a hero

    private static RangerFavoredState ReadState(RulesetCharacterHero hero)
    {
        var defs = Definitions;
        var state = new RangerFavoredState();

        hero.ClassesAndLevels.TryGetValue(Ranger, out state.RangerLevel);

        for (var level = 1; level <= state.RangerLevel; level++)
        {
            if (!hero.ActiveFeatures.TryGetValue(AttributeDefinitions.GetClassTag(Ranger, level), out var features))
            {
                continue;
            }

            foreach (var feature in features)
            {
                if (feature == defs.Set2024)
                {
                    state.Set2024Levels.Add(level);
                }
                else if (defs.Set2024Members.Contains(feature))
                {
                    state.Loose2024.Add((level, feature.Name));
                }
                else if (defs.KindOfPool(feature) is { } poolKind)
                {
                    // a pool feature counts only at its own levels; anywhere else it is no Ranger choice
                    if (RangerFavoredRules.Levels(poolKind).Contains(level))
                    {
                        state.PoolMarkers.Add((level, poolKind));
                    }
                }
                else if (defs.KindOfEffect(feature.Name) is { } kind && RangerFavoredRules.Levels(kind).Contains(level))
                {
                    state.Members.Add((level, kind, feature.Name));
                }
            }
        }

        foreach (var invocation in hero.TrainedInvocations)
        {
            if (defs.KindOfInvocation(invocation) is { } kind)
            {
                state.PoolEffects.Add((kind, invocation.GrantedFeature.Name));
            }
        }

        state.HasFeat = hero.TrainedFeats.Any(x => x.Name == ExpandTheHuntName);
        state.HasPower = hero.UsablePowers.Any(x => x.PowerDefinition == defs.Power);

        var history = LevelDownContext.EnumerateLevelChanges(hero);

        if (history != null)
        {
            state.History = history
                .Select(x => ToStep(x.Class, x.ClassLevel, x.FeatsAdded, x.FeatsRemoved, x.InvocationsAdded))
                .ToList();
        }

        return state;
    }

    private static FavoredHistoryStep ToStep(
        CharacterClassDefinition gainedClass,
        int classLevel,
        IEnumerable<FeatDefinition> featsAdded,
        IEnumerable<FeatDefinition> featsRemoved,
        IEnumerable<InvocationDefinition> invocationsAdded)
    {
        var step = new FavoredHistoryStep
        {
            RangerLevel = gainedClass == Ranger ? classLevel : 0,
            FeatAdded = featsAdded.Any(x => x.Name == ExpandTheHuntName),
            FeatRemoved = featsRemoved.Any(x => x.Name == ExpandTheHuntName)
        };

        foreach (var invocation in invocationsAdded)
        {
            if (Definitions.KindOfInvocation(invocation) is { } kind)
            {
                step.EffectsAdded.Add((kind, invocation.GrantedFeature.Name));
            }
        }

        return step;
    }

    // Turns the hero's own favored grants into the target. The plan is worked out from the state read before
    // anything changes, so no list is changed while it is being looped over. A grant another owner needs is never
    // among the actual grants (the feat's picks are left out of them), so it isn't removed. The caller refreshes the
    // hero once, after publishing the record; the powers added are returned for filling after that refresh
    // (FillNewPowers). The hero isn't refreshed here: a refresh in the middle of a transaction would show listeners a
    // half-changed hero, and the game's RefreshAll leaves its guard set when it throws.
    private static List<RulesetUsablePower> Apply(
        RulesetCharacterHero hero, RangerFavoredState state, RangerFavoredRecord record, FavoredRules rules)
    {
        var defs = Definitions;
        var (remove, add) = RangerFavoredRules.Plan(
            RangerFavoredRules.ActualGrants(state, record),
            RangerFavoredRules.TargetGrants(state.RangerLevel, record, rules));

        foreach (var grant in remove)
        {
            switch (grant.Form)
            {
                case 'M':
                    RemoveFromTag(hero, grant.Level, defs.Effect(grant.Kind, grant.Name));
                    break;
                case 'P':
                    RemoveFromTag(hero, grant.Level, defs.Pool(grant.Kind));
                    break;
                case 'S':
                    RemoveFromTag(hero, grant.Level, defs.Set2024);
                    break;
                case 'X':
                    RemoveFromTag(hero, grant.Level, defs.Set2024Members.FirstOrDefault(x => x.Name == grant.Name));
                    break;
                case 'I' when defs.Invocation(grant.Kind, grant.Name) is { } invocation:
                    FeatureDefinitionGrantInvocations.RemoveInvocation(hero, invocation);
                    break;
                case 'H':
                    hero.UsablePowers.RemoveAll(x => x.PowerDefinition == defs.Power);
                    break;
            }
        }

        var added = new List<RulesetUsablePower>();

        foreach (var grant in add)
        {
            switch (grant.Form)
            {
                case 'M':
                    AddToTag(hero, grant.Level, defs.Effect(grant.Kind, grant.Name));
                    break;
                case 'P':
                    AddToTag(hero, grant.Level, defs.Pool(grant.Kind));
                    break;
                case 'S':
                    AddToTag(hero, grant.Level, defs.Set2024);
                    break;
                case 'I' when defs.Invocation(grant.Kind, grant.Name) is { } invocation:
                    FeatureDefinitionGrantInvocations.AddInvocation(hero, invocation);
                    break;
                case 'H':
                    var power = new RulesetUsablePower(defs.Power, null, Ranger);

                    hero.UsablePowers.Add(power);
                    added.Add(power);
                    break;
            }
        }

        // Hunter's Mark is prepared through the 2024 set's auto-prepared spells, which the transaction recomputes once
        // after every corrector's writes (HeroUpdateContext.RecomputeAutoPreparedSpells)

        Main.Info($"[HeroUpdate] {hero.Name}: removed [{string.Join(", ", remove)}], added [{string.Join(", ", add)}]");

        return added;
    }

    private static void RemoveFromTag(RulesetCharacterHero hero, int level, FeatureDefinition feature)
    {
        var tag = AttributeDefinitions.GetClassTag(Ranger, level);

        if (feature != null && hero.ActiveFeatures.TryGetValue(tag, out var features))
        {
            features.Remove(feature);
        }
    }

    private static void AddToTag(RulesetCharacterHero hero, int level, FeatureDefinition feature)
    {
        if (feature == null)
        {
            return;
        }

        var tag = AttributeDefinitions.GetClassTag(Ranger, level);

        if (!hero.ActiveFeatures.TryGetValue(tag, out var features))
        {
            features = [];
            hero.ActiveFeatures.Add(tag, features);
        }

        features.Add(feature);
    }

    #endregion

    #region Saving

    // The record as the hero's last element (after the Channel Divinity counts). On disk it is written only for a
    // hero that has one and read only when the next element has its name, so saves without it read as "never
    // processed" and nothing else is consumed; the game without the mod skips it. Over the network it is always
    // written and read by position, an empty text meaning no record.
    public void Serialize(RulesetCharacterHero hero, IElementsSerializer serializer)
    {
        if (serializer is not BinarySerializer binary)
        {
            return;
        }

        if (serializer.Mode == Serializer.SerializationMode.Write)
        {
            Records.TryGetValue(hero, out var record);

            if (binary.persistentContext && record == null)
            {
                return;
            }

            binary.SerializeElement(RecordElement, record?.ToText() ?? string.Empty);

            return;
        }

        // the hero object may have been read before (the character pool): what is read now replaces it
        Records.Remove(hero);

        if (binary.persistentContext && !LevelDownContext.IsNextElement(binary, RecordElement))
        {
            return;
        }

        var read = RangerFavoredRecord.FromText(binary.SerializeElement(RecordElement, string.Empty));

        if (read != null)
        {
            Records.Add(hero, read);
        }
    }

    #endregion

    // The definitions involved, by name and kind. Effects and their invocations come from the two Ranger pools'
    // invocations (RulesContext builds one per game choice, Humanoid included), so an effect chosen in either form
    // is known whatever the settings at startup.
    private sealed class Catalog
    {
        private readonly Dictionary<string, FeatureDefinition>[] _effects = [[], []];
        private readonly Dictionary<string, InvocationDefinitionCustom>[] _invocations = [[], []];
        private readonly List<string>[] _ordered = [[], []];

        internal readonly FeatureDefinitionPower Power;
        internal readonly FeatureDefinition Set2024;
        internal readonly HashSet<FeatureDefinition> Set2024Members = [];

        internal Catalog()
        {
            foreach (var invocation in DatabaseRepository.GetDatabase<InvocationDefinition>()
                         .OfType<InvocationDefinitionCustom>())
            {
                if (KindOfInvocation(invocation) is not { } kind)
                {
                    continue;
                }

                var effect = invocation.GrantedFeature.Name;

                _effects[(int)kind][effect] = invocation.GrantedFeature;

                // where two invocations grant one effect, the one first by name stands for it, whatever order the
                // database lists them in, so every computer maps an effect to the same invocation
                if (!_invocations[(int)kind].TryGetValue(effect, out var known) ||
                    HeroUpdateSourceLabels.FirstByName([known.Name, invocation.Name]) == invocation.Name)
                {
                    _invocations[(int)kind][effect] = invocation;
                }
            }

            foreach (var kind in RangerFavoredRules.Kinds)
            {
                _ordered[(int)kind].AddRange(_effects[(int)kind].Keys
                    .OrderBy(x => Title(kind, x), StringComparer.CurrentCulture));
            }

            Api.DatabaseHelper.TryGetDefinition<FeatureDefinitionFeatureSet>(Set2024Name, out var set);
            Api.DatabaseHelper.TryGetDefinition(PowerName, out Power);
            Set2024 = set;

            if (set != null)
            {
                Set2024Members.UnionWith(set.FeatureSet);
            }
        }

        internal FavoredKind? KindOfInvocation(InvocationDefinition invocation)
        {
            if (invocation is not InvocationDefinitionCustom { GrantedFeature: not null } custom)
            {
                return null;
            }

            if (custom.PoolType == InvocationPoolTypeCustom.Pools.RangerPreferredEnemy)
            {
                return FavoredKind.Enemy;
            }

            return custom.PoolType == InvocationPoolTypeCustom.Pools.RangerTerrainTypeAffinity
                ? FavoredKind.Terrain
                : null;
        }

        internal FavoredKind? KindOfEffect(string name)
        {
            return _effects[0].ContainsKey(name) ? FavoredKind.Enemy :
                _effects[1].ContainsKey(name) ? FavoredKind.Terrain : null;
        }

        internal FavoredKind? KindOfPool(FeatureDefinition feature)
        {
            return feature == RulesContext.InvocationPoolRangerPreferredEnemy ? FavoredKind.Enemy :
                feature == RulesContext.InvocationPoolRangerTerrainType ? FavoredKind.Terrain : null;
        }

        internal FeatureDefinition Pool(FavoredKind kind)
        {
            return kind == FavoredKind.Enemy
                ? RulesContext.InvocationPoolRangerPreferredEnemy
                : RulesContext.InvocationPoolRangerTerrainType;
        }

        internal FeatureDefinition Effect(FavoredKind kind, string name)
        {
            return _effects[(int)kind].TryGetValue(name, out var effect) ? effect : null;
        }

        internal InvocationDefinitionCustom Invocation(FavoredKind kind, string name)
        {
            return _invocations[(int)kind].TryGetValue(name, out var invocation) ? invocation : null;
        }

        internal List<string> Ordered(FavoredKind kind)
        {
            return _ordered[(int)kind];
        }

        // the name a player knows the choice by: the invocation's title ("Favored Enemy: Beasts" and the like)
        internal string Title(FavoredKind kind, string name)
        {
            return Invocation(kind, name) is { } invocation ? Gui.Localize(invocation.GuiPresentation.Title) : name;
        }
    }
}
