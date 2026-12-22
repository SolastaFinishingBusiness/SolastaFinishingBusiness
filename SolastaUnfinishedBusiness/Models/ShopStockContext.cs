using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using SolastaUnfinishedBusiness.ItemCrafting;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     The stock lines the mod adds to merchants, each with the settings that decide whether the merchant lists it, so a
///     shop setting takes effect without a restart (issue #27).
/// </summary>
/// <remarks>
///     <para>
///         Every line a shop setting could add is built once, whether its setting is on or not, and registered here
///         against its merchant. <see cref="Sync" /> then lists, on each merchant definition, exactly the registered lines
///         whose settings are on, after the merchant's own lines and in the order they were registered. That is the
///         order a launch with those settings gives, so a merchant definition only depends on the settings in use, not on
///         the order they were changed in.
///     </para>
///     <para>
///         A merchant's live stock is saved row by row, and the game matches its rows to the definition's lines only
///         when a save is loaded with the merchant's map current (<c>GameMerchant.SerializeElements</c>), not when the
///         merchant's map is entered again (<c>GameMerchant.RestorePersistentData</c>). <see cref="ReconcileRows" />
///         runs on both, and on the merchants of the current map whenever the lines change, so every merchant sells what
///         the settings in use list. The mod's scrolls keep their own reconciliation
///         (<see cref="ScrollsData.ReconcileScrollRows" />).
///     </para>
/// </remarks>
internal static class ShopStockContext
{
    // The lines registered for each merchant, official ones at startup and Dungeon Maker ones when the game builds them.
    // Keyed by object identity, as a Dungeon Maker merchant gets its GUID only after it is built; held weakly, so a
    // campaign's merchants leave the table once the campaign's definitions are gone.
    private static readonly WeakKeyTable<MerchantDefinition, MerchantLines> LinesByMerchant = new();

    // Runs after every Sync, once the merchant definitions list their lines. The mod's scrolls use it to keep their
    // record of the merchants that list them (ScrollsData.SwitchScrollsInShops), from the time they are built on.
    internal static event Action Synced;

    /// <summary>
    ///     Registers a line the mod may add to a merchant. The merchant lists it from the next <see cref="Sync" /> or
    ///     <see cref="SyncMerchant" /> on, while its settings are on. A line already registered is left as it is.
    /// </summary>
    internal static void AddLine(MerchantDefinition merchant, StockUnitDescription stock, Func<bool> isOn)
    {
        if (merchant == null || stock?.ItemDefinition == null || isOn == null) { return; }

        if (!LinesByMerchant.TryGetValue(merchant, out var lines))
        {
            lines = new MerchantLines();
            LinesByMerchant.Add(merchant, lines);
        }

        // the same line registered twice would be listed twice (StockUnitDescription compares by reference)
        if (!lines.Stocks.Add(stock)) { return; }

        lines.Lines.Add(new ModLine(stock, isOn));
        lines.Items.Add(stock.ItemDefinition);
    }

    /// <summary>
    ///     Lists on every merchant the registered lines whose settings are on, and brings the stock of the merchants on
    ///     the current map in line with them. Call it whenever a shop setting changes.
    /// </summary>
    internal static void Sync()
    {
        foreach (var merchant in DatabaseRepository.GetDatabase<MerchantDefinition>())
        {
            SyncMerchant(merchant);
        }

        Synced?.Invoke();
        ReconcileLoadedMerchants();
    }

    /// <summary>
    ///     Lists on one merchant definition the registered lines whose settings are on, after the merchant's own lines and
    ///     in the order they were registered.
    /// </summary>
    internal static void SyncMerchant(MerchantDefinition merchant)
    {
        if (merchant == null || !LinesByMerchant.TryGetValue(merchant, out var lines)) { return; }

        var stocks = merchant.StockUnitDescriptions;
        var wanted = lines.Lines.Where(line => line.IsOn()).Select(line => line.Stock).ToList();
        var listed = stocks.Where(lines.Stocks.Contains).ToList();

        // already listed as a launch with these settings lists them
        if (listed.SequenceEqual(wanted)) { return; }

        stocks.RemoveAll(lines.Stocks.Contains);
        stocks.AddRange(wanted);
    }

