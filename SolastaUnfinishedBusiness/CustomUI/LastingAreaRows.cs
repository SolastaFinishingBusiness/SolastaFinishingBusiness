using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using I2.Loc;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.Models;
using SolastaUnfinishedBusiness.Patches;
using UnityEngine;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     Builds the texts that describe one lasting area in its hover panel: who cast it, who it affects, its
///     terrain, when it triggers, one sentence for what it does to a creature in it (its damage and conditions,
///     with the saving throw that halves or negates them), and the description of each condition that sentence
///     names without saying what it does. Every value comes from the active effect itself; nothing is worked out
///     for a particular target (resistances, a target's save bonus, effects the caster shapes around allies).
/// </summary>
internal static class LastingAreaRows
{
    // how long a built text is reused before its values are read again (caster known, side, level-based numbers)
    private const float RefreshSeconds = 0.5f;

    internal const string AllyColour = "#5FD068";
    internal const string EnemyColour = "#F05A50";

    // The panels' font sizes in points, read from the game's tooltip prefabs by SetTextSizes; 0 leaves a text at
    // its label's own size. TitleSize: the area's name, as large as a creature's name in its hover tooltip.
    // BodySize: the values and condition boxes of the detailed view, at the game's description text size like the
    // "Cast by" subtitle.
    private static float _titleSize;

    internal static float BodySize { get; private set; }

    /// <summary>
    ///     Reads the font sizes of the panel texts from the game's tooltip prefabs:
    ///     <list type="bullet">
    ///         <item>
    ///             the title takes the size of the name in a tooltip header part (TooltipFeatureHeader's title, the
    ///             line that names a hovered creature; every header prefab of the game gives it 20 points, the
    ///             monster header shrinking it only when a name doesn't fit);
    ///         </item>
    ///         <item>
    ///             the values and box texts take the heading label's size, the game's description text size (the
    ///             condition tooltip's description text, 17 points), which the "Cast by" subtitle is written at.
    ///         </item>
    ///     </list>
    ///     The labels the sizes are read from carry the game's label styles, which set the same sizes when a copy
    ///     wakes (GuiStyleEnforcer.ApplyStyles), so the prefab values are the sizes seen on screen. A size that
    ///     can't be read stays 0, and that text keeps its label's own size.
    /// </summary>
    internal static void SetTextSizes(GuiManager gui, GameObject headingPrefab)
    {
        _titleSize = 0f;
        BodySize = 0f;

        if (headingPrefab &&
            headingPrefab.TryGetComponent<TooltipFeatureDescription>(out var heading) &&
            heading.DescriptionLabel &&
            heading.DescriptionLabel.TryGetComponent<TMPro.TMP_Text>(out var headingText))
        {
            BodySize = headingText.fontSize;
        }

        foreach (var tooltipClass in gui.tooltipClassDefinitions.Values)
        {
            foreach (var feature in tooltipClass.tooltipFeatures)
            {
                if (!feature.featurePrefab ||
                    !feature.featurePrefab.TryGetComponent<TooltipFeatureHeader>(out var header) ||
                    !header.titleLabel ||
                    !header.titleLabel.TryGetComponent<TMPro.TMP_Text>(out var titleText))
                {
                    continue;
                }

                // an auto-sized title is drawn at its largest size whenever the name fits
                _titleSize = titleText.enableAutoSizing ? titleText.fontSizeMax : titleText.fontSize;

                return;
            }
        }
    }

    private static readonly List<string> Parts = [];
    private static readonly List<string> SaveParts = [];
    private static readonly List<FeatureDefinition> Features = [];

    /// <summary>
    ///     Brings the area's cached text up to date: built again when its cells were worked out again, and otherwise
    ///     at most every half second. <see cref="LastingAreaContext.Entry.RowsSerial" /> goes up only when the text
    ///     really changed, so the panels can tell cheaply whether what they show is still right.
    /// </summary>
    internal static void Refresh(LastingAreaContext.Entry entry)
    {
        var now = Time.unscaledTime;

        if (entry.RowsSignature != null &&
            entry.RowsVersion == entry.Version &&
            now - entry.RowsTime < RefreshSeconds)
        {
            return;
        }

        entry.RowsVersion = entry.Version;
        entry.RowsTime = now;

        var title = FormatTitle(entry.Effect);
        var detail = BuildDetail(entry, out var damaging);
        var signature = detail.Signature();

        if (title == entry.RowsTitle && signature == entry.RowsSignature && damaging == entry.RowsDamaging)
        {
            return;
        }

        entry.RowsTitle = title;
        entry.RowsDetail = detail;
        entry.RowsSignature = signature;
        entry.RowsDamaging = damaging;
        entry.RowsSerial++;
    }

