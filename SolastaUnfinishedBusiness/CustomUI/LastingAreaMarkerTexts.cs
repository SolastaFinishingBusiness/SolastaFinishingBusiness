using System.Collections.Generic;
using System.Text;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     Shown text for hidden marker conditions that lasting areas give, for the area panels only.
///     <para>
///         Some areas give a creature in them only a hidden condition with no text of its own: what the area does
///         is code elsewhere that looks for that condition. The panels would show nothing for such an area, so this
///         table names each such condition with the terms the panels use for its title and description, written from
///         the code that acts on it. The definitions themselves are left as they are: their presentation is often
///         one object shared by many definitions (GuiPresentationBuilder.NoContentHidden), and the condition stays
///         hidden on portraits, in condition lists and in the combat log.
///     </para>
/// </summary>
internal static class LastingAreaMarkerTexts
{
    // condition name -> term prefix; the terms are UI/&LastingAreaMarker<prefix>Title and ...Description
    private static readonly Dictionary<string, string> Markers = new()
    {
        // MartialRoyalKnight.TryAlterOutcomeSavingThrowInspiringProtection: an ally in the knight's aura who fails
        // a saving throw may be made to reroll it, with the knight's reaction, if the knight can see them and has a
        // use of Inspiring Protection left
        { "ConditionRoyalKnightInspiringProtectionAura", "InspiringProtection" },
        // TryAlterOutcomeSavingThrowFlashOfGenius (InventorClass): an ally in the inventor's aura who fails an
        // ability check or saving throw by no more than the inventor's Intelligence modifier (at least 1) may have
        // that modifier added, with the inventor's reaction, if the inventor can see them and has a use left
        { "ConditionInventorFlashOfGeniusAura", "FlashOfGenius" },
        // DomainNature.CustomBehaviorDampenElements: an ally in the cleric's aura about to take acid, cold, fire,
        // lightning or thunder damage may be given resistance to it until the end of the turn, with the cleric's
        // reaction
        { "ConditionDomainNatureDampenElements", "DampenElements" },
        // InvocationsBuilders.CharacterTurnStartListenerPerniciousCloak: a creature other than the warlock that
        // starts its turn in the aura takes poison damage equal to the warlock's Charisma modifier
        { "ConditionInvocationPerniciousCloak", "PerniciousCloak" },
        // PathOfTheWildMagic.BuildWildSurgeGrowth: the area is difficult terrain, and the barbarian's allies in it
        // get Freedom of Movement's immunity to difficult terrain
        { "ConditionPathOfTheWildMagicGrowthImmunity", "WildMagicGrowth" }
    };

    internal static bool TryGet(ConditionDefinition condition, out string titleTerm, out string descriptionTerm)
    {
        if (Markers.TryGetValue(condition.Name, out var prefix))
        {
            titleTerm = $"UI/&LastingAreaMarker{prefix}Title";
            descriptionTerm = $"UI/&LastingAreaMarker{prefix}Description";

            return true;
        }

        titleTerm = null;
        descriptionTerm = null;

        return false;
    }

#if FB_DEVELOPMENT
    /// <summary>
    ///     Development builds: lists in the mod's log every power and spell that leaves a lasting area whose
    ///     conditions given to creatures in it are all hidden or without a title and not in the table above, so the
    ///     table can be completed.
    /// </summary>
    internal static void LogUncovered()
    {
        var found = new StringBuilder();

        foreach (var definition in DatabaseRepository.GetDatabase<FeatureDefinitionPower>())
        {
            Check(definition, definition.EffectDescription, found);
        }

        foreach (var definition in DatabaseRepository.GetDatabase<SpellDefinition>())
        {
            Check(definition, definition.EffectDescription, found);
        }

        Main.Info(found.Length == 0
            ? "LastingAreaMarkerTexts: every lasting area condition has text"
            : "LastingAreaMarkerTexts: lasting areas whose conditions have no text:" + found);
    }

    private static void Check(BaseDefinition definition, EffectDescription description, StringBuilder found)
    {
        // the same shape rule as LastingAreaContext.IsTracked: an effect with no shape (on its caster only) is
        // never shown as an area
        if (description == null ||
            description.ShapeType == MetricsDefinitions.GeometricShapeType.None ||
            description.RecurrentEffect == RuleDefinitions.RecurrentEffect.No ||
            description.EffectForms == null)
        {
            return;
        }

        var markers = new List<string>();
        var shown = false;

        foreach (var form in description.EffectForms)
        {
            if (form.FormType != EffectForm.EffectFormType.Condition ||
                form.ConditionForm is not { Operation: ConditionForm.ConditionOperation.Add } conditionForm ||
                conditionForm.ApplyToSelf ||
                !conditionForm.ConditionDefinition)
            {
                continue;
            }

            var condition = conditionForm.ConditionDefinition;
            var presentation = condition.GuiPresentation;

            if (presentation != null && !presentation.Hidden && !string.IsNullOrEmpty(presentation.Title) &&
                presentation.Title != Gui.NoLocalization)
            {
                shown = true;
            }
            else if (!Markers.ContainsKey(condition.Name))
            {
                markers.Add(condition.Name);
            }
        }

        if (!shown && markers.Count > 0)
        {
            found.Append("\n  ").Append(definition.Name).Append(": ").Append(string.Join(", ", markers));
        }
    }
#endif
}
