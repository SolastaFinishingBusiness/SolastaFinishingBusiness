using System;
using System.Collections.Generic;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;
using Object = UnityEngine.Object;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     The card the game's tooltip screen shows for a party hero hovered on the map, built from the game's creature
///     card (<see cref="Load" />). Only the class of the tooltip is changed, at the moment the game shows it
///     (<see cref="TryShow" />): the hero's world tooltip, its context, data and the game's choice of what to show
///     and when stay the game's own.
/// </summary>
internal static class HeroMapCard
{
    internal const string ClassName = "FinishingBusinessHeroMapCard";

    // the class the game gives a hero's world tooltip (GuiCharacter.SetupHeroDescriptionTooltip)
    private const string HeroClassName = "HeroDescription";

    private static GameObject _holder;
    private static bool _failureReported;

    /// <summary>
    ///     Registers the card's tooltip class, made from the game's creature card class (MonsterDefinition): its
    ///     panel and width, with the creature parts replaced by the hero parts. Its parts, in the creature card's
    ///     order:
    ///     <list type="bullet">
    ///         <item>
    ///             the header becomes <see cref="HeroMapCardHeader" /> (a hero portrait instead of a creature sprite);
    ///         </item>
    ///         <item>the hold line is kept as it is;</item>
    ///         <item>
    ///             the relationship and targeting part (TooltipFeatureCharacterDescription) is the game's own in the
    ///             quick view and, in the detailed view, a copy of it with the hero's adventure statistics under its
    ///             header (<see cref="HeroMapCardStatsLines" />; the game's own part in both views when the copy
    ///             can't be made); the advantage part (TooltipFeatureAdvantageTrends) is kept in both views;
    ///         </item>
    ///         <item>
    ///             the creature boxes become <see cref="HeroMapCardBoxes" /> (armour class, hit points, move), in the
    ///             detailed view only;
    ///         </item>
    ///         <item>the creature's lore and every other part are left out.</item>
    ///     </list>
    ///     When a part the creature card lacks (the relationship or advantage part) is in the hero tooltip class, it is
    ///     taken from there. Without the header or the boxes, no class is registered and heroes keep the game's
    ///     tooltip.
    /// </summary>
    internal static void Load(GuiManager gui)
    {
        if (gui.tooltipClassDefinitions.ContainsKey(ClassName))
        {
            return;
        }

        if (!gui.tooltipClassDefinitions.TryGetValue(GuiMonsterDefinition.TooltipClassMonsterDefinition,
                out var monsterClass))
        {
            Main.Error("HeroMapCard: the creature tooltip class is missing; heroes keep the game's tooltip");

            return;
        }

        gui.tooltipClassDefinitions.TryGetValue(HeroClassName, out var heroClass);

        if (!_holder)
        {
            // inactive, so the templates under it never run or draw
            _holder = new GameObject("FinishingBusinessHeroCardTemplates");
            _holder.SetActive(false);
            Object.DontDestroyOnLoad(_holder);
        }

        var features = new List<TooltipDefinitions.FeatureInfo>();
        var boxesSource = FindShapeBoxes(gui) ?? FindPrefab<TooltipFeatureMonsterBasicInfo>(monsterClass);
        var headerIndex = -1;
        var hasDescription = false;
        var hasTrends = false;
        var hasBoxes = false;

        foreach (var info in monsterClass.tooltipFeatures)
        {
            var part = info.featurePrefab ? info.featurePrefab.GetComponent<TooltipFeature>() : null;

            switch (part)
            {
                case TooltipFeatureHeader header when headerIndex < 0:
                {
                    var template = HeroMapCardHeader.MakeTemplate(_holder.transform, header);

                    if (!template)
                    {
                        break;
                    }

                    headerIndex = features.Count;
                    features.Add(Copy(info, template, info.scope));

                    break;
                }
                case TooltipFeatureHoldInfo:
                    features.Add(info);
                    break;
                case TooltipFeatureCharacterDescription when !hasDescription:
                    hasDescription = true;
                    InsertDescription(features, features.Count, info);
                    break;
                case TooltipFeatureAdvantageTrends when !hasTrends:
                    hasTrends = true;
                    features.Add(Copy(info, info.featurePrefab, TooltipDefinitions.Scope.All));
                    break;
                case TooltipFeatureMonsterBasicInfo when !hasBoxes:
                {
                    var boxes = boxesSource
                        ? HeroMapCardBoxes.MakeTemplate(_holder.transform, boxesSource)
                        : null;

                    if (!boxes)
                    {
                        break;
                    }

                    hasBoxes = true;
                    features.Add(Copy(info, boxes, TooltipDefinitions.Scope.Detailed));

                    break;
                }
            }
        }

        if (headerIndex < 0 || !hasBoxes)
        {
            Main.Error("HeroMapCard: the hero card's header or boxes could not be made; heroes keep the game's tooltip");

            return;
        }

        // the relationship and advantage parts, when the creature card lacks them, come right after the header and
        // its hold line, as in the creature card
        var insertAt = headerIndex + 1;

        while (insertAt < features.Count &&
               features[insertAt].featurePrefab.GetComponent<TooltipFeature>() is TooltipFeatureHoldInfo)
        {
            insertAt++;
        }

        if (!hasDescription && heroClass && TryFind<TooltipFeatureCharacterDescription>(heroClass, out var description))
        {
            insertAt += InsertDescription(features, insertAt, description);
        }

        if (!hasTrends && heroClass && TryFind<TooltipFeatureAdvantageTrends>(heroClass, out var trends))
        {
            features.Insert(insertAt, Copy(trends, trends.featurePrefab, TooltipDefinitions.Scope.All));
        }

        var definition = GuiTooltipClassDefinitionBuilder
            .Create(monsterClass, ClassName)
            .SetGuiPresentationNoContent()
            .AddToDB();

        // a list of its own, so the creature class's list is never changed
        definition.tooltipFeatures = features;
        gui.tooltipClassDefinitions.Add(definition.Name, definition);
    }

