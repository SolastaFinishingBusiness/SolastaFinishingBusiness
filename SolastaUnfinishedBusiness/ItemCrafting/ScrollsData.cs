using System;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.UI;
using static RuleDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper;
using Resources = SolastaUnfinishedBusiness.Properties.Resources;

namespace SolastaUnfinishedBusiness.ItemCrafting;

internal static class ScrollsData
{
    static readonly Dictionary<int, int> ScrollCostBySpellLevel = new()
    {
        { 1, 30 },
        { 2, 100 },
        { 3, 300 },
        { 4, 600 },
        { 5, 1200 },
        { 6, 2000 },
        { 7, 3500 },
        { 8, 5000 },
        { 9, 8000 }
    };

    static readonly Dictionary<int, ItemRarity> ScrollRarityBySpellLevel = new()
    {
        { 1, ItemRarity.Common },
        { 2, ItemRarity.Common },
        { 3, ItemRarity.Uncommon },
        { 4, ItemRarity.Uncommon },
        { 5, ItemRarity.Rare },
        { 6, ItemRarity.Rare },
        { 7, ItemRarity.VeryRare },
        { 8, ItemRarity.VeryRare },
        { 9, ItemRarity.Legendary }
    };

    static readonly Dictionary<int, AssetReferenceSprite> ScrollIconsBySpellLevel = new()
    {
        { 1, Sprites.GetSprite("ScrollLevel1", Resources.ScrollLevel1, 123) },
        { 2, Sprites.GetSprite("ScrollLevel2", Resources.ScrollLevel2, 123) },
        { 3, Sprites.GetSprite("ScrollLevel3", Resources.ScrollLevel3, 123) },
        { 4, Sprites.GetSprite("ScrollLevel4", Resources.ScrollLevel4, 123) },
        { 5, Sprites.GetSprite("ScrollLevel5", Resources.ScrollLevel5, 123) },
        { 6, Sprites.GetSprite("ScrollLevel6", Resources.ScrollLevel6, 123) },
        { 7, Sprites.GetSprite("ScrollLevel7", Resources.ScrollLevel7, 123) },
        { 8, Sprites.GetSprite("ScrollLevel8", Resources.ScrollLevel8, 123) },
        { 9, Sprites.GetSprite("ScrollLevel9", Resources.ScrollLevel9, 123) }
    };

    private static readonly Dictionary<int, List<ItemDefinition>> ScrollsByLevel = [];

    // Every scroll the mod builds for its own spells, whichever level.
    private static readonly HashSet<ItemDefinition> ModScrolls = [];

    private static readonly ItemFlagDefinition ScrollSpellFlag = BuildSpellFlag();

    internal static void LateLoad()
    {
        foreach (var spell in SpellsContext.Spells
                     .Where(s => s.SpellLevel > 0 && s.ContentPack == CeContentPackContext.CeContentPack))
        {
            BuildScroll(spell);
        }

        if (Main.Settings.AddNewScrollsToShops)
        {
            AddScrollsToMerchants();
        }

        if (Main.Settings.AddNewScrollsToTreasure)
        {
            AddScrollsToTreasureTables();
        }

        foreach (var item in DatabaseRepository.GetDatabase<ItemDefinition>())
        {
            if (!IsScrollItem(item)) { continue; }

            item.ItemPresentation.ItemFlags.TryAdd(ScrollSpellFlag);
        }
    }

    private static void AddScrollsToMerchants()
    {
        foreach (var merchant in DatabaseRepository.GetDatabase<MerchantDefinition>())
        {
            AddScrollsToMerchant(merchant);
        }
    }

