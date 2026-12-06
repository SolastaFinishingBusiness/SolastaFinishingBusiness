using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.CompilerServices;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.CustomUI;
using UnityEngine;
using UnityEngine.UI;

namespace SolastaUnfinishedBusiness.Patches;

// The location editor's gadget, prop and room palettes get the Dungeon Maker list bar (issue #42), in place of the
// former "Enable assets sorting on Dungeon Maker editor" setting, which swapped the game's own comparison for one by
// category title and name and only took effect at the next start of the game.
//
// What the game does (from its IL): each palette sorts its blueprints once, when the game starts (RuntimeLoaded,
// Array.Sort with the palette's Compare), and every Bind groups them by category in that order: one
// BlueprintCategoryItem per category, in the order the categories first appear, each binding row i of its
// blueprintsTable to blueprint i and switching off (and unbinding) the rows past the end. So the categories keep the
// game's order, and within a category the
// bar orders and filters the rows on screen, as it does for the editor's lists:
//
//   Sort: Default (the game's order), Name (the blueprint's internal name) or Title (its name as shown), with the
//   direction arrow; the search shows only the blueprints whose name or title contains the text, and a category none
//   of whose blueprints is shown is hidden while the search is on.
//
// The bar's "Categories:" toggle puts the categories themselves in title order instead of the game's (one choice for
// the palettes and the campaign editor); the separator under each category is then shown on all but the last one on
// screen, as the game's Bind does it (separator.SetActive(!last)).
//
// Only what is shown changes; the sort and its direction are the same saved choice as the other screens' bars. The
// search belongs to each palette and stays while the location editor stays open: through the game binding the
// palette again (an environment change, a switch to another location from the editor) and through a Playtest and
// back. Leaving the location editor empties it.
[UsedImplicitly]
public static class BlueprintPaletteSortPatcher
{
    // the campaign editor's Import button, copied for the bar's Clear button: a palette has no button of its own,
    // and the editor screen exists from the start of the game, shown or not
    private const string SourceButton = "RightPanel/ExportGroup/ImportContentsButton";

    // the categories each palette bound last, in the game's order
    private static readonly ConditionalWeakTable<BaseBlueprintSelectionPanel, List<BlueprintCategoryItem>> Bound =
        new();

    // The palettes seen so far. The game builds the three of them together and its tabs only show and hide them, so a
    // change made on one palette's bar is applied to all of them: the sort and the category order are one choice. Each
    // keeps its own search.
    private static readonly List<BaseBlueprintSelectionPanel> Palettes = [];

    // Each palette's fold states by category (the BaseBlueprint.Category key the game groups by), taken before the
    // game lets go of the headers. An environment change calls the palette's Unbind, which sends every header back
    // to the prefab pool (Gui.ReleaseChildrenToPool), and then Bind(resetFold: false), which takes headers from the
    // pool and leaves each its own folded flag: in the game's order a fold could already land on another category,
    // and with the categories reordered it does (read in the IL). So the folds are restored by category after such a
    // Bind; with resetFold the game's own reset stands.
    private static readonly ConditionalWeakTable<BaseBlueprintSelectionPanel, Dictionary<string, bool>> Folds =
        new();

    // the category each bound header shows, from its first blueprint
    private static string CategoryKeyOf(BlueprintCategoryItem category)
    {
        return category && category.blueprintsTable
            ? category.blueprintsTable.Cast<Transform>().Select(BlueprintOf).FirstOrDefault(x => x)?.Category
            : null;
    }

    // remembers the folds of the headers the palette still holds (none once Unbind has released them, and then the
    // last ones taken stay)
    private static void RememberFolds(BaseBlueprintSelectionPanel panel)
    {
        if (!panel || !panel.categoriesTable || !Bound.TryGetValue(panel, out var categories))
        {
            return;
        }

        var held = categories.Where(x => x && x.transform.parent == panel.categoriesTable).ToList();

        if (held.Count == 0)
        {
            return;
        }

        var folds = Folds.GetOrCreateValue(panel);

        foreach (var category in held)
        {
            var key = CategoryKeyOf(category);

            if (key != null)
            {
                folds[key] = category.folded;
            }
        }
    }

    // Gives each header just bound the fold its category had (the game's own ForceFoldOrUnfold: flag, toggle, table,
    // arrow, with no callbacks). A category with no remembered fold is one this palette hasn't shown before, such as
    // Harvestables, which Town offers and Catacombs and Necropolis don't. It starts folded; otherwise it would keep the
    // folded flag of whichever pooled header it got.
    private static void RestoreFolds(BaseBlueprintSelectionPanel panel, IEnumerable<BlueprintCategoryItem> categories)
    {
        if (!Folds.TryGetValue(panel, out var folds))
        {
            return;
        }

        foreach (var category in categories)
        {
            var key = CategoryKeyOf(category);

            if (key == null)
            {
                continue;
            }

            var folded = !folds.TryGetValue(key, out var remembered) || remembered;

            if (category.folded != folded)
            {
                category.ForceFoldOrUnfold(folded);
            }
        }
    }