    /// <summary>
    ///     Appends the text of an area panel's heading part: the area's title in bold, in its caster's side colour
    ///     (<see cref="SideColour" />) or the game's highlight colour, then, in the full view, the "Cast by" subtitle
    ///     on a line of its own. The rest of the full view is drawn by <see cref="LastingAreaDetailPart" /> from
    ///     <see cref="LastingAreaContext.Entry.RowsDetail" />.
    /// </summary>
    internal static void AppendBlock(StringBuilder text, LastingAreaContext.Hit hit, bool full)
    {
        var entry = hit.Entry;
        var title = hit.Band ? Gui.Format("UI/&LastingAreaDamagingSide", entry.RowsTitle) : entry.RowsTitle;
        var colour = SideColour(entry);

        text.Append("<b>");

        // the title at a creature name's size, larger than the heading label's own (SetTextSizes)
        if (_titleSize > 0f)
        {
            text.Append("<size=").Append(_titleSize.ToString("0.##", CultureInfo.InvariantCulture)).Append('>');
        }

        if (colour != null)
        {
            text.Append("<color=").Append(colour).Append('>').Append(title).Append("</color>");
        }
        else
        {
            text.Append(Gui.Highlight(title));
        }

        if (_titleSize > 0f)
        {
            text.Append("</size>");
        }

        text.Append("</b>");

        if (full && !string.IsNullOrEmpty(entry.RowsDetail?.CastBy))
        {
            // at the heading label's own size, which the detail part's values and boxes use too (BodySize)
            text.Append('\n').Append(entry.RowsDetail.CastBy);
        }
    }

    /// <summary>
    ///     The colour of the side of the area's caster as hex: green for a caster on the player's side (party
    ///     members, guests and allies are all Side.Ally), red for an enemy (whether or not the party knows who it
    ///     is), null for a neutral caster or an area without one (a trap), which keep the game's colours.
    /// </summary>
    internal static string SideColour(LastingAreaContext.Entry entry)
    {
        return SideFamily(entry) switch
        {
            LastingAreaColourRules.Family.Ally => AllyColour,
            LastingAreaColourRules.Family.Enemy => EnemyColour,
            _ => null
        };
    }

    /// <summary>
    ///     The area's own colour as hex (<see cref="LastingAreaContext.AreaColour" />), shared by its outline and its
    ///     panel's side marks: a shade of its caster's side family, the neutral family for a neutral caster or an
    ///     area without one.
    /// </summary>
    internal static string AreaColour(LastingAreaContext.Entry entry)
    {
        return LastingAreaContext.AreaColour(entry, SideFamily(entry));
    }

    // the colour family of the side of the area's caster: Ally for a caster on the player's side, Enemy for an
    // enemy, Neutral for a neutral caster or an area without one (an environment effect such as a trap)
    private static LastingAreaColourRules.Family SideFamily(LastingAreaContext.Entry entry)
    {
        if (entry.Effect is RulesetEffectEnvironment ||
            !LastingAreaContext.TryGetCaster(entry.Effect, out var casterActor, out _) ||
            casterActor == null)
        {
            return LastingAreaColourRules.Family.Neutral;
        }

        return casterActor.Side switch
        {
            Side.Ally => LastingAreaColourRules.Family.Ally,
            Side.Enemy => LastingAreaColourRules.Family.Enemy,
            _ => LastingAreaColourRules.Family.Neutral
        };
    }

    private static string FormatTitle(RulesetEffect effect)
    {
        var presentation = effect.SourceDefinition ? effect.SourceDefinition.GuiPresentation : null;
        var title = presentation != null && !string.IsNullOrEmpty(presentation.Title)
            ? Gui.Localize(presentation.Title)
            : null;

        return string.IsNullOrEmpty(title) ? effect.Name : title;
    }

