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

    // Merchant definitions that list the mod's scrolls, that is, every merchant while the setting is on. Keyed by object
    // identity: the game gives a Dungeon Maker merchant its GUID only after CreateMerchantDefinition returns
    // (UserCampaign.LoadUserMerchantInventory), and BaseDefinition hashes by GUID. Held weakly, so a campaign's
    // merchants leave the table once the campaign's definitions are gone.
    private static readonly WeakKeyTable<MerchantDefinition, object> MerchantsWithModScrolls = new();
    private static readonly object ScrollsAdded = new();

    // Merchant definitions whose scroll lines have been built and registered with ShopStockContext, so they are built
    // only once per merchant. Keyed and held as above.
    private static readonly WeakKeyTable<MerchantDefinition, object> MerchantsWithScrollLines = new();

    private static readonly ItemFlagDefinition ScrollSpellFlag = BuildSpellFlag();

    internal static void LateLoad()
    {
        // Treasure is rolled along the list of scrolls with the same random number on every computer, so its order can't
        // follow the player's language, or players in two languages would find different scrolls.
        foreach (var spell in SpellsContext.Spells
                     .Where(s => s.SpellLevel > 0 && s.ContentPack == CeContentPackContext.CeContentPack)
                     .OrderBy(s => s.SpellLevel)
                     .ThenBy(s => s, Comparer<SpellDefinition>.Create(Sorting.CompareSharedOrder)))
        {
            BuildScroll(spell);
        }

        // the lines are built whether the setting is on or not, so turning it on or off needs no restart (issue #27);
        // ShopStockContext lists them while it is on
        AddScrollsToMerchants();
        ShopStockContext.Synced += SwitchScrollsInShops;
        ShopStockContext.Sync();

        SwitchScrollsInTreasure();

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

    // The treasure options "Add scrolls for new spells to appropriate treasure packs" added, with their table, so turning
    // it off takes them out again without a restart (issue #27). Treasure already found stays as it is.
    private static readonly List<(TreasureTableDefinition Table, TreasureOption Option)> TreasureOptionsAdded = [];

    internal static void SwitchScrollsInTreasure()
    {
        foreach (var (table, option) in TreasureOptionsAdded)
        {
            table.TreasureOptions.Remove(option);
        }

        TreasureOptionsAdded.Clear();

        if (Main.Settings.AddNewScrollsToTreasure)
        {
            AddScrollsToTreasureTables();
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
                    AddTreasureOption(treasure, scroll, amount, odds);
                }

                if (level == 8)
                {
                    foreach (var scroll in ScrollsByLevel[9])
                    {
                        AddTreasureOption(treasure, scroll, amount, odds);
                    }
                }
            }
        }
    }

    private static void AddTreasureOption(TreasureTableDefinition treasure, ItemDefinition scroll, int amount, int odds)
    {
        var option = new TreasureOption { itemDefinition = scroll, amount = amount, odds = odds };

        treasure.TreasureOptions.Add(option);
        TreasureOptionsAdded.Add((treasure, option));
    }

    internal static bool IsScrollItem(ItemDefinition item)
    {
        return item != null
               && item is { isUsableDevice: true }
               && item.UsableDeviceDescription.UsableDeviceTags.Contains(TagsDefinitions.UsableDeviceTagScroll);
    }

    internal static bool IsModScroll(ItemDefinition item)
    {
        return item != null && ModScrolls.Contains(item);
    }

    /// <summary>
    ///     Builds the mod's scroll lines for a merchant built from a Dungeon Maker campaign, and lists them when "Add
    ///     scrolls for new spells to appropriate shops" is on.
    /// </summary>
    /// <remarks>
    ///     The game builds a Dungeon Maker merchant once per loaded campaign and keeps it in the database while the
    ///     campaign is loaded, so later changes to the setting reach it through <see cref="ShopStockContext.Sync" />, as
    ///     they reach official merchants.
    /// </remarks>
    internal static void ApplyShopSettingToUserMerchant(MerchantDefinition merchant)
    {
        if (merchant == null) { return; }

        AddScrollsToMerchant(merchant);
        ShopStockContext.SyncMerchant(merchant);
        SwitchScrollsInShops(merchant);
    }

    /// <summary>
    ///     Records, for every merchant, whether it lists the mod's scrolls: all of them while "Add scrolls for new spells to
    ///     appropriate shops" is on, none while it is off. ShopStockContext lists or removes the lines themselves, and
    ///     calls this after it does (ShopStockContext.Synced).
    /// </summary>
    internal static void SwitchScrollsInShops()
    {
        foreach (var merchant in DatabaseRepository.GetDatabase<MerchantDefinition>())
        {
            SwitchScrollsInShops(merchant);
        }
    }

    private static void SwitchScrollsInShops(MerchantDefinition merchant)
    {
        if (Main.Settings.AddNewScrollsToShops)
        {
            MerchantsWithModScrolls.Add(merchant, ScrollsAdded);
        }
        else
        {
            MerchantsWithModScrolls.Remove(merchant);
        }
    }

    /// <summary>
    ///     Builds a stock line for every mod scroll of each spell level the merchant already sells a scroll of, and
    ///     registers it with ShopStockContext, which lists it while "Add scrolls for new spells to appropriate shops" is
    ///     on. Each new line copies the stock, restock, stack and faction settings of the merchant's first scroll line of
    ///     that level; its price comes from the scroll itself and the merchant's price multiplier. The lines are built
    ///     once per merchant.
    /// </summary>
    internal static void AddScrollsToMerchant(MerchantDefinition merchant)
    {
        if (merchant == null || MerchantsWithScrollLines.TryGetValue(merchant, out _)) { return; }

        MerchantsWithScrollLines.Add(merchant, ScrollsAdded);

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
                ShopStockContext.AddLine(merchant,
                    StockUnitDescriptionBuilder.From(pair.Value)
                        .SetItem(scroll)
                        .Build(),
                    () => Main.Settings.AddNewScrollsToShops);
            }
        }
    }

    /// <summary>
    ///     Brings the mod scroll rows of a merchant's live stock in line with the merchant definition's stock lines:
    ///     removes rows whose line is gone, keeps at most one row per line listing a mod scroll, and adds a row for
    ///     each such line without one. While the setting is off it also removes mod scrolls players sold to the merchant.
    ///     Other rows are left as they are.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         The stock lines of a merchant change when "Add scrolls for new spells to appropriate shops" changes
    ///         (<see cref="ShopStockContext.Sync" />), but a merchant's live stock is saved row by row. Each restored row
    ///         looks its line up by item
    ///         (<c>GameStockUnit.ComputeStockUnitDescription</c>); a row whose line is gone keeps none but stays on
    ///         sale.
    ///     </para>
    ///     <para>
    ///         Loading a save with the merchant's map current (<c>GameMerchant.SerializeElements</c>) removes rows
    ///         that are not <c>Valid</c> and adds a row for each line without one. Entering the merchant's map again
    ///         (<c>GameMerchant.RestorePersistentData</c>) does neither. Neither path merges two rows that resolve to
    ///         the same line, which a merchant can have when the author listed a mod scroll and a scroll line for the
    ///         same item was added to it as well.
    ///     </para>
    ///     <para>
    ///         Items players sold to the merchant are rows with a <c>UserItem</c> and no stock line. They stay, except
    ///         mod scrolls while the setting is off. Rows kept for a scroll are the first ones, with
    ///         their quantities. The result depends only on the saved rows and the merchant definition, so computers
    ///         with the same merchant definitions get the same stock.
    ///     </para>
    /// </remarks>
    internal static void ReconcileScrollRows(GameMerchant merchant)
    {
        var definition = merchant?.MerchantDefinition;
        var stockUnits = merchant?.StockUnits;

        if (definition == null || stockUnits == null) { return; }

        // How many stock lines list each mod scroll. An author can list one item on several lines, and a merchant
        // built fresh has one row per line.
        var linesByScroll = new Dictionary<ItemDefinition, int>();

        foreach (var item in definition.StockUnitDescriptions
                     .Select(stock => stock.ItemDefinition)
                     .Where(item => item != null && ModScrolls.Contains(item)))
        {
            linesByScroll.TryGetValue(item, out var count);
            linesByScroll[item] = count + 1;
        }

        var rowsByScroll = new Dictionary<ItemDefinition, int>();

        // While "Add scrolls for new spells to appropriate shops" is off a merchant sells no mod scroll a player sold to
        // it, so only mod scrolls its author placed are on sale. This follows the merchant's record, which changes
        // together with its stock lines (ShopStockContext.Sync), so it is the same on every computer that has the same
        // definitions.
        var removeSoldScrolls = !MerchantsWithModScrolls.TryGetValue(definition, out _);
        var entities = ServiceRepository.GetService<IRulesetEntityService>()?.RulesetEntities;

        stockUnits.RemoveAll(unit =>
        {
            var soldItem = unit.UserItem;

            if (soldItem != null)
            {
                if (!removeSoldScrolls || !ModScrolls.Contains(soldItem.ItemDefinition)) { return false; }

                // The dropped item leaves the game, so it leaves the entity registry too, as the game's own item
                // destruction does (LocalCommandManager.DestroyItem). RulesetItem.Unregister logs an error for an
                // item that isn't registered.
                if (entities != null && entities.ContainsKey(soldItem.Guid))
                {
                    soldItem.Unregister();
                }

                return true;
            }

            var item = unit.itemDefinition;

            if (item == null || !ModScrolls.Contains(item)) { return false; }

            // A row with no stock line, or more rows than the scroll has lines.
            if (unit.StockUnitDescription == null) { return true; }

            rowsByScroll.TryGetValue(item, out var rows);
            rowsByScroll[item] = rows + 1;

            linesByScroll.TryGetValue(item, out var lines);

            if (rows + 1 <= lines) { return false; }

            // a row whose line the merchant no longer lists: what was left of it comes back if the line does (#27)
            if (!definition.StockUnitDescriptions.Contains(unit.StockUnitDescription))
            {
                ShopStockContext.RememberUnlistedRow(merchant, unit, unit.StockUnitDescription);
            }

            return true;
        });

        foreach (var stock in definition.StockUnitDescriptions)
        {
            var item = stock.ItemDefinition;

            if (item == null || !ModScrolls.Contains(item)) { continue; }

            // A line already matched by a kept row.
            if (rowsByScroll.TryGetValue(item, out var rows) && rows > 0)
            {
                rowsByScroll[item] = rows - 1;
                continue;
            }

            // Purchases take the first row of an item (GameMerchant.AddPurchaseOrderItem), so a new stock row goes
            // before a row of the same scroll that a player sold, whose quantity is fixed.
            var soldIndex = stockUnits.FindIndex(unit => unit.UserItem != null && unit.ItemDefinition == item);
            var row = ShopStockContext.NewRow(merchant, definition, stock);

            if (soldIndex < 0)
            {
                stockUnits.Add(row);
            }
            else
            {
                stockUnits.Insert(soldIndex, row);
            }
        }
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
