using System.Collections.Generic;
using System.Text;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.Models;
using SolastaUnfinishedBusiness.Patches;
using UnityEngine;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     Builds the text rows that describe one lasting area in the hover tooltip and in the creature tooltip's
///     "Area effects here" section: who cast it, who it affects, its terrain, when it triggers, its damage, the
///     conditions it applies and its saving throw. Every value comes from the active effect itself; nothing is worked
///     out for a particular target (resistances, a target's save bonus, effects the caster shapes around allies).
/// </summary>
internal static class LastingAreaRows
{
    // how long a built text is reused before its values are read again (caster known, side, level-based numbers)
    private const float RefreshSeconds = 0.5f;

    private static readonly StringBuilder Builder = new();
    private static readonly List<string> Parts = [];
    private static readonly List<FeatureDefinition> Features = [];

    /// <summary>
    ///     Brings the area's cached text up to date: built again when its cells were worked out again, and otherwise
    ///     at most every half second. <see cref="LastingAreaContext.Entry.RowsSerial" /> goes up only when the text
    ///     really changed, so the panels can tell cheaply whether what they show is still right.
    /// </summary>
    internal static void Refresh(LastingAreaContext.Entry entry)
    {
        var now = Time.unscaledTime;

        if (entry.RowsBody != null &&
            entry.RowsVersion == entry.Version &&
            now - entry.RowsTime < RefreshSeconds)
        {
            return;
        }

        entry.RowsVersion = entry.Version;
        entry.RowsTime = now;

        var title = FormatTitle(entry.Effect);
        var body = BuildBody(entry, out var damaging);

        if (title == entry.RowsTitle && body == entry.RowsBody && damaging == entry.RowsDamaging)
        {
            return;
        }

        entry.RowsTitle = title;
        entry.RowsBody = body;
        entry.RowsDamaging = damaging;
        entry.RowsSerial++;
    }

    /// <summary>Appends one area's block: its title in bold, then its rows, each on its own indented line.</summary>
    internal static void AppendBlock(StringBuilder text, LastingAreaContext.Hit hit)
    {
        var entry = hit.Entry;
        var title = hit.Band ? Gui.Format("UI/&LastingAreaDamagingSide", entry.RowsTitle) : entry.RowsTitle;

        text.Append("<b>").Append(Gui.Highlight(title)).Append("</b>");
        text.Append(entry.RowsBody);
    }

    private static string FormatTitle(RulesetEffect effect)
    {
        var presentation = effect.SourceDefinition ? effect.SourceDefinition.GuiPresentation : null;
        var title = presentation != null && !string.IsNullOrEmpty(presentation.Title)
            ? Gui.Localize(presentation.Title)
            : null;

        return string.IsNullOrEmpty(title) ? effect.Name : title;
    }

    private static string BuildBody(LastingAreaContext.Entry entry, out bool damaging)
    {
        var effect = entry.Effect;
        var description = effect.EffectDescription;
        var triggers = LastingAreaContext.OngoingTriggersOf(entry);
        // forms are applied again only on the listed triggers; an area that only carries terrain applied its other
        // forms at the cast, so they are neither shown nor counted as harmful
        var ongoing = !entry.TopologyOnly && triggers != RecurrentEffect.No;

        LastingAreaContext.TryGetCaster(effect, out var casterActor, out var caster);

        var casterCharacter = casterActor as RulesetCharacter;
        var showSave = ongoing && LastingAreaNumbers.RollsSave(effect, description, casterCharacter);
        var formsHarmful = false;
        var terrainHarmful = false;

        damaging = false;
        Builder.Clear();

        // Cast by
        var castBy = FormatCastBy(entry, casterActor, caster);

        if (castBy != null)
        {
            AppendRow(Gui.Format("UI/&LastingAreaCastBy", castBy));
        }

        // gathered first: the Affects row, which comes before them, needs to know whether they are harmful
        string terrainRow = null;
        string damageRow = null;
        string appliesRow = null;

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
            terrainRow = Gui.Format("UI/&LastingAreaTerrain", Join(Parts, "UI/&LastingAreaListJoin"));
        }

