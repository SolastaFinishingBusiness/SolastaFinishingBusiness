using System;
using System.Linq;
using HarmonyLib;
using SolastaUnfinishedBusiness.Api.LanguageExtensions;
using SolastaUnfinishedBusiness.Api.ModKit;
using SolastaUnfinishedBusiness.Api.ModKit.Utility;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.ItemCrafting;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Displays;

internal static class CraftingAndItems
{
    private static readonly (string, Func<ItemDefinition, bool>)[] ItemsFilters =
    [
        (Gui.Localize("MainMenu/&CharacterSourceToggleAllTitle"), _ => true),
        (Gui.Localize("Equipment/&ItemTypeAmmunitionTitle"), a => a.IsAmmunition),
        (Gui.Localize("MerchantCategory/&ArmorTitle"), a => a.IsArmor),
        (Gui.Localize("MerchantCategory/&DocumentTitle"), a => a.IsDocument),
        (Gui.Localize("Equipment/&ItemTypeSpellFocusTitle"), a => a.IsFocusItem),
        (Gui.Localize("Screen/&TravelFoodTitle"), a => a.IsFood),
        (Gui.Localize("Equipment/&ItemTypeLightSourceTitle"), a => a.IsLightSourceItem),
        (Gui.Localize("Equipment/&SpellbookTitle"), a => a.IsSpellbook),
        (Gui.Localize("Equipment/&ItemTypeStarterPackTitle"), a => a.IsStarterPack),
        (Gui.Localize("Screen/&ProficiencyToggleToolTitle"), a => a.IsTool),
        (Gui.Localize("Merchant/&DungeonMakerMagicalDevicesTitle"), a => a.IsUsableDevice),
        (Gui.Localize("MerchantCategory/&WeaponTitle"), a => a.IsWeapon),
        (Gui.Localize("Tooltip/&TagFactionRelicTitle"), a => a.IsFactionRelic)
    ];

    private static readonly string[] ItemsFiltersLabels = ItemsFilters.Select(x => x.Item1).ToArray();

    private static readonly (string, Func<ItemDefinition, bool>)[] ItemsItemTagsFilters =
    [
        .. TagsDefinitions.AllItemTags
            .Select<string, (string, Func<ItemDefinition, bool>)>(x =>
                (Gui.Localize($"Tooltip/&Tag{x}Title"), a => a.ItemTags.Contains(x)))
            .AddItem((Gui.Localize("MainMenu/&CharacterSourceToggleAllTitle"), _ => true))
            .OrderBy(x => x.Item1)
    ];

    private static readonly int WeaponIndexItemFilters =
        Array.FindIndex(ItemsFilters, x => x.Item1 == Gui.Localize("MerchantCategory/&WeaponTitle"));

    private static readonly string[] ItemsItemTagsFiltersLabels = ItemsItemTagsFilters.Select(x => x.Item1).ToArray();

    private static readonly (string, Func<ItemDefinition, bool>)[] ItemsWeaponTagsFilters =
    [
        .. TagsDefinitions.AllWeaponTags
            .Select<string, (string, Func<ItemDefinition, bool>)>(x =>
                (Gui.Localize($"Tooltip/&Tag{x}Title"),
                    a => a.IsWeapon && a.WeaponDescription.WeaponTags.Contains(x)))
            .AddItem((Gui.Localize("MainMenu/&CharacterSourceToggleAllTitle"), _ => true))
            .AddItem((Gui.Localize("Tooltip/&TagRangeTitle"),
                a => a.IsWeapon && a.WeaponDescription.WeaponTags.Contains("Range")))
            .OrderBy(x => x.Item1)
    ];

    private static readonly int AllTitleIndexWeaponTagsFilters =
        Array.FindIndex(ItemsWeaponTagsFilters,
            x => x.Item1 == Gui.Localize("MainMenu/&CharacterSourceToggleAllTitle"));

    private static readonly string[] ItemsWeaponTagsFiltersLabels =
        ItemsWeaponTagsFilters.Select(x => x.Item1).ToArray();

    private static Vector2 ItemPosition { get; set; } = Vector2.zero;

    private static int CurrentItemsFilterIndex { get; set; }