    /// <summary>
    ///     Works out the texts of the area's detailed panel. A condition's name is written in the combat log's
    ///     colour for its type (<see cref="ConditionColour" />), in the effect sentence and in its box alike.
    /// </summary>
    private static LastingAreaDetail BuildDetail(LastingAreaContext.Entry entry, out bool damaging)
    {
        var detail = new LastingAreaDetail();
        var effect = entry.Effect;
        var description = effect.EffectDescription;
        var triggers = LastingAreaContext.OngoingTriggersOf(entry);
        // forms are applied again only on the listed triggers; an area that only carries terrain applied its other
        // forms at the cast, so they are neither shown nor counted as harmful
        var ongoing = !entry.TopologyOnly && triggers != RecurrentEffect.No;

        LastingAreaContext.TryGetCaster(effect, out var casterActor, out var caster);

        var casterCharacter = casterActor as RulesetCharacter;
        // RulesetImplementationManager.TryRollSavingThrow rolls nothing for a target on the caster's side when the
        // effect switches saves off for allies (IL_0151-0160): the forms then apply as if no save existed. The
        // panels are read by the party, so an ally's such area is described without its save.
        var noSaveForAllies = description.DisableSavingThrowOnAllies;
        var showSave = ongoing &&
                       LastingAreaNumbers.RollsSave(effect, description, casterCharacter) &&
                       !(noSaveForAllies && casterActor is { Side: Side.Ally });
        var formsHarmful = false;
        var terrainHarmful = false;

        damaging = false;

        // Cast by
        var castBy = FormatCastBy(entry, casterActor, caster, out var casterNamed);

        if (castBy != null)
        {
            detail.CastBy = Gui.Format("UI/&LastingAreaCastBy", castBy);
        }

        Parts.Clear();

        foreach (var form in description.EffectForms)
        {
            if (form.FormType != EffectForm.EffectFormType.Topology || form.TopologyForm == null)
            {
                continue;
            }

            var word = form.TopologyForm.ChangeType switch
            {
                TopologyForm.Type.DifficultThrough => "UI/&LastingAreaTerrainDifficult",
                TopologyForm.Type.DangerousZone => "UI/&LastingAreaTerrainDangerous",
                TopologyForm.Type.SightBlocker => "UI/&LastingAreaTerrainSightBlocked",
                TopologyForm.Type.SightImpaired => "UI/&LastingAreaTerrainObscured",
                TopologyForm.Type.MoveBlocker => "UI/&LastingAreaTerrainMoveBlocked",
                TopologyForm.Type.ProjectileBlocker => "UI/&LastingAreaTerrainProjectileBlocked",
                _ => null
            };

            if (word == null)
            {
                continue;
            }

            // terrain flags are set on the cells for every creature, whatever side the effect targets
            terrainHarmful |= form.TopologyForm.ChangeType is TopologyForm.Type.DifficultThrough
                or TopologyForm.Type.DangerousZone or TopologyForm.Type.MoveBlocker;

            var localized = Gui.Localize(word);

            if (!Parts.Contains(localized))
            {
                Parts.Add(localized);
            }
        }

        if (Parts.Count > 0)
        {
            detail.Terrain = UpperFirst(Join(Parts, "UI/&LastingAreaListJoin"));
        }

        // The effect line: what a creature in the area takes or becomes, in form order, as the game applies the
        // forms. A form that doesn't react to the save (or any form, when no save is rolled) happens whatever the
        // roll and goes into the first list; a form a successful save halves or negates goes into the second,
        // which follows the save's ability and difficulty class.
        Parts.Clear();
        SaveParts.Clear();

        if (ongoing)
        {
            var firstDamage = true;

            foreach (var form in description.EffectForms)
            {
                string phrase;

                switch (form.FormType)
                {
                    case EffectForm.EffectFormType.Motion:
                    case EffectForm.EffectFormType.Kill:
                        formsHarmful = true;

                        continue;
                    case EffectForm.EffectFormType.Damage when form.DamageForm != null:
                    {
                        formsHarmful = true;
                        damaging = true;

                        var amount = LastingAreaNumbers.FormatDamage(
                            effect, form, casterCharacter, ref firstDamage, out var damageType);

                        phrase = damageType != null
                            ? Gui.Format("UI/&LastingAreaTakeDamage", amount, LowerFirst(damageType))
                            : Gui.Format("UI/&LastingAreaTakeAmount", amount);

                        if (showSave && form.SavingThrowAffinity == EffectSavingThrowType.HalfDamage)
                        {
                            phrase = Gui.Format("UI/&LastingAreaHalfOnSave", phrase);
                        }

                        break;
                    }
                    case EffectForm.EffectFormType.Condition:
                    {
                        // conditions the effect adds to the creature in the area (not the ones it gives its caster)
                        var conditionForm = form.ConditionForm;

                        if (conditionForm == null ||
                            conditionForm.Operation != ConditionForm.ConditionOperation.Add ||
                            conditionForm.ApplyToSelf ||
                            conditionForm.ForceOnSelf ||
                            !conditionForm.ConditionDefinition)
                        {
                            continue;
                        }

                        var condition = conditionForm.ConditionDefinition;
                        var colour = ConditionColour(condition);

                        formsHarmful |= condition.ConditionType == ConditionType.Detrimental;

                        if (condition.Name == ConditionProne || condition.IsSubtypeOf(ConditionProne))
                        {
                            // Prone keeps its own wording ("fall Prone") with the condition's name in its
                            // colour like every other condition; a prone subtype without a shown name of its
                            // own is called by the base condition's name.
                            var proneName = TryGetConditionText(condition, out var ownName, out _)
                                ? ownName
                                : Api.DatabaseHelper.ConditionDefinitions.ConditionProne.FormatTitle();

                            phrase = Gui.Format("UI/&LastingAreaFallProne",
                                LastingAreaDetail.Coloured(proneName, colour));

                            break;
                        }

                        if (!TryGetConditionText(condition, out var name, out var conditionDescription))
                        {
                            continue;
                        }

                        if (IsStandardCondition(condition))
                        {
                            phrase = Gui.Format("UI/&LastingAreaBecome", LastingAreaDetail.Coloured(name, colour));

                            break;
                        }

                        // any other condition is named as one and gets a box with its own description under the
                        // effect sentence, since its name alone doesn't say what it does
                        phrase = Gui.Format("UI/&LastingAreaGainCondition",
                            LastingAreaDetail.Coloured(name, colour));
                        detail.AddBox(name, colour, conditionDescription);

                        break;
                    }
                    default:
                        continue;
                }

                var list = showSave && form.SavingThrowAffinity != EffectSavingThrowType.None ? SaveParts : Parts;

                if (!list.Contains(phrase))
                {
                    list.Add(phrase);
                }
            }
        }

        var effectLine = Parts.Count > 0 ? JoinWithAnd(Parts) : null;

        if (showSave)
        {
            LastingAreaNumbers.ResolveSave(
                effect, description, casterCharacter, out var ability, out var saveDc, out var dcCertain);

            if (!string.IsNullOrEmpty(ability))
            {
                var abilityName = ShortAbilityName(ability);
                var showDc = dcCertain && LastingAreaReveals.KnowsSaveDc(entry, casterActor, caster, casterNamed);
                string saveClause;

                if (SaveParts.Count > 0)
                {
                    var outcome = JoinWithAnd(SaveParts);

                    saveClause = showDc
                        ? Gui.Format("UI/&LastingAreaSaveOrDc", saveDc.ToString(), abilityName, outcome)
                        : Gui.Format("UI/&LastingAreaSaveOr", abilityName, outcome);
                }
                else
                {
                    saveClause = showDc
                        ? Gui.Format("UI/&LastingAreaSaveOnlyDc", saveDc.ToString(), abilityName)
                        : Gui.Format("UI/&LastingAreaSaveOnly", abilityName);
                }

                if (noSaveForAllies)
                {
                    saveClause = Gui.Format("UI/&LastingAreaNoSaveForAllies", saveClause);
                }

                effectLine = effectLine != null
                    ? Gui.Format("UI/&LastingAreaClauseJoin", effectLine, saveClause)
                    : saveClause;
            }
        }

        // Affects: the effect's own target side, then whether it is harmful or safe to the player's party. The forms
        // count only when the effect can act on party members at all; terrain counts on its own.
        var harmful = terrainHarmful || (formsHarmful && LastingAreaContext.ReachesParty(entry));
        var sideWord = description.TargetSide switch
        {
            Side.Enemy => "UI/&LastingAreaSideEnemies",
            Side.Ally => "UI/&LastingAreaSideAllies",
            _ => "UI/&LastingAreaSideAll"
        };

        detail.Affects = Gui.Format("UI/&LastingAreaAffectsValue", Gui.Localize(sideWord),
            Gui.Localize(harmful ? "UI/&LastingAreaHarmful" : "UI/&LastingAreaSafe"));

        if (ongoing)
        {
            Parts.Clear();
            AddTrigger(triggers, RecurrentEffect.OnEnter, "UI/&LastingAreaOnEnter");
            AddTrigger(triggers, RecurrentEffect.OnTurnStart, "UI/&LastingAreaOnTurnStart");
            AddTrigger(triggers, RecurrentEffect.OnTurnEnd, "UI/&LastingAreaOnTurnEnd");
            AddTrigger(triggers, RecurrentEffect.OnMove, "UI/&LastingAreaOnMove");
            detail.Trigger = UpperFirst(Join(Parts, "UI/&LastingAreaListJoin"));
        }

        if (!string.IsNullOrEmpty(effectLine))
        {
            detail.Effect = Gui.Format("UI/&LastingAreaSentence", UpperFirst(effectLine));
        }
        else
        {
            // a box explains a condition the effect sentence names; without the sentence there is nothing to explain
            detail.Boxes.Clear();
        }

        Parts.Clear();
        SaveParts.Clear();

        return detail;
    }