    private static void ReconcileLoadedMerchants()
    {
        var characterService = ServiceRepository.GetService<IGameLocationCharacterService>();

        if (characterService?.AllValidEntities == null) { return; }

        foreach (var merchant in characterService.AllValidEntities
                     .Select(character => character.Merchant)
                     .Where(merchant => merchant != null)
                     .Distinct())
        {
            // A merchant someone is trading with is left as it is: the items in a purchase order are matched back to
            // its rows when the order is cancelled. It is brought in line as soon as the last player stops trading
            // (ReconcileWaitingMerchant), on every computer, so a computer that skipped it doesn't keep other rows.
            if (merchant.LockedByPlayer.Count > 0)
            {
                if (!WaitingMerchants.TryGetValue(merchant, out _))
                {
                    WaitingMerchants.Add(merchant, Waiting);
                }

                continue;
            }

            ReconcileMerchant(merchant);
        }
    }

    /// <summary>
    ///     Called when a location is ready. Its merchants were brought in line as they were loaded, with the settings in
    ///     use then; a host's settings that arrived later in the load reached no merchant, as none was on the map yet.
    ///     So they are checked again once they are, on every computer.
    /// </summary>
    internal static void OnLocationReady()
    {
        var merchants = ServiceRepository.GetService<IGameLocationCharacterService>()?.AllValidEntities?
            .Select(character => character.Merchant)
            .Where(merchant => merchant != null)
            .Distinct()
            .Count() ?? 0;

        ReconcileLoadedMerchants();
        Main.Info($"[Shops] location ready: {merchants} merchant(s) checked against the shop settings");
    }

    // The merchants skipped because a player was trading with them, brought in line when trading ends.
    private static readonly ConditionalWeakTable<GameMerchant, object> WaitingMerchants = new();
    private static readonly object Waiting = new();

    /// <summary>Called when a player stops trading with a merchant (GameMerchant.RemovePlayerLock).</summary>
    internal static void ReconcileWaitingMerchant(GameMerchant merchant)
    {
        if (merchant == null || merchant.LockedByPlayer.Count > 0 || !WaitingMerchants.TryGetValue(merchant, out _))
        {
            return;
        }

        WaitingMerchants.Remove(merchant);
        ReconcileMerchant(merchant);
    }

    private static void ReconcileMerchant(GameMerchant merchant)
    {
        ReconcileRows(merchant);
        ScrollsData.ReconcileScrollRows(merchant);
        merchant.StockUnitsChanged?.Invoke();
    }

    // What was left of each row whose line stopped being listed, by merchant and line, so listing the line again puts
    // that back instead of the line's starting amount: switching a setting off and on doesn't restock the shop. Kept
    // while the merchant object lives; a merchant restored from a save or met again on another visit starts afresh, as
    // after a restart. Every computer removes the same rows with the same amounts, so they put back the same amounts.
    private static readonly ConditionalWeakTable<GameMerchant, Dictionary<StockUnitDescription, int>> LeftWhenUnlisted =
        new();

    /// <summary>Remembers what was left of a row removed because its line is no longer listed.</summary>
    internal static void RememberUnlistedRow(GameMerchant merchant, GameStockUnit unit, StockUnitDescription line)
    {
        if (merchant == null || unit == null || line == null) { return; }

        LeftWhenUnlisted.GetOrCreateValue(merchant)[line] = unit.AvailableAmount;
    }

    /// <summary>A new row for a listed line: what was left of it when it was last unlisted, or its starting amount.</summary>
    internal static GameStockUnit NewRow(GameMerchant merchant, MerchantDefinition definition, StockUnitDescription stock)
    {
        var row = new GameStockUnit(definition, stock);

        if (LeftWhenUnlisted.TryGetValue(merchant, out var left) && left.TryGetValue(stock, out var amount))
        {
            row.availableAmount = amount;
            left.Remove(stock);
        }

        return row;
    }