    private static void AddScrollsToTreasureTables()
    {
        Dictionary<int, TreasureData> dataByLevel = [];
        foreach (var treasure in DatabaseRepository.GetDatabase<TreasureTableDefinition>())
        {
            dataByLevel.Clear();
            foreach (var option in treasure.TreasureOptions)
            {
                if (!IsScrollItem(option.ItemDefinition)) { continue; }

                var spell = GetScrollSpell(option.ItemDefinition);

                if (!dataByLevel.TryGetValue(spell.SpellLevel, out var data))
                {
                    data = new TreasureData();
                    dataByLevel.Add(spell.SpellLevel, data);
                }

                data.amount += option.amount;
                data.odds += option.odds;
                data.count++;
            }

            foreach (var pair in dataByLevel)
            {
                var level = pair.Key;
                var data = pair.Value;

                var amount = (int)Math.Round((float)data.amount / data.count);
                var odds = (int)Math.Round((float)data.odds / data.count);

                foreach (var scroll in ScrollsByLevel[level])
                {
                    treasure.TreasureOptions.Add(new TreasureOption
                    {
                        itemDefinition = scroll,
                        amount = amount,
                        odds = odds
                    });
                }

                if (level == 8)
                {
                    foreach (var scroll in ScrollsByLevel[9])
                    {
                        treasure.TreasureOptions.Add(new TreasureOption
                        {
                            itemDefinition = scroll,
                            amount = amount,
                            odds = odds
                        });
                    }
                }
            }
        }
    }

    internal static bool IsScrollItem(ItemDefinition item)
    {
        return item != null
               && item is { isUsableDevice: true }
               && item.UsableDeviceDescription.UsableDeviceTags.Contains(TagsDefinitions.UsableDeviceTagScroll);
    }

    /// <summary>
    ///     Adds a stock line for every mod scroll of each spell level the merchant already sells a scroll of. Each new
    ///     line copies the price, amount and restock settings of the merchant's first scroll line of that level.
    /// </summary>
    internal static void AddScrollsToMerchant(MerchantDefinition merchant)
    {
        if (merchant == null) { return; }

        // Every item the merchant already lists, so a scroll the author placed (or one added earlier) is never listed
        // a second time and keeps its own quantity. BaseDefinition compares by GUID.
        var stocked = new HashSet<ItemDefinition>(merchant.StockUnitDescriptions
            .Select(stock => stock.ItemDefinition)
            .Where(item => item != null));

        // The first scroll line of each spell level is the template for that level's new scrolls.
        Dictionary<int, StockUnitDescription> stockByLevel = [];
        foreach (var stock in merchant.StockUnitDescriptions)
        {
            var spell = GetScrollSpell(stock.ItemDefinition);
            if (spell == null || stockByLevel.ContainsKey(spell.SpellLevel)) { continue; }

            stockByLevel[spell.SpellLevel] = stock;
        }

        // No official merchant sells 9th level scrolls, so they come with the 8th level ones and copy that line,
        // unless the merchant lists a 9th level scroll of its own, whose line is then the template.
        if (!stockByLevel.ContainsKey(9) && stockByLevel.TryGetValue(8, out var eighthLevelStock))
        {
            stockByLevel[9] = eighthLevelStock;
        }

        foreach (var pair in stockByLevel)
        {
            // A level the mod adds no spells to has no scrolls to add.
            if (!ScrollsByLevel.TryGetValue(pair.Key, out var scrolls)) { continue; }

            foreach (var scroll in scrolls.Where(stocked.Add))
            {
                merchant.StockUnitDescriptions.Add(StockUnitDescriptionBuilder.From(pair.Value)
                    .SetItem(scroll)
                    .Build());
            }
        }
    }

    /// <summary>
    ///     Removes the rows of a restored merchant stock that were built from a mod scroll's stock line the merchant no
    ///     longer lists (for example after "Add scrolls for new spells to appropriate shops" was turned off and the
    ///     campaign reloaded).
    /// </summary>
    /// <remarks>
    ///     A merchant's live stock is kept per location and restored row by row when its map is entered again
    ///     (<c>GameMerchant.RestorePersistentData</c>). Each row looks its stock line up in the merchant definition
    ///     (<c>GameStockUnit.ComputeStockUnitDescription</c>), and a row whose line is gone keeps none, but the game
    ///     keeps it on sale. The game drops such rows only when a save is loaded with the merchant's map current
    ///     (<c>GameMerchant.SerializeElements</c> removes rows that are not <c>Valid</c>); this does the same on the
    ///     map-entry path, limited to the mod's scrolls. Items players sold to the merchant are rows with a
    ///     <c>UserItem</c> and no stock line, and stay.
    /// </remarks>
    internal static void RemoveUnlistedScrollRows(GameMerchant merchant)
    {
        merchant?.StockUnits?.RemoveAll(unit =>
            unit.UserItem == null
            && unit.StockUnitDescription == null
            && unit.itemDefinition != null
            && ModScrolls.Contains(unit.itemDefinition));
    }