    /// <summary>
    ///     The colour a condition's name is written in, as the combat log colours it. GameConsole.ConditionAdded
    ///     picks the name's style from ConditionDefinition.ConditionType (IL_009d-00c0): the console table's
    ///     Positive style for a beneficial condition, its Negative style for a detrimental one. The colours are read
    ///     from that same table (GameConsole.consoleTableDefinition, ConsoleTableDefinition.GetStyle). A neutral
    ///     condition gets none here and stays in the panel's text colour.
    /// </summary>
    private static string ConditionColour(ConditionDefinition condition)
    {
        var tone = LastingAreaDetail.ToneOf((int)condition.ConditionType);

        return LastingAreaDetail.ColourOf(tone,
            ConsoleColour(ConsoleStyleDuplet.ParameterType.Positive, AllyColour),
            ConsoleColour(ConsoleStyleDuplet.ParameterType.Negative, EnemyColour));
    }

    // the text colour of one of the combat log's styles as hex; the fallback when no game or style is at hand
    private static string ConsoleColour(ConsoleStyleDuplet.ParameterType type, string fallback)
    {
        var game = Gui.Game;
        var console = game ? game.GameConsole : null;
        var table = console != null ? console.consoleTableDefinition : null;
        var style = table ? table.GetStyle((int)type) : null;

        return style != null ? "#" + ColorUtility.ToHtmlStringRGB(style.TextColor) : fallback;
    }

