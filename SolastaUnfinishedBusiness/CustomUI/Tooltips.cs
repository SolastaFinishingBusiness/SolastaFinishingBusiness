using System;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Behaviors;
using SolastaUnfinishedBusiness.Behaviors.Specific;
using SolastaUnfinishedBusiness.Models;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using static RuleDefinitions.EffectDifficultyClassComputation;
using Object = UnityEngine.Object;

namespace SolastaUnfinishedBusiness.CustomUI;

internal static class Tooltips
{
    // the empty line a creature's description header ends with in battle, replaced by the distance line
    private const string DistanceLine = "<br><br>";

    /// <summary>
    ///     The character whose tooltip is being filled in, or null outside a tooltip feature's Bind. A tooltip's
    ///     Context holds its owner (the mod sets it on power boxes, invocation and spell boxes, reaction prompts and the
    ///     character sheet), but its data provider is a wrapper shared by every tooltip of that definition, so getters on
    ///     the wrapper can't see whose tooltip asked. TooltipFeatureBindPatcher sets this for the duration of each Bind.
    /// </summary>
    internal static RulesetCharacter BindingCharacter { get; set; }

    /// <summary>
    ///     The character a tooltip belongs to: its Context, as a ruleset character or a location character.
    /// </summary>
    internal static RulesetCharacter GetTooltipCharacter(ITooltip tooltip)
    {
        return tooltip?.Context switch
        {
            RulesetCharacter character => character,
            GameLocationCharacter locationCharacter => locationCharacter.RulesetCharacter,
            _ => null
        };
    }

    internal static void AddContextToRecoveredFeature(RecoveredFeatureItem item, RulesetCharacterHero character)
    {
        item.GuiTooltip.Context = character;
    }

    internal static void UpdatePowerUses(ITooltip tooltip, TooltipFeaturePowerParameters parameters)
    {
        if (tooltip.DataProvider is not GuiPowerDefinition guiPowerDefinition)
        {
            return;
        }

        if (tooltip.Context is not RulesetCharacter character)
        {
            return;
        }

        var power = guiPowerDefinition.PowerDefinition;
        var usesLabel = parameters.usesLabel;

        usesLabel.Text = FormatUses(power, character, usesLabel.Text);
    }

    private static string FormatUses(FeatureDefinitionPower power, RulesetCharacter character, string def)
    {
        if (power.UsesDetermination != RuleDefinitions.UsesDetermination.Fixed)
        {
            return def;
        }

        if (power.RechargeRate == RuleDefinitions.RechargeRate.AtWill)
        {
            return def;
        }

        if (power.CostPerUse == 0)
        {
            return def;
        }

        var usablePower = PowerProvider.Get(power, character);
        var maxUses = character.GetMaxUsesOfPower(usablePower);
        // must use GetRemainingPowerUses as power could be a Shared Pool
        var remainingUses = character.GetRemainingPowerUses(power);

        return $"{remainingUses}/{maxUses}";
    }

    internal static void UpdatePowerSaveDC(ITooltip tooltip, TooltipFeaturePowerParameters parameters)
    {
        if (tooltip.DataProvider is not GuiPowerDefinition guiPowerDefinition)
        {
            return;
        }

        if (!guiPowerDefinition.HasSavingThrow)
        {
            return;
        }

        var effectDescription = guiPowerDefinition.EffectDescription;
        if (effectDescription.DifficultyClassComputation
            is not (AbilityScoreAndProficiency or SpellCastingFeature))
        {
            return;
        }

        if (tooltip.Context is not RulesetCharacter character)
        {
            return;
        }

        var attribute = DatabaseRepository.GetDatabase<SmartAttributeDefinition>()
            .GetElement(effectDescription.SavingThrowAbility);

        var power = guiPowerDefinition.PowerDefinition;
        var classDefinition = character.FindClassHoldingFeature(power);
        var saveDC = EffectHelpers.CalculateSaveDc(character, effectDescription, classDefinition);

        parameters.savingThrowLabel.Text = Gui.Format("{0} {1}", attribute.GuiPresentation.Title, saveDC.ToString());
    }