    internal static SpellDefinition GetScrollSpell(ItemDefinition item)
    {
        return IsScrollItem(item)
            ? item.UsableDeviceDescription.deviceFunctions[0].spellDefinition
            : null;
    }

    internal static void SetupScrollSpellImage(Transform t, SpellDefinition spell)
    {
        if (!t) { return; }

        var img = t.Find("IncompatibleImage").GetComponent<Image>();
        var tooltip = t.GetComponent<GuiTooltip>();
        if (spell)
        {
            img.color = Color.white;
            img.sprite = Gui.LoadAssetSync<Sprite>(spell.GuiPresentation.SpriteReference);
            ServiceRepository.GetService<IGuiWrapperService>()
                .GetGuiSpellDefinition(spell.Name)
                .SetupTooltip(tooltip);
        }
        else if (img.sprite)
        {
            Gui.ReleaseAddressableAsset(img.sprite);
            img.sprite = null;
            tooltip.Clear();
        }
    }

    private static void BuildScroll(SpellDefinition spell)
    {
        var spellLevel = spell.SpellLevel;

        if (!ScrollsByLevel.TryGetValue(spellLevel, out var scrolls))
        {
            scrolls = [];
            ScrollsByLevel[spellLevel] = scrolls;
        }

        var scroll = ItemDefinitionBuilder.Create(ItemDefinitions.ScrollFly, $"Scroll_{spell.Name}")
            .SetGuiPresentation("Item/&Scroll_Of_Title", "Item/&Scroll_Of_Description",
                sprite: ScrollIconsBySpellLevel[spellLevel])
            .SetGold(ScrollCostBySpellLevel[spellLevel])
            .SetItemRarity(ScrollRarityBySpellLevel[spellLevel])
            .SetUsableDeviceDescription(new UsableDeviceDescriptionBuilder()
                .SetUsage(EquipmentDefinitions.ItemUsage.Single)
                .SetTags(TagsDefinitions.UsableDeviceTagScroll)
                .AddFunctions(new DeviceFunctionDescriptionBuilder()
                    .SetUsage(EquipmentDefinitions.ItemUsage.Single)
                    .SetSpell(spell)
                    .Build())
                .Build())
            .AddToDB();

        scrolls.Add(scroll);
        ModScrolls.Add(scroll);
    }

    private static ItemFlagDefinition BuildSpellFlag()
    {
        return ItemFlagDefinitionBuilder
            .Create("ItemFlagSpellIcon")
            .SetGuiPresentationNoContent()
            .AddCustomSubFeatures(new RecipeHelper.TooltipModifier<ItemDefinition>(
                (tooltip, img, obj, definition, context) =>
                {
                    if (!SettingsContext.GuiModManagerInstance.ShowSpellIconOnScrolls) { return; }

                    var spell = GetScrollSpell(definition);

                    if (!spell) { return; }


                    if (img)
                    {
                        if (img.sprite)
                        {
                            Gui.ReleaseAddressableAsset(img.sprite);
                            img.sprite = null;
                        }

                        var spriteReference = spell.GuiPresentation.SpriteReference;
                        if (spriteReference != null && spriteReference.RuntimeKeyIsValid())
                        {
                            img.sprite = Gui.LoadAssetSync<Sprite>(spriteReference);
                            if (obj)
                            {
                                obj.gameObject.SetActive(true);
                                obj.localScale = new Vector3(2f, 2f, 1f);
                            }
                        }
                    }

                    if (tooltip)
                    {
                        ServiceRepository.GetService<IGuiWrapperService>()
                            .GetGuiSpellDefinition(spell.Name)
                            .SetupTooltip(tooltip, context);
                    }
                }))
            .AddToDB();
    }
}

record TreasureData
{
    internal int amount;
    internal int odds;
    internal int count;
}