    // "Cast by": the caster's name when the party knows who and where they are, "???" otherwise. An effect from a
    // trap or other gadget (RulesetEffectEnvironment) has no caster to name, so it returns null and the row is left
    // out. "named" says whether the row shows the caster's real name.
    private static string FormatCastBy(
        LastingAreaContext.Entry entry, RulesetActor casterActor, GameLocationCharacter caster, out bool named)
    {
        named = false;

        if (entry.Effect is RulesetEffectEnvironment)
        {
            return null;
        }

        if (caster != null && casterActor != null)
        {
            var characterService = ServiceRepository.GetService<IGameLocationCharacterService>();

            named = casterActor.Side == Side.Ally ||
                    (characterService != null && characterService.PartyHasCharacter(caster, true, true)) ||
                    caster.PositionKnownToTheParty;
        }

        return named ? caster.Name : Gui.Localize("UI/&LastingAreaUnknownCaster");
    }

    // The three-letter name of an ability (the game's Attribute/&...Title terms, which every language has).
    private static string ShortAbilityName(string ability)
    {
        return DatabaseRepository.GetDatabase<SmartAttributeDefinition>().TryGetElement(ability, out var attribute) &&
               attribute.GuiPresentation != null &&
               !string.IsNullOrEmpty(attribute.GuiPresentation.Title)
            ? Gui.Localize(attribute.GuiPresentation.Title)
            : ability;
    }

    // A damage type's title starts with a capital; inside a sentence it reads as a common word.
    // German writes nouns with a capital anywhere, so its titles stay as they are.
    private static string LowerFirst(string text)
    {
        if (string.IsNullOrEmpty(text) ||
            !char.IsUpper(text[0]) ||
            (LocalizationManager.CurrentLanguageCode ?? string.Empty).StartsWith("de", StringComparison.Ordinal))
        {
            return text;
        }

        return char.ToLower(text[0], CultureInfo.CurrentCulture) + text.Substring(1);
    }

    // The first letter as a capital. A text that begins with a rich text tag (a coloured condition name) has its
    // first letter after the tag.
    private static string UpperFirst(string text)
    {
        var at = 0;

        while (at < text.Length && text[at] == '<')
        {
            var close = text.IndexOf('>', at);

            if (close < 0)
            {
                break;
            }

            at = close + 1;
        }

        return at < text.Length && char.IsLower(text[at])
            ? text.Substring(0, at) + char.ToUpper(text[at], CultureInfo.CurrentCulture) + text.Substring(at + 1)
            : text;
    }

    // "a", "a and b", "a, b and c": commas between all but the last two, which the "and" term joins
    private static string JoinWithAnd(List<string> parts)
    {
        var joined = parts[0];

        for (var i = 1; i < parts.Count; i++)
        {
            joined = Gui.Format(i == parts.Count - 1 ? "UI/&LastingAreaAndJoin" : "UI/&LastingAreaListJoin",
                joined, parts[i]);
        }

        return joined;
    }

    private static void AddTrigger(RecurrentEffect triggers, RecurrentEffect trigger, string term)
    {
        if ((triggers & trigger) != RecurrentEffect.No)
        {
            Parts.Add(Gui.Localize(term));
        }
    }

    // joins the parts two at a time through a "{0}, {1}" style term, so the separator is part of the translation
    // without any term having to begin or end with a space
    private static string Join(List<string> parts, string joinTerm)
    {
        var joined = parts[0];

        for (var i = 1; i < parts.Count; i++)
        {
            joined = Gui.Format(joinTerm, joined, parts[i]);
        }

        return joined;
    }