    internal static void UpdateCraftingTooltip(TooltipFeatureDescription description, ITooltip tooltip)
    {
        if (!Main.Settings.ShowCraftingRecipeInDetailedTooltips)
        {
            return;
        }

        if (tooltip.DataProvider is not IItemDefinitionProvider itemDefinitionProvider)
        {
            return;
        }

        var item = itemDefinitionProvider.ItemDefinition;

        if (!item.IsDocument || item.DocumentDescription.LoreType != RuleDefinitions.LoreType.CraftingRecipe)
        {
            return;
        }

        var guiWrapperService = ServiceRepository.GetService<IGuiWrapperService>();

        foreach (var contentFragmentDescription in item.DocumentDescription.ContentFragments
                     .Where(x => x.Type == ContentFragmentDescription.FragmentType.Body))
        {
            var guiRecipeDefinition =
                guiWrapperService.GetGuiRecipeDefinition(item.DocumentDescription.RecipeDefinition.Name);

            description.DescriptionLabel.Text = Gui.Format(contentFragmentDescription.Text,
                guiRecipeDefinition.Title, guiRecipeDefinition.IngredientsText);
        }
    }

    // In battle, with the distance setting on, a creature's description header ends with an empty line, which each
    // description part (BindDistanceLabel) replaces with its own distance line.
    internal static void AddDistanceToTooltip(EntityDescription entityDescription)
    {
        if (DistanceShown())
        {
            entityDescription.header += DistanceLine;
        }
    }

    private static bool DistanceShown()
    {
        return Main.Settings.EnableDistanceOnTooltip &&
               ServiceRepository.GetService<IGameLocationBattleService>() is { Battle: not null };
    }

    /// <summary>
    ///     Called after TooltipFeatureCharacterDescription.Bind, for every description part (the creature card, the
    ///     hero tooltip and hero card, and any other tooltip with that part). The game's Bind sets the header label
    ///     from the creature's shared description, whose header ends with an empty line in battle
    ///     (<see cref="AddDistanceToTooltip" />). That empty line is replaced in this part's own label with the
    ///     distance to the creature the part shows (the tooltip's Context), measured from the player's acting or next
    ///     character, so each part shows its own creature's distance. The line is part of the header text: it has
    ///     the header's font, size, colour and case, wraps within the part's width like the rest of the header (the
    ///     prefab's header label has word wrapping on and overflow set to Overflow, and nothing changes them), and
    ///     the part's layout grows with it. Without a distance to show, the empty line is removed.
    /// </summary>
    internal static void BindDistanceLabel(TooltipFeatureCharacterDescription feature, ITooltip tooltip)
    {
        var header = feature.headerLabel ? feature.headerLabel.TMP_Text as TextMeshProUGUI : null;

        if (!header || !header.text.EndsWith(DistanceLine))
        {
            return;
        }

        var text = header.text.Substring(0, header.text.Length - DistanceLine.Length);
        GameLocationCharacter characterToMeasureFrom = null;

        // a description made outside battle or with the setting off has no empty line (the game keeps a creature's
        // description until it changes, so a stale one can still have it); the creature measured from being the one
        // hovered shows no distance either
        if (DistanceShown() &&
            tooltip?.Context is GameLocationCharacter target &&
            ServiceRepository.GetService<IGameLocationBattleService>() is { } battleService)
        {
            var distance = GetDistanceFromCharacter(target, ref characterToMeasureFrom, battleService);

            if (characterToMeasureFrom != null && characterToMeasureFrom != target)
            {
                // the whole name: the line wraps onto further lines instead of being cut short
                text += "<br>" + Gui.Format("UI/&DistanceFormat", Gui.FormatDistance(distance))
                               + $" {Gui.Localize("UI/&From")} " + Literal(characterToMeasureFrom.Name);
            }
        }

        header.text = text;

        // Bind ends with this rebuild (IL_037d-0383), before this postfix runs, and the panel reads the part's
        // height straight after Bind to place the parts below it
        LayoutRebuilder.ForceRebuildLayoutImmediate(feature.RectTransform);
    }