    /// <summary>
    ///     Shows a party hero's world tooltip with the hero card, in place of the game's own call to its tooltip
    ///     screen (GuiManager.ShowTooltipScreen, whose checks and secondary tooltip this repeats). True when it did;
    ///     false leaves the game to show the tooltip as it would, which it does for every other tooltip, when the
    ///     card is off (<c>EnableHeroCardOnMapHover</c>, read from this computer's own settings) or not registered,
    ///     and after a failure (reported once per launch).
    ///     <para>
    ///         The card applies to a hero's tooltip on the map (the game's GraphicsTooltip on the hero's
    ///         WorldLocationCharacter, class HeroDescription) whose hero is a party member on this location: other
    ///         players' heroes included, guests left out. A hero in another form is a creature to the game, whose
    ///         tooltip is the creature card already; it never reaches this test.
    ///     </para>
    /// </summary>
    internal static bool TryShow(GuiManager gui, ITooltip tooltip)
    {
        try
        {
            // this computer's own choice: in a multiplayer room Main.Settings is the host's copy
            if (!MultiplayerSessionContext.SettingsToSave.EnableHeroCardOnMapHover ||
                !gui.enabledTooltips ||
                tooltip == null ||
                tooltip.Disabled ||
                tooltip.TooltipClass != HeroClassName ||
                !IsPartyHeroOnMap(tooltip) ||
                !gui.tooltipClassDefinitions.TryGetValue(ClassName, out var definition))
            {
                return false;
            }

            GuiTooltipClassDefinition secondary = null;

            if (tooltip.SecondaryTooltip != null)
            {
                var secondaryName = string.IsNullOrEmpty(tooltip.SecondaryTooltip.TooltipClass)
                    ? "Default"
                    : tooltip.SecondaryTooltip.TooltipClass;

                gui.tooltipClassDefinitions.TryGetValue(secondaryName, out secondary);
            }

            gui.tooltipScreen.ShowTooltip(tooltip, definition, secondary);

            return true;
        }
        catch (Exception exception)
        {
            if (!_failureReported)
            {
                _failureReported = true;
                Main.Error($"HeroMapCard: showing the hero card failed: {exception}");
            }

            return false;
        }
    }