    // The game's standard conditions. A condition reads as one of them ("become Blinded") only when it shows that
    // condition's own title: a subtype with a title of its own (a spell-named condition) says nothing about what it
    // does by its name, so it is described as a condition of its own.
    private static readonly string[] StandardConditionNames =
    [
        "ConditionBlinded", "ConditionCharmed", "ConditionDeafened", "ConditionFrightened", "ConditionGrappled",
        "ConditionIncapacitated", "ConditionInvisible", "ConditionParalyzed", "ConditionPetrified",
        "ConditionPoisoned", "ConditionRestrained", "ConditionStunned", "ConditionUnconscious"
    ];

    private static bool IsStandardCondition(ConditionDefinition condition)
    {
        var database = DatabaseRepository.GetDatabase<ConditionDefinition>();

        foreach (var baseName in StandardConditionNames)
        {
            if ((condition.Name == baseName || condition.IsSubtypeOf(baseName)) &&
                condition.GuiPresentation != null &&
                database.TryGetElement(baseName, out var baseCondition) &&
                baseCondition.GuiPresentation != null &&
                baseCondition.GuiPresentation.Title == condition.GuiPresentation.Title)
            {
                return true;
            }
        }

        return false;
    }

    // A condition's shown title and description. Hidden marker conditions (no shown text, the real effect is code
    // elsewhere) take theirs from LastingAreaMarkerTexts when it has them; any other condition without a title is
    // left out. A description that is empty, the builders' empty-string term or the no-localization term counts as
    // none.
    private static bool TryGetConditionText(ConditionDefinition condition, out string title, out string description)
    {
        title = null;
        description = null;

        if (LastingAreaMarkerTexts.TryGet(condition, out var titleTerm, out var descriptionTerm))
        {
            title = Gui.Localize(titleTerm);
            description = Gui.Localize(descriptionTerm);

            return !string.IsNullOrEmpty(title);
        }

        var presentation = condition.GuiPresentation;

        if (presentation == null || presentation.Hidden || !HasText(presentation.Title))
        {
            return false;
        }

        title = condition.FormatTitle();
        description = HasText(presentation.Description) ? condition.FormatDescription() : null;

        return !string.IsNullOrEmpty(title);
    }

    private static bool HasText(string term)
    {
        return !string.IsNullOrEmpty(term) &&
               term != GuiPresentationBuilder.EmptyString &&
               term != Gui.NoLocalization;
    }