    // A name shown as written: each "<" in its own <noparse> region, so nothing in the name is read as a TextMeshPro
    // tag, a "</noparse>" in the name included. The game's TextMeshPro (TMP_Text.ValidateHtmlTag) sets
    // tag_NoParsing on <noparse> (IL_3b42) and, while it is set, accepts only the closing tag (IL_0637-06a2).
    private static string Literal(string text)
    {
        return string.IsNullOrEmpty(text) || text.IndexOf('<') < 0
            ? text
            : text.Replace("<", "<noparse><</noparse>");
    }

    private static int GetDistanceFromCharacter(
        GameLocationCharacter hoveredCharacter,
        ref GameLocationCharacter characterToMeasureFrom,
        IGameLocationBattleService battleService)
    {
        var initiativeSortedContenders = battleService.Battle.InitiativeSortedContenders;
        var activePlayerController = ServiceRepository.GetService<IPlayerControllerService>().ActivePlayerController;
        var activePlayerControlledCharacters = activePlayerController.ControlledCharacters;
        var actingCharacter = battleService.Battle?.activeContender;

        if (actingCharacter is null)
        {
            return 0;
        }

        characterToMeasureFrom = activePlayerControlledCharacters.Contains(actingCharacter)
            ? actingCharacter
            : GetNextControlledCharacterInInitiative(
                initiativeSortedContenders, activePlayerController, actingCharacter);

        return (int)Math.Round(DistanceCalculation.GetDistanceFromCharacters(characterToMeasureFrom, hoveredCharacter));
    }

    private static GameLocationCharacter GetNextControlledCharacterInInitiative(
        List<GameLocationCharacter> initiativeSortedContenders,
        PlayerController activePlayerController,
        GameLocationCharacter actingCharacter)
    {
        return initiativeSortedContenders.Find(character =>
            character.controllerId == activePlayerController.controllerId
            && character.lastInitiative < actingCharacter.lastInitiative) ?? initiativeSortedContenders.Find(
            character =>
                character.controllerId == activePlayerController.controllerId);
    }

    internal static void ModifyWidth<TMod, TParent>(TParent parent)
        where TMod : BaseTooltipWidthModifier<TParent>
        where TParent : MonoBehaviour
    {
        if (!parent.TryGetComponent<TMod>(out var component))
        {
            component = parent.gameObject.AddComponent<TMod>();
            component.Init(parent);
        }

        component.Apply();
    }

    internal static void ModifyWidth(TooltipFeature parent)
    {
        if (!parent.TryGetComponent<TooltipFeatureWidthMod>(out var component))
        {
            component = parent.gameObject.AddComponent<TooltipFeatureWidthMod>();
            component.Init(parent);
        }

        component.Apply();
    }
}

internal abstract class BaseTooltipWidthModifier<T> : MonoBehaviour where T : MonoBehaviour
{
    private const int DefWidth = 340;
    private const int Pad = 30; // default is 30?

    protected T Parent;
    protected static int FinalWidth => (int)(SettingsContext.GuiModManagerInstance.TooltipWidth * DefWidth);
    protected static int PaddedWidth => FinalWidth - (2 * Pad);

    internal void Apply()
    {
        Modify();
    }

    internal void Init(T parent)
    {
        Parent = parent;
    }

    protected abstract void Modify();

    protected static void SizeWithAnchors(GuiBehaviour obj, int width)
    {
        if (!obj) { return; }

        SizeWithAnchors(obj.GetComponent<RectTransform>(), width);
    }