        if (ongoing)
        {
            // Damage: one entry per damage form, in form order, as the game applies them
            Parts.Clear();

            var firstDamage = true;

            foreach (var form in description.EffectForms)
            {
                if (form.FormType != EffectForm.EffectFormType.Damage || form.DamageForm == null)
                {
                    continue;
                }

                formsHarmful = true;
                damaging = true;

                var text = LastingAreaNumbers.FormatDamage(effect, form, casterCharacter, ref firstDamage);

                Parts.Add(WithSaveOutcome(text, form, showSave));
            }

            if (Parts.Count > 0)
            {
                damageRow = Gui.Format("UI/&LastingAreaDamage", Join(Parts, "UI/&LastingAreaDamageJoin"));
            }

            // Applies: conditions the effect adds to the creature in the area (not the ones it gives its caster)
            Parts.Clear();

            foreach (var form in description.EffectForms)
            {
                switch (form.FormType)
                {
                    case EffectForm.EffectFormType.Motion:
                    case EffectForm.EffectFormType.Kill:
                        formsHarmful = true;

                        continue;
                    case EffectForm.EffectFormType.Condition:
                        break;
                    default:
                        continue;
                }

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

                formsHarmful |= condition.ConditionType == ConditionType.Detrimental;

                // conditions without a shown name are internal markers
                if (condition.GuiPresentation == null ||
                    condition.GuiPresentation.Hidden ||
                    string.IsNullOrEmpty(condition.GuiPresentation.Title) ||
                    condition.GuiPresentation.Title == GuiPresentationBuilder.EmptyString)
                {
                    continue;
                }

                var name = condition.FormatTitle();

                if (!string.IsNullOrEmpty(name))
                {
                    Parts.Add(WithSaveOutcome(name, form, showSave));
                }
            }

            if (Parts.Count > 0)
            {
                appliesRow = Gui.Format("UI/&LastingAreaApplies", Join(Parts, "UI/&LastingAreaListJoin"));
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

        AppendRow(Gui.Format("UI/&LastingAreaAffects", Gui.Localize(sideWord),
            Gui.Localize(harmful ? "UI/&LastingAreaHarmful" : "UI/&LastingAreaSafe")));

        if (terrainRow != null)
        {
            AppendRow(terrainRow);
        }

        if (ongoing)
        {
            Parts.Clear();
            AddTrigger(triggers, RecurrentEffect.OnEnter, "UI/&LastingAreaOnEnter");
            AddTrigger(triggers, RecurrentEffect.OnTurnStart, "UI/&LastingAreaOnTurnStart");
            AddTrigger(triggers, RecurrentEffect.OnTurnEnd, "UI/&LastingAreaOnTurnEnd");
            AddTrigger(triggers, RecurrentEffect.OnMove, "UI/&LastingAreaOnMove");
            AppendRow(Gui.Format("UI/&LastingAreaTrigger", Join(Parts, "UI/&LastingAreaListJoin")));
        }

        if (damageRow != null)
        {
            AppendRow(damageRow);
        }

        if (appliesRow != null)
        {
            AppendRow(appliesRow);
        }

        if (showSave)
        {
            LastingAreaNumbers.ResolveSave(effect, description, casterCharacter, out var ability, out var saveDc);

            if (!string.IsNullOrEmpty(ability))
            {
                AppendRow(Gui.Format("UI/&LastingAreaSaveNoOutcome", Gui.FormatAbilityScoreLong(ability),
                    saveDc.ToString()));
            }
        }

        Parts.Clear();

        return Builder.ToString();
    }

    // "Cast by": the caster's name when the party knows who and where they are, "???" otherwise; for a trap or
    // gadget effect the name shown on the gadget's own tooltip. A gadget with no such name (or one that could not be
    // found) returns null, so the row is left out rather than showing "???".
    private static string FormatCastBy(
        LastingAreaContext.Entry entry, RulesetActor casterActor, GameLocationCharacter caster)
    {
        if (entry.Effect is RulesetEffectEnvironment environmentEffect)
        {
            var gadget = LastingAreaContext.FindSourceGadget(entry, environmentEffect);

            if (gadget != null &&
                ServiceRepository.GetService<IWorldLocationEntityFactoryService>() is { } factory &&
                factory.TryFindWorldGadget(gadget, out var worldGadget) &&
                worldGadget &&
                worldGadget.GraphicsTooltip &&
                !string.IsNullOrEmpty(worldGadget.GraphicsTooltip.Content))
            {
                return Gui.Localize(worldGadget.GraphicsTooltip.Content);
            }

            return null;
        }

        var known = false;

        if (caster != null && casterActor != null)
        {
            var characterService = ServiceRepository.GetService<IGameLocationCharacterService>();

            known = casterActor.Side == Side.Ally ||
                    (characterService != null && characterService.PartyHasCharacter(caster, true, true)) ||
                    caster.PositionKnownToTheParty;
        }

        return known ? caster.Name : Gui.Localize("UI/&LastingAreaUnknownCaster");
    }

    // adds how a successful save changes this form, when the effect rolls a save and the form reacts to it
    private static string WithSaveOutcome(string text, EffectForm form, bool showSave)
    {
        if (!showSave || form.SavingThrowAffinity == EffectSavingThrowType.None)
        {
            return text;
        }

        return Gui.Format("UI/&LastingAreaFormOutcome", text,
            Gui.FormatSavingThrowAffinity(form.SavingThrowAffinity, false));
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

    private static void AppendRow(string row)
    {
        // rows sit under the area's title, indented by two non-breaking spaces
        Builder.Append('\n').Append("  ").Append(row);
    }

    /// <summary>
    ///     The numbers a recurring application of a lasting effect would use, for the parts that depend neither on the
    ///     target nor on a roll.
    /// </summary>
    internal static class LastingAreaNumbers
    {
        /// <summary>
        ///     One damage form as "dice + bonus, type", following RulesetImplementationManager.ApplyDamageForm:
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
            RulesetEffect effect, EffectForm form, RulesetCharacter caster, ref bool firstDamage)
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

            return DatabaseRepository.GetDatabase<DamageDefinition>().TryGetElement(damageType, out _)
                ? $"{amount} {Gui.FormatDamageType(damageType, true)}"
                : amount;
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
        /// </summary>
        internal static void ResolveSave(
            RulesetEffect effect,
            EffectDescription description,
            RulesetCharacter caster,
            out string ability,
            out int saveDc)
        {
            ability = description.SavingThrowAbility;
            saveDc = effect.SaveDC;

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