    /// <summary>
    ///     The numbers a recurring application of a lasting effect would use, for the parts that depend neither on the
    ///     target nor on a roll.
    /// </summary>
    internal static class LastingAreaNumbers
    {
        /// <summary>
        ///     One damage form's amount as "dice + bonus" and the localized name of its damage type (null for a
        ///     type the game has no definition for), following RulesetImplementationManager.ApplyDamageForm:
        ///     <list type="bullet">
        ///         <item>
        ///             extra dice of the application are added to the first damage form, and to the later ones only
        ///             for a spell whose form doesn't ignore spell advancement: for a spell the dice its slot level
        ///             (or, with a caster level table, its caster's level) adds, for a trap effect its own extra
        ///             dice, for a power none;
        ///         </item>
        ///         <item>
        ///             a form that multiplies dice by level, or takes them from a dice-by-level table, replaces those
        ///             extra dice with the level's value;
        ///         </item>
        ///         <item>
        ///             the first damage form gets the form's ability or proficiency bonus; a level bonus is added to
        ///             any form.
        ///         </item>
        ///     </list>
        ///     Not mirrored, as they depend on the target, on a roll or on an attack: critical hits, versatile dice,
        ///     damage multipliers and reductions from action modifiers, half damage, maximum damage by creature
        ///     family, and a bonus multiplied by level when the form also rolls dice (shown with the form's own bonus).
        /// </summary>
        internal static string FormatDamage(
            RulesetEffect effect, EffectForm form, RulesetCharacter caster, ref bool firstDamage,
            out string damageTypeName)
        {
            var damageForm = form.DamageForm;
            var isSpell = effect is RulesetEffectSpell;
            var extraDice = firstDamage || (isSpell && !damageForm.IgnoreSpellAdvancementDamageDice)
                ? ApplicationExtraDice(effect)
                : 0;

            switch (form.ApplyLevel)
            {
                case EffectForm.LevelApplianceType.MultiplyDice when caster != null:
                    extraDice = LevelOf(effect, form, caster, extraDice);
                    break;
                case EffectForm.LevelApplianceType.DiceNumberByLevelTable when caster != null:
                    extraDice = DiceByRank.GetDiceOfRank(
                        caster.TryGetAttributeValue(AttributeDefinitions.CharacterLevel), form.DiceByLevelTable, true);
                    break;
            }

            var bonus = 0;

            if (firstDamage)
            {
                firstDamage = false;

                switch (form.AddBonusMode)
                {
                    case AddBonusMode.AbilityBonus when caster != null:
                        bonus += effect.GetFormAbilityBonus(caster);
                        break;
                    case AddBonusMode.Proficiency when caster != null:
                        bonus += caster.TryGetAttributeValue(AttributeDefinitions.ProficiencyBonus);
                        break;
                    case AddBonusMode.DoubleProficiency when caster != null:
                        bonus += 2 * caster.TryGetAttributeValue(AttributeDefinitions.ProficiencyBonus);
                        break;
                    case AddBonusMode.HalfProficiencyUp when caster != null:
                        bonus += Mathf.CeilToInt(
                            0.5f * caster.TryGetAttributeValue(AttributeDefinitions.ProficiencyBonus));
                        break;
                }
            }

            var multiplier = 1f;

            if (caster != null)
            {
                switch (form.ApplyLevel)
                {
                    case EffectForm.LevelApplianceType.AddBonus:
                        bonus += form.LevelMultiplier * LevelOf(effect, form, caster, 0);
                        break;
                    case EffectForm.LevelApplianceType.MultiplyBonus:
                        multiplier = LevelOf(effect, form, caster, 1);
                        break;
                }
            }

            var dice = damageForm.DiceNumber + extraDice;
            var dieType = damageForm.DieType;

            if (damageForm.OverrideWithBardicInspirationDie && caster != null)
            {
                var inspirationDie = caster.GetBardicInspirationDieValue();

                if (inspirationDie != DieType.D1 && inspirationDie > dieType)
                {
                    dieType = inspirationDie;
                }
            }

            // RulesetActor.RollDamage: multiplier * (roll + the form's bonus + the added bonus)
            var flat = damageForm.BonusDamage + bonus;
            string amount;

            if (dice <= 0 || dieType == DieType.D1)
            {
                amount = Mathf.FloorToInt(multiplier * (Mathf.Max(dice, 0) + flat)).ToString();
            }
            else
            {
                amount = Gui.FormatEffectDiePlusBonus(dice, dieType, flat);
            }

            var damageType = ResolveDamageType(damageForm, caster);

            damageTypeName =
                DatabaseRepository.GetDatabase<DamageDefinition>().TryGetElement(damageType, out var definition) &&
                definition.GuiPresentation != null &&
                !string.IsNullOrEmpty(definition.GuiPresentation.Title)
                    ? Gui.Localize(definition.GuiPresentation.Title)
                    : null;

            return amount;
        }

        // the extra dice the effect passes to its forms at each recurring application
        private static int ApplicationExtraDice(RulesetEffect effect)
        {
            switch (effect)
            {
                case RulesetEffectSpell spell:
                {
                    var advancement = spell.EffectDescription.EffectAdvancement;

                    if (advancement == null)
                    {
                        return 0;
                    }

                    var delta = spell.SpellDefinition.SpellLevel > 0
                        ? spell.SlotLevel - spell.SpellDefinition.SpellLevel
                        : 0;

                    // the same helper the mod puts in place of the game's call in ApplyEffectOnCharacter
                    return spell.Caster != null
                        ? RulesetEffectSpellPatcher.ApplyEffectOnCharacter_Patch.MyComputeAdditionalDiceBySlotDelta(
                            advancement, delta, spell)
                        : advancement.ComputeAdditionalDiceBySlotDelta(delta);
                }
                case RulesetEffectEnvironment environmentEffect:
                    return environmentEffect.AddDice;
                default:
                    return 0;
            }
        }

        // the level a form scales with; the effect level is the slot a spell was cast with, 0 for anything else
        private static int LevelOf(RulesetEffect effect, EffectForm form, RulesetCharacter caster, int otherwise)
        {
            return form.LevelType switch
            {
                LevelSourceType.CharacterLevel => caster.TryGetAttributeValue(AttributeDefinitions.CharacterLevel),
                LevelSourceType.ClassLevel => effect.GetClassLevel(caster),
                LevelSourceType.ClassLevelHalfUp => Mathf.CeilToInt(0.5f * effect.GetClassLevel(caster)),
                LevelSourceType.EffectLevel => effect is RulesetEffectSpell spell ? spell.SlotLevel : 0,
                _ => otherwise
            };
        }