    protected static void SizeWithAnchors(Transform t, float width)
    {
        if (!t) { return; }

        SizeWithAnchors(t.GetComponent<RectTransform>(), width);
    }

    protected static void SizeWithAnchors(RectTransform rt, float width)
    {
        if (!rt) { return; }

        rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
    }

    protected static void FromEdge(RectTransform rt, float width, float pad = Pad)
    {
        if (!rt) { return; }

        rt.SetInsetAndSizeFromParentEdge(RectTransform.Edge.Left, pad, width);
    }

    private static RectTransform Rect(Transform t, string path = null)
    {
        if (!t) { return null; }

        if (path == null) { return t.GetComponent<RectTransform>(); }

        t = t.Find(path);
        return !t ? null : t.GetComponent<RectTransform>();
    }

    protected static RectTransform Rect(MonoBehaviour b, string path = null)
    {
        return Rect(b.transform, path);
    }
}

internal class TooltipPanelWidthModifier : BaseTooltipWidthModifier<TooltipPanel>
{
    private const string BackgroundBlur = "BackgroundBlur";
    private const string Frame = "Frame";

    protected override void Modify()
    {
        var width = FinalWidth;

        SizeWithAnchors(Parent.RectTransform, width);
        SizeWithAnchors(Rect(Parent, BackgroundBlur), width);
        SizeWithAnchors(Parent.featuresTable, width);

        var frame = Rect(Parent, Frame);
        if (frame) { SizeWithAnchors(frame, width); }
    }
}

internal class TooltipFeatureWidthMod : BaseTooltipWidthModifier<TooltipFeature>
{
    protected override void Modify()
    {
        SizeWithAnchors(Parent.RectTransform, FinalWidth);
    }
}

internal class TooltipFeatureEffectsEnumWidthMod : BaseTooltipWidthModifier<TooltipFeatureEffectsEnumerator>
{
    protected override void Modify()
    {
        var table = Parent.effectFormater.Table;
        var width = PaddedWidth;
        SizeWithAnchors(table, width);
        for (var i = 0; i < table.childCount; i++)
        {
            var line = table.GetChild(i).GetComponent<FeatureElementEffectLine>();
            if (!line) { continue; }

            SizeWithAnchors(line.RectTransform, width);
            SizeWithAnchors(line.effectLabel.RectTransform, width);
            SizeWithAnchors(line.effectDescription.RectTransform, width);
        }
    }
}

internal class TooltipSubSpellEnumWidthModifier : BaseTooltipWidthModifier<TooltipFeatureSubSpellsEnumerator>
{
    protected override void Modify()
    {
        var table = Parent.table;
        var width = PaddedWidth;
        SizeWithAnchors(table, width);
        for (var i = 0; i < table.childCount; i++)
        {
            var line = table.GetChild(i).GetComponent<FeatureElementSubSpell>();
            if (!line) { continue; }

            SizeWithAnchors(line.RectTransform, width);
        }
    }
}

internal class TooltipFeatureSpellParamsWidthModifier : BaseTooltipWidthModifier<TooltipFeatureSpellParameters>
{
    private const string VerticalLayout = "VerticalLayout";

    protected override void Modify()
    {
        var width = PaddedWidth;
        SizeWithAnchors(Rect(Parent, VerticalLayout), width);

        for (var i = 0; i < Parent.verticalLayout.childCount; i++)
        {
            SizeWithAnchors(Parent.verticalLayout.GetChild(i), width);
        }
    }
}

internal class TooltipFeatureBaseMagicParamsWidthModifier
    : BaseTooltipWidthModifier<TooltipFeatureBaseMagicParameters>
{
    private const string Table = "Table";

    protected override void Modify()
    {
        FromEdge(Rect(Parent, Table), PaddedWidth);
    }
}

internal class TooltipFeatureTagsEnumWidthModifier : BaseTooltipWidthModifier<TooltipFeatureTagsEnumerator>
{
    private const string Label = "Background/PropertiesLabel";