    private static int CurrentItemsItemTagsFilterIndex { get; set; }

    private static int CurrentItemsWeaponTagsFilterIndex { get; set; }

    private static string CurrentItemsSearchText = "";

    internal static void DisplayCraftingAndItems()
    {
        UI.Label();
        UI.Label();

        DisplayGeneral();
        DisplayCrafting();
        DisplayLegendaryTweaks();
        DisplayItems();

        UI.Label();
    }

    private static void DisplayGeneral()
    {
        var toggle = MenuDraft.Local.DisplayItemsGeneralToggle;
        if (UI.DisclosureToggle(Gui.Localize("ModUi/&General"), ref toggle, 200))
        {
            MenuDraft.Local.DisplayItemsGeneralToggle = toggle;
        }

        if (!MenuDraft.Local.DisplayItemsGeneralToggle)
        {
            return;
        }

        UI.Label();

        toggle = MenuDraft.Shared.AllowAnyClassToUseArcaneShieldstaff;
        if (UI.Toggle(Gui.Localize("ModUi/&ArcaneShieldstaffOptions"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AllowAnyClassToUseArcaneShieldstaff = toggle;
            MenuDraft.Run(() => ItemCraftingMerchantContext.SwitchAttuneArcaneShieldstaff());
        }

        toggle = MenuDraft.Shared.IdentifyAfterRest;
        if (UI.Toggle(Gui.Localize("ModUi/&IdentifyAfterRest"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.IdentifyAfterRest = toggle;
        }

        toggle = MenuDraft.Shared.IncreaseMaxAttunedItems;
        if (UI.Toggle(Gui.Localize("ModUi/&IncreaseMaxAttunedItems"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.IncreaseMaxAttunedItems = toggle;
        }

        toggle = MenuDraft.Shared.RemoveAttunementRequirements;
        if (UI.Toggle(Gui.Localize("ModUi/&RemoveAttunementRequirements"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.RemoveAttunementRequirements = toggle;
            MenuDraft.Run(() => ItemCraftingMerchantContext.SwitchRemoveAttunementRequirements());
        }

        UI.Label();

        toggle = MenuDraft.Shared.AllowAnyClassToWearSylvanArmor;
        if (UI.Toggle(Gui.Localize("ModUi/&AllowAnyClassToWearSylvanArmor"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AllowAnyClassToWearSylvanArmor = toggle;
            MenuDraft.Run(() => CustomItemsContext.SwitchUniversalSylvanArmorAndLightbringer());
        }

        toggle = MenuDraft.Shared.AllowClubsToBeThrown;
        if (UI.Toggle(Gui.Localize("ModUi/&AllowClubsToBeThrown"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AllowClubsToBeThrown = toggle;
            MenuDraft.Run(() => CustomItemsContext.SwitchAllowClubsToBeThrown());
        }

        toggle = MenuDraft.Shared.AllMagicThrownReturn;
        if (UI.Toggle(Gui.Localize("ModUi/&AllMagicThrownReturn"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AllMagicThrownReturn = toggle;
            MenuDraft.Run(() => CustomItemsContext.SwitchAllMagicThrownReturn());
        }

        toggle = MenuDraft.Shared.UseOfficialFoodRationsWeight;
        if (UI.Toggle(Gui.Localize("ModUi/&UseOfficialFoodRationsWeight"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.UseOfficialFoodRationsWeight = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchOfficialFoodRationsWeight());
        }

        toggle = MenuDraft.Shared.MakeAllMagicStaveArcaneFoci;
        if (UI.Toggle(Gui.Localize("ModUi/&MakeAllMagicStaveArcaneFoci"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.MakeAllMagicStaveArcaneFoci = toggle;
            MenuDraft.Run(() => CustomItemsContext.SwitchMagicStaffFoci());
        }

        toggle = MenuDraft.Shared.FixRingOfRegenerationHealRate;
        if (UI.Toggle(Gui.Localize("ModUi/&FixRingOfRegenerationHealRate"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.FixRingOfRegenerationHealRate = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchRingOfRegenerationHealRate());
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnablePoisonsBonusAction2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnablePoisonsBonusAction2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnablePoisonsBonusAction2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchPoisonsBonusAction());
        }

        toggle = MenuDraft.Shared.EnablePotionsBonusAction2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnablePotionsBonusAction2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnablePotionsBonusAction2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchPotionsBonusAction());
        }

        toggle = MenuDraft.Shared.KeepInvisibilityWhenUsingItems;
        if (UI.Toggle(Gui.Localize("ModUi/&KeepInvisibilityWhenUsingItems"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.KeepInvisibilityWhenUsingItems = toggle;
        }

        toggle = MenuDraft.Shared.IgnoreHandXbowFreeHandRequirements;
        if (UI.Toggle(Gui.Localize("ModUi/&IgnoreHandXbowFreeHandRequirements"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.IgnoreHandXbowFreeHandRequirements = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnableStackableAxesAndDaggers;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableStackableAxesAndDaggers"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableStackableAxesAndDaggers = toggle;
            MenuDraft.Run(() => ItemCraftingMerchantContext.SwitchStackableAxesAndDaggers());
        }

        toggle = MenuDraft.Shared.EnableStackableArtItems;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableStackableArtItems"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableStackableArtItems = toggle;
            MenuDraft.Run(() => ItemCraftingMerchantContext.SwitchStackableArtItems());
        }

        toggle = MenuDraft.Shared.EnableVersatileAmmunitionSlots;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableVersatileAmmunitionSlots"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableVersatileAmmunitionSlots = toggle;
            MenuDraft.Run(() => ItemCraftingMerchantContext.SwitchVersatileInventorySlots());
        }

        toggle = MenuDraft.Shared.EnableVersatileOffHandSlot;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableVersatileOffHandSlot"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableVersatileOffHandSlot = toggle;
            MenuDraft.Run(() => ItemCraftingMerchantContext.SwitchVersatileInventorySlots());
        }

        UI.Label();

        toggle = MenuDraft.Shared.AddNewScrollsToShops;
        if (UI.Toggle(Gui.Localize(Gui.Localize("ModUi/&AddNewScrollsToShops")), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AddNewScrollsToShops = toggle;
            MenuDraft.Run(() => ShopStockContext.Sync());
        }

        toggle = MenuDraft.Shared.AddNewScrollsToTreasure;
        if (UI.Toggle(Gui.Localize(Gui.Localize("ModUi/&AddNewScrollsToTreasure")), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AddNewScrollsToTreasure = toggle;
            MenuDraft.Run(() => ScrollsData.SwitchScrollsInTreasure());
        }

        toggle = MenuDraft.Shared.AddCustomIconsToOfficialItems;
        if (UI.Toggle(Gui.Localize(Gui.Localize("ModUi/&AddCustomIconsToOfficialItems")), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AddCustomIconsToOfficialItems = toggle;
            MenuDraft.Run(() => ItemCraftingMerchantContext.SwitchCustomIcons());
        }

        toggle = MenuDraft.Shared.DisableAutoEquip;
        if (UI.Toggle(Gui.Localize("ModUi/&DisableAutoEquip"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.DisableAutoEquip = toggle;
        }

        toggle = MenuDraft.Shared.EnableInventoryFilteringAndSorting;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableInventoryFilteringAndSorting"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableInventoryFilteringAndSorting = toggle;
            MenuDraft.Run(() => InventoryManagementContext.RefreshControlsVisibility());
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnableInventoryTaintNonProficientItemsRed;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableInventoryTaintNonProficientItemsRed"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableInventoryTaintNonProficientItemsRed = toggle;
        }

        toggle = MenuDraft.Shared.EnableInventoryTintKnownRecipesRed;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableInventoryTintKnownRecipesRed"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableInventoryTintKnownRecipesRed = toggle;
        }

        UI.Label();

        var intValue = MenuDraft.Shared.SetBeltOfDwarvenKindBeardChances;
        if (UI.Slider(Gui.Localize("ModUi/&SetBeltOfDwarvenKindBeardChances"), ref intValue,
                0, 100, 50, "%", UI.Width(500f)))
        {
            MenuDraft.Shared.SetBeltOfDwarvenKindBeardChances = intValue;
            MenuDraft.Run(() => ItemCraftingMerchantContext.SwitchSetBeltOfDwarvenKindBeardChances());
        }
    }

    private static void DisplayCrafting()
    {
        UI.Label();

        var toggle = MenuDraft.Local.DisplayCraftingToggle;
        if (UI.DisclosureToggle(Gui.Localize("ModUi/&Crafting"), ref toggle, 200))
        {
            MenuDraft.Local.DisplayCraftingToggle = toggle;
        }

        if (!MenuDraft.Local.DisplayCraftingToggle)
        {
            return;
        }

        UI.Label();

        toggle = MenuDraft.Shared.ShowCraftingRecipeInDetailedTooltips;
        if (UI.Toggle(Gui.Localize("ModUi/&ShowCraftingRecipeInDetailedTooltips"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.ShowCraftingRecipeInDetailedTooltips = toggle;
        }

        toggle = MenuDraft.Shared.ShowCraftedItemOnRecipeIcon;
        if (UI.Toggle(Gui.Localize("ModUi/&ShowCraftedItemOnRecipeIcon"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.ShowCraftedItemOnRecipeIcon = toggle;
        }

        if (MenuDraft.Shared.ShowCraftedItemOnRecipeIcon)
        {
            toggle = MenuDraft.Shared.SwapCraftedItemAndRecipeIcons;
            if (UI.Toggle(Gui.Localize("ModUi/&SwapCraftedItemAndRecipeIcons"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.SwapCraftedItemAndRecipeIcons = toggle;
            }
        }

        toggle = MenuDraft.Shared.LearnAllScrollRecipes;
        if (UI.Toggle(Gui.Localize("ModUi/&LearnAllScrollRecipes"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.LearnAllScrollRecipes = toggle;
        }

        UI.Label();

        var intValue = MenuDraft.Shared.RecipeCost;
        if (UI.Slider(Gui.Localize("ModUi/&RecipeCost"), ref intValue, 1, 500, 200, "G", UI.AutoWidth()))
        {
            MenuDraft.Shared.RecipeCost = intValue;
            MenuDraft.Run(() => CraftingContext.UpdateRecipeCost());
        }

        intValue = MenuDraft.Shared.TotalCraftingTimeModifier;
        if (UI.Slider(Gui.Localize("ModUi/&TotalCraftingTimeModifier"), ref intValue, 0, 100, 0, "%", UI.AutoWidth()))
        {
            MenuDraft.Shared.TotalCraftingTimeModifier = intValue;
        }

        toggle = MenuDraft.Shared.CraftWithBaseInsteadOfPrimed;
        if (UI.Toggle(Gui.Localize("ModUi/&CraftWithBaseInsteadOfPrimed"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.CraftWithBaseInsteadOfPrimed = toggle;
        }

        toggle = MenuDraft.Shared.WarnBeforeCrafting;
        if (UI.Toggle(Gui.Localize("ModUi/&WarnBeforeCrafting"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.WarnBeforeCrafting = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.AddNewWeaponsAndRecipesToShops;
        if (UI.Toggle(Gui.Localize(Gui.Localize("ModUi/&AddNewWeaponsAndRecipesToShops")), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AddNewWeaponsAndRecipesToShops = toggle;
            MenuDraft.Run(() => ShopStockContext.Sync());
            MenuDraft.Run(() => ItemRecipeGenerationHelper.SwitchRecipeIngredients());
        }

        if (MenuDraft.Shared.AddNewWeaponsAndRecipesToShops)
        {
            toggle = MenuDraft.Shared.NewWeaponsAndRecipesBaseInsteadOfPrimed;
            if (UI.Toggle(Gui.Localize("ModUi/&NewWeaponsAndRecipesBaseInsteadOfPrimed"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.NewWeaponsAndRecipesBaseInsteadOfPrimed = toggle;
                MenuDraft.Run(() => ItemRecipeGenerationHelper.SwitchRecipeIngredients());
            }

            toggle = MenuDraft.Shared.NewWeaponsAndRecipesSimplified;
            if (UI.Toggle(Gui.Localize("ModUi/&NewWeaponsAndRecipesSimplified"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.NewWeaponsAndRecipesSimplified = toggle;
                MenuDraft.Run(() => ItemRecipeGenerationHelper.SwitchRecipeIngredients());
            }
        }

        toggle = CraftingContext.RecipeBooks.Keys.Count == MenuDraft.Shared.CraftingInStore.Count;
        if (UI.Toggle(Gui.Localize("ModUi/&AddAllToStore"), ref toggle, UI.Width(125f)))
        {
            MenuDraft.Shared.CraftingInStore.Clear();

            if (toggle)
            {
                MenuDraft.Shared.CraftingInStore.AddRange(CraftingContext.RecipeBooks.Keys);
            }

            MenuDraft.Run(() => CraftingContext.SwitchBooksInStore());
        }

        UI.Label();

        var keys = CraftingContext.RecipeBooks.Keys;
        var current = 0;
        var count = keys.Count;

        const int MAX_COLS = 4;
        const float WIDTH = 220f;

        while (current < count)
        {
            var cols = 0;

            using (UI.HorizontalScope())
            {
                while (current < count && cols < MAX_COLS)
                {
                    var key = keys.ElementAt(current);
                    var category = CraftingContext.RecipeTitles[key];

                    toggle = MenuDraft.Shared.CraftingInStore.Contains(key);
                    // ReSharper disable once InvertIf
                    if (UI.Toggle(Gui.Format("ModUi/&AddToStore", category), ref toggle, UI.Width(WIDTH)))
                    {
                        if (toggle)
                        {
                            MenuDraft.Shared.CraftingInStore.Add(key);
                        }
                        else
                        {
                            MenuDraft.Shared.CraftingInStore.Remove(key);
                        }

                        MenuDraft.Run(() => CraftingContext.SwitchBooksInStore());
                    }

                    cols++;
                    current++;
                }

                if (current < count)
                {
                    continue;
                }

                while (cols < MAX_COLS)
                {
                    UI.Space(WIDTH);

                    cols++;
                }
            }
        }
    }

    private static void DisplayLegendaryTweaks()
    {
        UI.Label();
        var toggle = MenuDraft.Shared.LegendaryTweaksToggle;
        if (UI.DisclosureToggle(Gui.Localize("ModUi/&LegendaryTweaksTitle"), ref toggle, 200))
        {
            MenuDraft.Shared.LegendaryTweaksToggle = toggle;
        }

        if (!MenuDraft.Shared.LegendaryTweaksToggle)
        {
            return;
        }

        UI.Label(Gui.Localize("ModUi/&LegendaryTweaksDetails"));
        UI.Label();

        foreach (var pair in CustomizedWeaponTypesContext.AvailableTransforms)
        {
            var item = pair.Key;
            var sel = MenuDraft.Shared.WeaponTweakedTypes.GetValueOrDefault(item.name);
            var name = GuiItemTweaks.FormatTitle(item).Khaki().Bold();
            var baseType = pair.Value[0];
            UI.Label($"{name} ({baseType})");
            using (UI.HorizontalScope())
            {
                for (var index = 0; index < pair.Value.Count; index++)
                {
                    var form = pair.Value[index];
                    if (sel == index) { form = form.Orange().Bold(); }

                    var idx = index;
                    UI.ActionButton(form, () => { CustomizedWeaponTypesContext.SelectTransform(item, idx); });
                }
            }

            UI.Label();
        }
    }

    private static void DisplayItems()
    {
        var toggle = MenuDraft.Local.DisplayItemsToggle;

        UI.Label();

        if (UI.DisclosureToggle(Gui.Localize("ModUi/&Items"), ref toggle))
        {
            MenuDraft.Local.DisplayItemsToggle = toggle;
        }

        if (!MenuDraft.Local.DisplayItemsToggle)
        {
            return;
        }

        UI.Label();

        var characterInspectionScreen = Gui.GuiService.GetScreen<CharacterInspectionScreen>();

        if (!characterInspectionScreen.Visible || characterInspectionScreen.externalContainer == null)
        {
            UI.Label(Gui.Localize("ModUi/&ItemsHelp1"));

            return;
        }

        using (UI.HorizontalScope())
        {
            UI.Space(40f);
            UI.Label("Category".Bold(), UI.Width(100f));

            if (CurrentItemsFilterIndex == WeaponIndexItemFilters /* Weapons */)
            {
                UI.Space(40f);
                UI.Label("Weapon Tag".Bold(), UI.Width(100f));
            }

            UI.Space(40f);
            UI.Label("Item Tag".Bold(), UI.Width(100f));

            UI.Space(40f);
            using (UI.VerticalScope())
            {
                using (UI.HorizontalScope())
                {
                    UI.Label(Gui.Localize("Screen/&SearchByNameTitle"));
                    UI.Space(5f);
                    UI.TextField(ref CurrentItemsSearchText, options: UI.Width(200f));
                }

                UI.Label(Gui.Localize("ModUi/&ItemsHelp2"));
            }
        }

        using (UI.HorizontalScope(UI.Width(800f), UI.Height(400)))
        {
            var intValue = CurrentItemsFilterIndex;
            if (UI.SelectionGrid(
                    ref intValue,
                    ItemsFiltersLabels,
                    ItemsFiltersLabels.Length,
                    1, UI.Width(140f)))
            {
                CurrentItemsFilterIndex = intValue;

                if (CurrentItemsFilterIndex != WeaponIndexItemFilters /* Weapons */)
                {
                    CurrentItemsWeaponTagsFilterIndex = AllTitleIndexWeaponTagsFilters;
                }
            }

            if (CurrentItemsFilterIndex == WeaponIndexItemFilters /* Weapons */)
            {
                intValue = CurrentItemsWeaponTagsFilterIndex;
                if (UI.SelectionGrid(
                        ref intValue,
                        ItemsWeaponTagsFiltersLabels,
                        ItemsWeaponTagsFiltersLabels.Length,
                        1, UI.Width(140f)))
                {
                    CurrentItemsWeaponTagsFilterIndex = intValue;
                }
            }

            intValue = CurrentItemsItemTagsFilterIndex;
            if (UI.SelectionGrid(
                    ref intValue,
                    ItemsItemTagsFiltersLabels,
                    ItemsItemTagsFiltersLabels.Length,
                    1, UI.Width(140f)))
            {
                CurrentItemsItemTagsFilterIndex = intValue;
            }

            DisplayItemsBox();
        }
    }

    private static void DisplayItemsBox()
    {
        var service = ServiceRepository.GetService<IGamingPlatformService>();
        var characterInspectionScreen = Gui.GuiService.GetScreen<CharacterInspectionScreen>();
        var rulesetItemFactoryService = ServiceRepository.GetService<IRulesetItemFactoryService>();
        var characterName = characterInspectionScreen.InspectedCharacter.Name;

        var filter = CurrentItemsSearchText.ToLower();

        var items = DatabaseRepository.GetDatabase<ItemDefinition>()
            .Where(x => !x.guiPresentation.Hidden)
            .Where(x => ItemsFilters[CurrentItemsFilterIndex].Item2(x))
            .Where(x => ItemsItemTagsFilters[CurrentItemsItemTagsFilterIndex].Item2(x))
            .Where(x => ItemsWeaponTagsFilters[CurrentItemsWeaponTagsFilterIndex].Item2(x))
            .Where(x => service.IsContentPackAvailable(x.ContentPack))
            .Where(x => string.IsNullOrEmpty(filter) || GuiItemTweaks.FormatTitle(x).ToLower().Contains(filter))
            .OrderBy(GuiItemTweaks.FormatTitle);

        using var scrollView =
            new GUILayout.ScrollViewScope(ItemPosition, UI.AutoWidth(), UI.AutoHeight());

        ItemPosition = scrollView.scrollPosition;

        foreach (var item in items)
        {
            using (UI.HorizontalScope())
            {
                UI.ActionButton("+".Bold().Red(), () =>
                    {
                        var rulesetItem = rulesetItemFactoryService.CreateStandardItem(item, true, characterName);

                        characterInspectionScreen.externalContainer.AddSubItem(rulesetItem);
                    },
                    UI.Width(30f));

                UI.Label(GuiItemTweaks.FormatTitle(item), UI.AutoWidth());
            }
        }
    }
}