    // Switches back on every header and row of the palette that the search switched off, and forgets what the
    // palette bound, right before the game lets go of its headers or binds them again.
    //
    // The game's clean-up skips whatever is switched off (read in the IL): BaseBlueprintSelectionPanel.Unbind
    // unbinds only the headers that are on and then sends every header to the prefab pool; BlueprintCategoryItem.Unbind
    // does the same with a header's rows; and Bind checks the same flags before unbinding the headers and rows it no
    // longer needs. A header the search hid would reach the pool with its rows still inside, and the next palette to
    // take it from the pool binds its own blueprints to those rows by index: a room palette given a header with gadget
    // rows calls GadgetBlueprintItem.Bind with a room blueprint, which fails in FurnitureBlueprintItem.Bind. A row the
    // search hid would reach its pool still holding its blueprint, callback and sprite. With everything switched on,
    // the game unbinds it all with its own code for each kind of row; the Bind postfix applies the search again.
    //
    // Only what the search switched off is touched: the headers in Bound were all on when the game bound them, and
    // between two binds only Apply switches them off (folding switches the header's blueprintsTable, not the header);
    // the rows come from the same record in DungeonMakerListTools. Unused headers and rows the game keeps switched off
    // were never recorded and stay off. The folds must be remembered first, as they are read from the bound headers.
    private static void ShowHidden(BaseBlueprintSelectionPanel panel)
    {
        if (!panel || !Bound.TryGetValue(panel, out var categories))
        {
            return;
        }

        foreach (var category in categories.Where(x => x && x.transform.parent == panel.categoriesTable))
        {
            // the rows first, so the header's own Unbind finds them switched on
            DungeonMakerListTools.ShowHiddenRows(category.blueprintsTable);

            if (!category.gameObject.activeSelf)
            {
                category.gameObject.SetActive(true);
            }
        }

        categories.Clear();
    }

    private static void ApplyAll()
    {
        Palettes.RemoveAll(x => !x);

        foreach (var palette in Palettes)
        {
            DungeonMakerListTools.RefreshBar(KeyOf(palette));
            Apply(palette);
        }
    }

    // the palette's search key: its own class name, so the three palettes have their own search
    private static string KeyOf(BaseBlueprintSelectionPanel panel)
    {
        return panel.GetType().Name;
    }

    // a row the game has just bound to a blueprint: switched on and holding one (the game switches off and unbinds
    // the rows past the end of the category)
    private static bool IsBoundRow(Transform row)
    {
        return row.gameObject.activeSelf && row.TryGetComponent<BaseBlueprintItem>(out var item) &&
               item.BaseBlueprint;
    }

    private static BaseBlueprint BlueprintOf(Transform row)
    {
        return row.TryGetComponent<BaseBlueprintItem>(out var item) ? item.BaseBlueprint : null;
    }

    private static string BlueprintName(Transform row)
    {
        return BlueprintOf(row)?.name;
    }

    // the blueprint's name as the palette shows it
    private static string BlueprintTitle(Transform row)
    {
        var title = BlueprintOf(row)?.GuiPresentation?.Title;

        return DungeonMakerListTools.PlainText(string.IsNullOrEmpty(title) ? BlueprintName(row) : Gui.Localize(title));
    }

    // Orders and filters every category of the palette, and hides a category none of whose blueprints the search
    // leaves. The categories are those the game bound last; one it has switched off since is left alone.
    private static void Apply(BaseBlueprintSelectionPanel panel)
    {
        if (!panel || !Bound.TryGetValue(panel, out var categories))
        {
            return;
        }

        var key = KeyOf(panel);
        var searching = DungeonMakerListTools.On(key, DungeonMakerListTools.Feature.Search) &&
                        DungeonMakerListTools.Search(key).Length > 0;

        foreach (var category in categories.Where(x => x && x.transform.parent == panel.categoriesTable))
        {
            var table = category.blueprintsTable;

            DungeonMakerListTools.Apply(table, key, BlueprintName, BlueprintTitle);

            var anyShown = !searching ||
                           table.Cast<Transform>().Any(x => x.gameObject.activeSelf && BlueprintOf(x));

            if (category.gameObject.activeSelf != anyShown)
            {
                category.gameObject.SetActive(anyShown);
            }
        }

        // the categories in the game's order (the order bound) or by title, and the separators of the ones shown
        var ordered = DungeonMakerListTools.OrderSections(
            key, categories.Where(x => x && x.transform.parent == panel.categoriesTable).Select(x => x.transform).ToList(),
            x => DungeonMakerListTools.PlainText(x.GetComponent<BlueprintCategoryItem>()?.categoryTitle?.TMP_Text?.text));
        var shown = ordered
            .Where(x => x.gameObject.activeSelf)
            .Select(x => x.GetComponent<BlueprintCategoryItem>())
            .Where(x => x && x.separator)
            .ToList();

        for (var i = 0; i < shown.Count; i++)
        {
            var separator = shown[i].separator.gameObject;
            var wanted = i < shown.Count - 1;

            if (separator.activeSelf != wanted)
            {
                separator.SetActive(wanted);
            }
        }

        LayoutRebuilder.ForceRebuildLayoutImmediate(panel.categoriesTable);
    }