    protected override void Modify()
    {
        var width = PaddedWidth;
        SizeWithAnchors(Parent.table, width);
        SizeWithAnchors(Rect(Parent, Label), width);
    }
}

internal class TooltipFeatureSpellAdvancementWidthMod : BaseTooltipWidthModifier<TooltipFeatureSpellAdvancement>
{
    private const string Title = "Title";
    private const string Label = "AdvancementLabel";

    protected override void Modify()
    {
        var width = PaddedWidth;
        FromEdge(Rect(Parent, Title), width);
        FromEdge(Rect(Parent, Label), width);
    }
}

internal class TooltipFeatureDeviceParametersWidthMod : BaseTooltipWidthModifier<TooltipFeatureDeviceParameters>
{
    protected override void Modify()
    {
        var width = PaddedWidth;
        SizeWithAnchors(Parent.usageGroup, width);
        SizeWithAnchors(Parent.attunementLabel, width);
    }
}

internal class
    TooltipFeatureItemPropertiesEnumWidthMod : BaseTooltipWidthModifier<TooltipFeatureItemPropertiesEnumerator>
{
    protected override void Modify()
    {
        SizeWithAnchors(Parent.propertiesTable, PaddedWidth);
    }
}

internal class TooltipFeatureDeviceFunctionsEnumWidthMod
    : BaseTooltipWidthModifier<TooltipFeatureDeviceFunctionsEnumerator>
{
    protected override void Modify()
    {
        SizeWithAnchors(Parent.functionsTable, PaddedWidth);
    }
}

internal class TooltipFeatureItemStatsWidthMod : BaseTooltipWidthModifier<TooltipFeatureItemStats>
{
    private const string SecondTable = "VerticalLayout/SecondTable";

    protected override void Modify()
    {
        var width = PaddedWidth;
        SizeWithAnchors(Parent.topTable, width);
        SizeWithAnchors(Rect(Parent, SecondTable), width);
    }
}

internal class TooltipFeatureWeaponParametersWidthMod : BaseTooltipWidthModifier<TooltipFeatureWeaponParameters>
{
    protected override void Modify()
    {
        SizeWithAnchors(Parent.masterTable, PaddedWidth);
    }
}

internal class TooltipFeatureArmorParamsWidthMod : BaseTooltipWidthModifier<TooltipFeatureArmorParameters>
{
    private const string HeaderLabel = "HeaderLabel";

    protected override void Modify()
    {
        var width = PaddedWidth;
        SizeWithAnchors(Parent.descriptionLabel, width);
        SizeWithAnchors(Rect(Parent, HeaderLabel), width);
    }
}

internal class TooltipFeatureLightSourceParamsWidthMod : BaseTooltipWidthModifier<TooltipFeatureLightSourceParameters>
{
    private const string HeaderLabel = "HeaderLabel";

    protected override void Modify()
    {
        var width = PaddedWidth;
        SizeWithAnchors(Parent.descriptionLabel, width);
        SizeWithAnchors(Rect(Parent, HeaderLabel), width);
    }
}

internal class TooltipFeaturePowerParamsWidthMod : BaseTooltipWidthModifier<TooltipFeaturePowerParameters>
{
    protected override void Modify()
    {
        var width = PaddedWidth;
        for (var i = 0; i < Parent.verticalLayout.childCount; i++)
        {
            SizeWithAnchors(Parent.verticalLayout.GetChild(i), width);
        }
    }
}

internal class TooltipFeaturePrerequisitesWidthMod : BaseTooltipWidthModifier<TooltipFeaturePrerequisites>
{
    private const string Header = "PrerequisitesTitle";

    protected override void Modify()
    {
        var width = PaddedWidth;
        SizeWithAnchors(Rect(Parent, Header), width);
        SizeWithAnchors(Parent.prerequisitesValue, width);
    }
}