        // "DamageAncestry" stands for the damage type of the caster's ancestry feature (a dragonborn's, a sorcerer's)
        private static string ResolveDamageType(DamageForm damageForm, RulesetCharacter caster)
        {
            if (damageForm.DamageType != "DamageAncestry" || caster == null)
            {
                return damageForm.DamageType;
            }

            Features.Clear();
            caster.EnumerateFeaturesToBrowse<FeatureDefinitionAncestry>(Features);

            var damageType = DamageTypeFire;

            foreach (var feature in Features)
            {
                if (feature is FeatureDefinitionAncestry ancestry &&
                    ancestry.Type == damageForm.AncestryType &&
                    !string.IsNullOrEmpty(ancestry.DamageType))
                {
                    damageType = ancestry.DamageType;

                    break;
                }
            }

            Features.Clear();

            return damageType;
        }

        /// <summary>
        ///     Whether a recurring application rolls a saving throw. The spell, power and environment effects roll
        ///     only with <c>HasSavingThrow</c> (a spell also needs its caster); RulesetEffect.TryRollSavingThrow then
        ///     asks for the roll unless <c>RollSaveOnlyIfRelevantForms</c> is set and no form reacts to a save, and
        ///     RulesetImplementationManager.TryRollSavingThrow rolls when asked or when a form overrides the save.
        /// </summary>
        internal static bool RollsSave(RulesetEffect effect, EffectDescription description, RulesetCharacter caster)
        {
            if (!description.HasSavingThrow || (effect is RulesetEffectSpell && caster == null))
            {
                return false;
            }

            var relevant = !description.RollSaveOnlyIfRelevantForms;
            var hasOverride = false;

            foreach (var form in description.EffectForms)
            {
                relevant |= form.SavingThrowAffinity != EffectSavingThrowType.None;
                hasOverride |= form.OverrideSavingThrowInfo != null;
            }

            return relevant || hasOverride;
        }

        /// <summary>
        ///     The one ability and difficulty class the effect's save is rolled with: the effect's own, plus the
        ///     caster's features that raise the save DC of this spell or power, replaced as a whole by the first form
        ///     (in form order) that overrides the save. Changes made for a particular target or at the roll are not
        ///     included.
        ///     <para>
        ///         <paramref name="dcCertain" /> is false when the forms disagree about the override (only some
        ///         have one, or they differ) and the effect filters its forms by target (EffectFormFilters): which
        ///         form is the first to apply, and so which save is rolled, then depends on the creature, and no one
        ///         difficulty class can be named.
        ///     </para>
        /// </summary>
        internal static void ResolveSave(
            RulesetEffect effect,
            EffectDescription description,
            RulesetCharacter caster,
            out string ability,
            out int saveDc,
            out bool dcCertain)
        {
            ability = description.SavingThrowAbility;
            saveDc = effect.SaveDC;
            dcCertain = true;

            if (description.EffectFormFilters is { Count: > 0 })
            {
                OverrideSavingThrowInfo shared = null;
                var first = true;

                foreach (var form in description.EffectForms)
                {
                    var info = form.OverrideSavingThrowInfo;

                    if (first)
                    {
                        shared = info;
                        first = false;
                    }
                    else if ((info == null) != (shared == null) ||
                             (info != null &&
                              (info.SavingThrowAbility != shared.SavingThrowAbility ||
                               info.SavingThrowDC != shared.SavingThrowDC)))
                    {
                        dcCertain = false;

                        break;
                    }
                }
            }

            var sourceDefinition = effect.SourceDefinition;

            if (caster != null && sourceDefinition)
            {
                Features.Clear();
                caster.EnumerateFeaturesToBrowse<IEffectAffinityProvider>(Features);

                foreach (var feature in Features)
                {
                    if (feature is not IEffectAffinityProvider provider)
                    {
                        continue;
                    }

                    var applies = provider.AddBonusToEffectSaveDC switch
                    {
                        SpellAndPowersDefinitions.RulesetEffectSaveDCBonusType.Spell =>
                            sourceDefinition == provider.SpellWithModifiedSaveDC,
                        SpellAndPowersDefinitions.RulesetEffectSaveDCBonusType.Power =>
                            sourceDefinition == provider.PowerWithModifiedSaveDC,
                        _ => false
                    };

                    if (applies)
                    {
                        saveDc += provider.BonusToEffectSaveDC;
                    }
                }

                Features.Clear();
            }

            foreach (var form in description.EffectForms)
            {
                if (form.OverrideSavingThrowInfo == null)
                {
                    continue;
                }

                ability = form.OverrideSavingThrowInfo.SavingThrowAbility;
                saveDc = form.OverrideSavingThrowInfo.SavingThrowDC;

                break;
            }
        }
    }
}