    /// <summary>
    ///     Makes the game show the hovered tooltip again at its next update, so a change of the card's setting shows
    ///     at once: the game redraws its tooltip only when the tooltip object or the Alt key changes
    ///     (GuiManager.UpdateTooltip), and the hovered hero's tooltip object stays the same.
    /// </summary>
    internal static void Refresh()
    {
        if (ServiceRepository.GetService<IGuiService>() is GuiManager gui)
        {
            gui.previousTooltip = null;
        }
    }

    private static bool IsPartyHeroOnMap(ITooltip tooltip)
    {
        return tooltip is GraphicsTooltip graphicsTooltip &&
               graphicsTooltip.GetComponent<WorldLocationCharacter>() &&
               tooltip.DataProvider is GuiCharacter &&
               tooltip.Context is GameLocationCharacter { RulesetCharacter: RulesetCharacterHero } character &&
               ServiceRepository.GetService<IGameLocationCharacterService>() is { } characterService &&
               characterService.PartyCharacters.Contains(character);
    }

    // Puts the relationship part in at the index: the game's own part for the quick view (Scope.Simplified) and the
    // copy with the statistics lines for the detailed view (Scope.Detailed); the tooltip screen sets up a part when
    // its scope is All or the view's own (TooltipPanel.SetupFeatures), so exactly one of the two shows. The game's
    // part with Scope.All when the copy can't be made. Returns how many entries were put in.
    private static int InsertDescription(
        List<TooltipDefinitions.FeatureInfo> features, int index, TooltipDefinitions.FeatureInfo info)
    {
        var withStats = HeroMapCardStatsLines.MakeTemplate(_holder.transform, info.featurePrefab);

        if (!withStats)
        {
            features.Insert(index, Copy(info, info.featurePrefab, TooltipDefinitions.Scope.All));

            return 1;
        }

        features.Insert(index, Copy(info, info.featurePrefab, TooltipDefinitions.Scope.Simplified));
        features.Insert(index + 1, Copy(info, withStats, TooltipDefinitions.Scope.Detailed));

        return 2;
    }

    private static TooltipDefinitions.FeatureInfo Copy(
        TooltipDefinitions.FeatureInfo info, GameObject prefab, TooltipDefinitions.Scope scope)
    {
        return new TooltipDefinitions.FeatureInfo
        {
            featurePrefab = prefab, scope = scope, verticalLayout = info.verticalLayout, fixedY = info.fixedY
        };
    }

    private static bool TryFind<T>(GuiTooltipClassDefinition tooltipClass, out TooltipDefinitions.FeatureInfo found)
        where T : TooltipFeature
    {
        foreach (var info in tooltipClass.tooltipFeatures)
        {
            if (info.featurePrefab && info.featurePrefab.GetComponent<T>())
            {
                found = info;

                return true;
            }
        }

        found = default;

        return false;
    }

    private static T FindPrefab<T>(GuiTooltipClassDefinition tooltipClass) where T : TooltipFeature
    {
        return TryFind<T>(tooltipClass, out var info) ? info.featurePrefab.GetComponent<T>() : null;
    }

    // The game's boxes part that holds only the armour class, hit point and move boxes (the
    // TooltipFeatureMonsterShapeInfo prefab, which carries a TooltipFeatureMonsterBasicInfo component). Null when no
    // tooltip class has it; the creature card's own boxes part is used then, with its knowledge and challenge row
    // hidden.
    private static TooltipFeatureMonsterBasicInfo FindShapeBoxes(GuiManager gui)
    {
        foreach (var tooltipClass in gui.tooltipClassDefinitions.Values)
        {
            foreach (var info in tooltipClass.tooltipFeatures)
            {
                if (info.featurePrefab &&
                    info.featurePrefab.name == "TooltipFeatureMonsterShapeInfo" &&
                    info.featurePrefab.TryGetComponent<TooltipFeatureMonsterBasicInfo>(out var boxes))
                {
                    return boxes;
                }
            }
        }

        return null;
    }
}