    //PATCH: the folds are remembered, and what the search hid is switched back on, before the palette lets go of its
    //headers
    [HarmonyPatch(typeof(BaseBlueprintSelectionPanel), nameof(BaseBlueprintSelectionPanel.Unbind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class BaseBlueprintSelectionPanel_Unbind
    {
        [UsedImplicitly]
        public static void Prefix(BaseBlueprintSelectionPanel __instance)
        {
            RememberFolds(__instance);
            ShowHidden(__instance);
        }
    }

    //PATCH: the bar, and the view of each category, after the game bound the palette's categories (each palette's
    //own Bind fills AvailableBlueprints and then calls this one)
    [HarmonyPatch(typeof(BaseBlueprintSelectionPanel), nameof(BaseBlueprintSelectionPanel.Bind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class BaseBlueprintSelectionPanel_Bind
    {
        // the folds, and what the search hid switched back on, if the headers are still held (a Bind with no Unbind
        // before it, which unbinds the headers and rows it no longer needs only if they are switched on)
        [UsedImplicitly]
        public static void Prefix(BaseBlueprintSelectionPanel __instance)
        {
            RememberFolds(__instance);
            ShowHidden(__instance);
        }

        [UsedImplicitly]
        public static void Postfix(BaseBlueprintSelectionPanel __instance, bool resetFold)
        {
            var table = __instance.categoriesTable;

            if (!Palettes.Contains(__instance))
            {
                Palettes.Add(__instance);
            }

            if (!table)
            {
                return;
            }

            var editor = Gui.GuiService?.GetScreen<UserCampaignEditorScreen>();

            DungeonMakerListTools.Ensure(__instance.transform, KeyOf(__instance), "BlueprintsScrollview",
                SourceButton, "ModUi/&DungeonMakerSortTitle", ApplyAll, null, stacked: true,
                keepSearch: true, sourceRoot: editor ? editor.transform : null, sections: true,
                searched: () => Apply(__instance));

            // the categories the game has just bound, and in each the rows it bound
            var categories = Bound.GetOrCreateValue(__instance);

            categories.Clear();

            foreach (Transform child in table)
            {
                if (child.gameObject.activeSelf && child.TryGetComponent<BlueprintCategoryItem>(out var category))
                {
                    categories.Add(category);
                    DungeonMakerListTools.Bound(category.blueprintsTable, IsBoundRow);
                }
            }

            // Each category gets its own fold back, unless the game reset them all. A reset (the location editor
            // opening a location, UserLocationEditorScreen.Show -> Bind(true)) also forgets the history: the palette
            // object is reused from location to location, and a fold kept from an earlier location would otherwise
            // come back for a category this one never showed. The next Unbind remembers
            // the folds afresh.
            if (resetFold)
            {
                Folds.Remove(__instance);
            }
            else
            {
                RestoreFolds(__instance, categories);
            }

            Apply(__instance);
        }
    }

    //PATCH: leaving the location editor empties the palettes' searches, so the next opening starts with none
    //
    // The runtime state ends when the editor is left for the campaign editor or the main menu, and when it is left for
    // a Playtest. A switch to another location from the editor's own shortcuts doesn't end it (the screen only hides
    // and shows again, DeferredLocationSwitch), so a search stays through that. A Playtest keeps the search too: the
    // editor's Play button (OnPlayCb) sets the session's PlaytestingUserLocation before it leaves, and the flag is only
    // cleared once the playtest game exits (SessionState_ExitingGame), so it is on here exactly when the editor is
    // left for a Playtest. The emptied search shows at the palettes' next Bind, whose bar (Ensure) sets the field
    // from the kept text.
    [HarmonyPatch(typeof(RuntimeState_UserLocationEditor), nameof(RuntimeState_UserLocationEditor.End))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RuntimeState_UserLocationEditor_End
    {
        [UsedImplicitly]
        public static void Prefix()
        {
            if (ServiceRepository.GetService<ISessionService>()?.PlaytestingUserLocation == true)
            {
                return;
            }

            Palettes.RemoveAll(x => !x);

            foreach (var palette in Palettes)
            {
                DungeonMakerListTools.ClearSearch(KeyOf(palette));
            }
        }
    }
}
