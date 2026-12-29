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
//   powers, so a Hunter's Mark power it gets starts full;
// - due (a choice or question open): it keeps exactly what it has, and Update Hero offers the choices; the answer
//   comes back as one ordered command (HandleAnswer) and applies the whole change at once.
// Everything here runs on every computer from game state only: the rest is the game's ordered rest command, and the
// answer is an ordered command, so all computers make the same decision. The record is saved with the hero
// (Serialize) and sent with it over the network.
internal sealed class RangerFavoredUpdate : IHeroCorrector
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

    // RulesetCharacter.ApplyRest of a real long rest, before the rest refills anything.
    public void AtLongRest(RulesetCharacterHero hero)
    {
        var state = ReadState(hero);

        if (state.RangerLevel <= 0)
        {
            return;
        }

        if (!Records.TryGetValue(hero, out var record))
        {
            record = RangerFavoredRules.BuildRecord(state);
            Records.Add(hero, record);
            Main.Info($"[HeroUpdate] {hero.Name}: Ranger record built: {record.ToText()}");
        }

        var outcome = RangerFavoredRules.Decide(state, record, _rules);

        // every evaluation raises the revision, so an answer made in an earlier rest is refused
        record.Revision++;
        record.Due = outcome == FavoredOutcome.Due;

        if (outcome == FavoredOutcome.Automatic)
        {
            Apply(hero, state, record, _rules);
            hero.RefreshAll();
        }

        Main.Info($"[HeroUpdate] {hero.Name}: Ranger {outcome} under {Describe(_rules)}");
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
    // pool invocations the level-up's picker shows for those choices. Each step is named where its choice is made
    // ("Ranger 6, Preferred Enemy", or "Expand the Hunt, Preferred Enemy" for the feat's rows), and the steps of one
    // kind are one group, so they never share a pick. The same effects granted by features other than the Ranger's
    // levels (Oath of Hatred's Elevated Hate, for one) are reserved too for new picks, as the hero would otherwise
    // hold them twice.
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
        var rangerTitle = Gui.Localize(Ranger.GuiPresentation.Title);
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
                Group = $"{Key}{kind}",
                MayStayEmpty = plan.MayStayEmpty,
                PoolName = kind == FavoredKind.Enemy
                    ? InvocationPoolTypeCustom.Pools.RangerPreferredEnemy.Name
                    : InvocationPoolTypeCustom.Pools.RangerTerrainTypeAffinity.Name,
                Title = FavoredSlot.TryParse(plan.Row, out var slot)
                    ? SlotTitle(slot, rangerTitle, poolTitle)
                    : Gui.Format("ModUi/&HeroUpdateFeatStepTitle", featTitle, poolTitle)
            };

            step.Allowed.AddRange(defs.Ordered(kind)
                .Where(plan.Allowed.Contains)
                .Select(x => defs.Invocation(kind, x)?.Name)
                .Where(x => x != null));

            if (defs.Invocation(kind, plan.Start) is { } start)
            {
                step.Start.Add(start.Name);
            }

            var reserved = plan.Reserved.ToDictionary(
                x => x.Key,
                x => x.Value is { } holder ? SlotTitle(holder, rangerTitle, poolTitle) : featTitle);

            // only for new picks: a pick the hero already holds as its own Ranger or feat choice stays on offer,
            // as the level-up's picker allows that overlap (it checks only the hero's own trained invocations), so
            // a held pick can be confirmed and the feat's question always has its held picks to choose from
            foreach (var pair in others[(int)kind].Where(x => !reserved.ContainsKey(x.Key) && !HoldsOwn(x.Key)))
            {
                reserved[pair.Key] = pair.Value;
            }

            foreach (var pair in reserved)
            {
                if (defs.Invocation(kind, pair.Key) is { } invocation)
                {
                    step.Reserved[invocation.Name] = pair.Value;
                }
            }

            steps.Add(step);
        }

        return steps;

        bool HoldsOwn(string effect)
        {
            return state.Members.Any(x => x.Effect == effect) || state.PoolEffects.Any(x => x.Effect == effect);
        }
    }

    // "Ranger 6, Preferred Enemy": where a Ranger choice was made
    private static string SlotTitle(FavoredSlot slot, string rangerTitle, string poolTitle)
    {
        return Gui.Format("ModUi/&HeroUpdateClashGroupTitle", rangerTitle, slot.Level.ToString(), poolTitle);
    }

    // The favored enemy and terrain effects the hero has from features other than its Ranger levels, by kind, each
    // with the source that grants it: the class or subclass and level whose tag holds it, with the feature set there
    // that lists it ("Oath of Hatred 3, Elevated Hate"), or the kind's own title where the source isn't a class or
    // subclass level. Trained invocations aren't in the hero's tagged features (the game adds their features when it
    // browses the hero's features, RulesetCharacterHero.EnumerateFeaturesToBrowse), so the Ranger's and Expand the
    // Hunt's picker picks aren't read here; the 2024 set's members aren't choices and are left out.
    private static Dictionary<string, string>[] OtherSourceEffects(RulesetCharacterHero hero)
    {
        var defs = Definitions;
        var result = new Dictionary<string, string>[] { [], [] };
        var owners = new Dictionary<string, (string Title, int Level)>();

        foreach (var pair in hero.ClassesAndLevels)
        {
            hero.ClassesAndSubclasses.TryGetValue(pair.Key, out var subclass);

            for (var level = 1; level <= pair.Value; level++)
            {
                owners[AttributeDefinitions.GetClassTag(pair.Key, level)] =
                    (Gui.Localize(pair.Key.GuiPresentation.Title), level);

                if (subclass)
                {
                    owners[AttributeDefinitions.GetSubclassTag(pair.Key, level, subclass)] =
                        (Gui.Localize(subclass.GuiPresentation.Title), level);
                }
            }
        }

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

                var poolTitle = Gui.Localize(defs.Pool(kind).GuiPresentation.Title);
                var set = pair.Value.OfType<FeatureDefinitionFeatureSet>()
                    .FirstOrDefault(x => x.FeatureSet.Contains(feature));
                var featureTitle = set ? set.FormatTitle() : poolTitle;

                result[(int)kind][feature.Name] = owners.TryGetValue(pair.Key, out var owner)
                    ? Gui.Format("ModUi/&HeroUpdateClashGroupTitle", owner.Title, owner.Level.ToString(),
                        featureTitle)
                    : featureTitle;
            }
        }

        return result;
    }

    // The session's answer for this corrector: each of its steps' pick by the row it answers, as the effect the chosen
    // invocation grants, or "" for a step left empty (the same answer HeroUpdateModal sends for its rows).
    public Dictionary<string, string> Answer(HeroUpdateDraft draft)
    {
        var answer = new Dictionary<string, string>();
        var database = DatabaseRepository.GetDatabase<InvocationDefinition>();

        foreach (var step in draft.Steps.Where(x => x.CorrectorKey == Key))
        {
            var pick = draft.Picks(step.Id).FirstOrDefault();

            answer[step.AnswerKey] = pick != null && database.TryGetElement(pick, out var invocation) &&
                                     invocation is InvocationDefinitionCustom { GrantedFeature: not null } custom
                ? custom.GrantedFeature.Name
                : string.Empty;
        }

        return answer;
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
                Title = Gui.Format("ModUi/&HeroUpdateClashGroupTitle",
                    Gui.Localize(Ranger.GuiPresentation.Title), twice.Slot.Level.ToString(),
                    Gui.Localize(defs.Pool(kind).GuiPresentation.Title))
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

    // The same check the command makes, run before sending, so the window can say what is wrong.
    public bool Check(RulesetCharacterHero hero, IReadOnlyDictionary<string, string> answer)
    {
        return Records.TryGetValue(hero, out var record) &&
               RangerFavoredRules.ApplyAnswer(
                   ReadState(hero), record, answer, x => Offered(x, _rules), _rules, out _) != null;
    }

    // Runs on every computer at the command's tick. Refused (false) when the record has changed since the window was
    // filled (another answer came first, a new rest, a respec) or the answer isn't valid for the hero as it is now.
    // Otherwise the record is replaced and published before the hero is changed and refreshed, so Update Hero's button
    // goes and Level Up and Level Down come back with the refresh.
    public bool HandleAnswer(RulesetCharacterHero hero, int revision, IReadOnlyDictionary<string, string> answer)
    {
        if (!Records.TryGetValue(hero, out var record) || !record.Due || record.Revision != revision)
        {
            Main.Info($"[HeroUpdate] {hero.Name}: answer for revision {revision} refused (record " +
                      $"{(record == null ? "missing" : $"revision {record.Revision}, due {record.Due}")})");

            return false;
        }

        var state = ReadState(hero);
        var result = RangerFavoredRules.ApplyAnswer(state, record, answer, x => Offered(x, _rules), _rules,
            out var reason);

        if (result == null)
        {
            Main.Info($"[HeroUpdate] {hero.Name}: answer refused: {reason}");

            return false;
        }

        var outcome = RangerFavoredRules.Decide(state, result, _rules);

        result.Due = outcome == FavoredOutcome.Due;
        Records.Remove(hero);
        Records.Add(hero, result);
        TrainNewFeatPicks(hero, record, result);

        if (outcome == FavoredOutcome.Automatic)
        {
            Apply(hero, state, result, _rules);
        }

        hero.RefreshAll();
        Main.Info($"[HeroUpdate] {hero.Name}: answer applied ({outcome}): {result.ToText()}");

        return true;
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
    internal static void OnLevelUpRecorded(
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
    internal static void AfterLevelDown(RulesetCharacterHero hero)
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
    // hero once, after publishing the record.
    private static void Apply(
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

        var powerAdded = false;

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
                    hero.UsablePowers.Add(new RulesetUsablePower(defs.Power, null, Ranger));
                    powerAdded = true;
                    break;
            }
        }

        // Hunter's Mark is prepared through the 2024 set's auto-prepared spells, which the game computes per
        // spell repertoire only when a repertoire is granted or upgraded (and at load)
        foreach (var repertoire in hero.SpellRepertoires)
        {
            hero.ComputeAutopreparedSpells(repertoire);
        }

        // a new power starts full; its number of uses follows the Ranger level (HasModifiedUses), which the game reads
        // through the 2024 set now in the hero's features
        if (powerAdded)
        {
            hero.RefreshAll();

            foreach (var power in hero.UsablePowers.Where(x => x.PowerDefinition == defs.Power))
            {
                power.remainingUses = hero.GetMaxUsesOfPower(power);
            }
        }

        Main.Info($"[HeroUpdate] {hero.Name}: removed [{string.Join(", ", remove)}], added [{string.Join(", ", add)}]");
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
    internal static void Serialize(RulesetCharacterHero hero, IElementsSerializer serializer)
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
                _invocations[(int)kind][effect] = invocation;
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