    /// <summary>
    ///     Brings the rows of a merchant's live stock that list an item of one of its registered lines (other than the
    ///     mod's scrolls) in line with the merchant definition's lines: removes rows whose line is gone, keeps at most one row
    ///     per line, and adds a row for each such line without one. Items players sold to the merchant always stay, and
    ///     other rows are left as they are.
    /// </summary>
    /// <remarks>
    ///     A row restored from a save looks its line up by item when it is restored
    ///     (<c>GameStockUnit.ComputeStockUnitDescription</c>), so it is looked up again here: the lines may have changed
    ///     since. The kept rows are the first ones, with their quantities, and the result depends only on the rows and
    ///     the merchant definition, so computers with the same definitions get the same stock.
    /// </remarks>
    internal static void ReconcileRows(GameMerchant merchant)
    {
        var definition = merchant?.MerchantDefinition;
        var stockUnits = merchant?.StockUnits;

        if (definition == null || stockUnits == null || !LinesByMerchant.TryGetValue(definition, out var modLines))
        {
            return;
        }

        // rows of the mod's scrolls are reconciled by ScrollsData.ReconcileScrollRows
        bool IsReconciled(ItemDefinition item)
        {
            return item != null && modLines.Items.Contains(item) && !ScrollsData.IsModScroll(item);
        }

        // How many lines list each item: an item can have a line of the merchant's own as well as one the mod added.
        var linesByItem = new Dictionary<ItemDefinition, int>();

        foreach (var item in definition.StockUnitDescriptions
                     .Select(stock => stock.ItemDefinition)
                     .Where(IsReconciled))
        {
            linesByItem.TryGetValue(item, out var count);
            linesByItem[item] = count + 1;
        }

        var rowsByItem = new Dictionary<ItemDefinition, int>();

        stockUnits.RemoveAll(unit =>
        {
            // items players sold to the merchant are theirs to buy back
            if (unit.UserItem != null) { return false; }

            var item = unit.itemDefinition;

            if (!IsReconciled(item)) { return false; }

            var previousLine = unit.StockUnitDescription;

            // The game only sets a row's line when it finds one, so a row whose line is gone would keep the old one:
            // clear it first, as a row restored from a save starts.
            unit.stockUnitDescription = null;
            unit.ComputeStockUnitDescription();

            // a row whose line is gone
            if (unit.StockUnitDescription == null)
            {
                RememberUnlistedRow(merchant, unit, previousLine);

                return true;
            }

            rowsByItem.TryGetValue(item, out var rows);
            rowsByItem[item] = rows + 1;

            linesByItem.TryGetValue(item, out var lines);

            // more rows than the item has lines
            return rows + 1 > lines;
        });

        foreach (var stock in definition.StockUnitDescriptions)
        {
            var item = stock.ItemDefinition;

            if (!IsReconciled(item)) { continue; }

            // a line already matched by a kept row
            if (rowsByItem.TryGetValue(item, out var rows) && rows > 0)
            {
                rowsByItem[item] = rows - 1;
                continue;
            }

            // Purchases take the first row of an item (GameMerchant.AddPurchaseOrderItem), so a new row goes before a
            // row of the same item that a player sold, whose quantity is fixed.
            var soldIndex = stockUnits.FindIndex(unit => unit.UserItem != null && unit.ItemDefinition == item);
            var row = NewRow(merchant, definition, stock);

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

    // A merchant's registered lines in the order they were registered, the same lines as a set, and the items they
    // list. None refers to the merchant, which keeps it collectable (see WeakKeyTable).
    private sealed class MerchantLines
    {
        internal List<ModLine> Lines { get; } = [];
        internal HashSet<StockUnitDescription> Stocks { get; } = [];
        internal HashSet<ItemDefinition> Items { get; } = [];
    }

    private sealed class ModLine(StockUnitDescription stock, Func<bool> isOn)
    {
        internal StockUnitDescription Stock { get; } = stock;
        internal Func<bool> IsOn { get; } = isOn;
    }
}
