using System.Linq;
using SolastaUnfinishedBusiness.Api.LanguageExtensions;
using SolastaUnfinishedBusiness.Api.ModKit;
using SolastaUnfinishedBusiness.ItemCrafting;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Displays;

internal static class SpellsDisplay
{
    private const int ShowAll = -1;

    internal static int SpellLevelFilter { get; private set; } = ShowAll;

    // the settings whose display filters the spell lists were last worked out from
    private static Settings _filteredWith;

    private static void DisplaySpellsGeneral()
    {
        var toggle = MenuDraft.Local.DisplaySpellsGeneralToggle;
        if (UI.DisclosureToggle(Gui.Localize("ModUi/&General"), ref toggle, 200))
        {
            MenuDraft.Local.DisplaySpellsGeneralToggle = toggle;
        }

        if (!MenuDraft.Local.DisplaySpellsGeneralToggle)
        {
            return;
        }

        UI.Label();

        toggle = MenuDraft.Shared.AllowBladeCantripsToUseReach;
        if (UI.Toggle(Gui.Localize("ModUi/&AllowBladeCantripsToUseReach"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AllowBladeCantripsToUseReach = toggle;
            MenuDraft.Run(() => SpellsContext.SwitchAllowBladeCantripsToUseReach());
        }

        toggle = MenuDraft.Shared.QuickCastLightCantripOnWornItemsFirst;
        if (UI.Toggle(Gui.Localize("ModUi/&QuickCastLightCantripOnWornItemsFirst"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.QuickCastLightCantripOnWornItemsFirst = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.AddBleedingToLesserRestoration;
        if (UI.Toggle(Gui.Localize("ModUi/&AddBleedingToLesserRestoration"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AddBleedingToLesserRestoration = toggle;
            MenuDraft.Run(() => SpellsContext.SwitchAddBleedingToLesserRestoration());
        }

        toggle = MenuDraft.Shared.AllowTargetingSelectionWhenCastingChainLightningSpell;
        if (UI.Toggle(Gui.Localize("ModUi/&AllowTargetingSelectionWhenCastingChainLightningSpell"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.AllowTargetingSelectionWhenCastingChainLightningSpell = toggle;
            MenuDraft.Run(() => SpellsContext.SwitchAllowTargetingSelectionWhenCastingChainLightningSpell());
        }

        toggle = MenuDraft.Shared.BestowCurseNoConcentrationRequiredForSlotLevel5OrAbove;
        if (UI.Toggle(Gui.Localize("ModUi/&BestowCurseNoConcentrationRequiredForSlotLevel5OrAbove"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.BestowCurseNoConcentrationRequiredForSlotLevel5OrAbove = toggle;
        }

        toggle = MenuDraft.Shared.EnableUpcastConjureElementalAndFey;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableUpcastConjureElementalAndFey"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableUpcastConjureElementalAndFey = toggle;
            MenuDraft.Shared.OnlyShowMostPowerfulUpcastConjuredElementalOrFey = false;
            MenuDraft.Run(() => SpellsContext.SwitchEnableUpcastConjureElementalAndFey());
        }

        if (MenuDraft.Shared.EnableUpcastConjureElementalAndFey)
        {
            toggle = MenuDraft.Shared.OnlyShowMostPowerfulUpcastConjuredElementalOrFey;
            if (UI.Toggle(Gui.Localize("ModUi/&OnlyShowMostPowerfulUpcastConjuredElementalOrFey"), ref toggle,
                    UI.AutoWidth()))
            {
                MenuDraft.Shared.OnlyShowMostPowerfulUpcastConjuredElementalOrFey = toggle;
            }
        }

        toggle = MenuDraft.Shared.IllusionSpellsAutomaticallyFailAgainstTrueSightInRange;
        if (UI.Toggle(Gui.Localize("ModUi/&IllusionSpellsAutomaticallyFailAgainstTrueSightInRange"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.IllusionSpellsAutomaticallyFailAgainstTrueSightInRange = toggle;
        }

        toggle = MenuDraft.Shared.RemoveRecurringEffectOnEntangle;
        if (UI.Toggle(Gui.Localize("ModUi/&RemoveRecurringEffectOnEntangle"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.RemoveRecurringEffectOnEntangle = toggle;
            MenuDraft.Run(() => SpellsContext.SwitchRecurringEffectOnEntangle());
        }

        toggle = MenuDraft.Shared.RemoveHumanoidFilterOnHideousLaughter;
        if (UI.Toggle(Gui.Localize("ModUi/&RemoveHumanoidFilterOnHideousLaughter"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.RemoveHumanoidFilterOnHideousLaughter = toggle;
            MenuDraft.Run(() => SpellsContext.SwitchFilterOnHideousLaughter());
        }

        UI.Label();

        toggle = MenuDraft.Shared.ChangeSleetStormToCube;
        if (UI.Toggle(Gui.Localize("ModUi/&ChangeSleetStormToCube"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.ChangeSleetStormToCube = toggle;
            MenuDraft.Run(() => SpellsContext.SwitchChangeSleetStormToCube());
        }

        toggle = MenuDraft.Shared.UseHeightOneCylinderEffect;
        if (UI.Toggle(Gui.Localize("ModUi/&UseHeightOneCylinderEffect"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.UseHeightOneCylinderEffect = toggle;
            MenuDraft.Run(() => SpellsContext.SwitchUseHeightOneCylinderEffect());
        }

        toggle = MenuDraft.Shared.FixEldritchBlastRange;
        if (UI.Toggle(Gui.Localize("ModUi/&FixEldritchBlastRange"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.FixEldritchBlastRange = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchEldritchBlastRange());
        }

        toggle = MenuDraft.Shared.ModifyGravitySlam;
        if (UI.Toggle(Gui.Localize("ModUi/&ModifyGravitySlam"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.ModifyGravitySlam = toggle && MenuDraft.Shared.EnablePullPushOnVerticalDirection;
            MenuDraft.Run(() => Tabletop2014Context.SwitchGravitySlam());
        }

        UI.Label();
        UI.Label();

        toggle = MenuDraft.Shared.EnablePreparedSpellsTables2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnablePreparedSpellsTables2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnablePreparedSpellsTables2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchOneDndPreparedSpellsTables());
        }

        toggle = MenuDraft.Shared.EnableRitualOnAllCasters2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRitualOnAllCasters2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRitualOnAllCasters2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchOneDndSpellRitualOnAllCasters());
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnableOneDndBarkskinSpell;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableOneDndBarkskinSpell"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableOneDndBarkskinSpell = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchOneDndSpellBarkskin());
        }

        toggle = MenuDraft.Shared.EnableOneDndBladeWardCantrip;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableOneDndBladeWardCantrip"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableOneDndBladeWardCantrip = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchOneDndCantripBladeWard());
        }

        toggle = MenuDraft.Shared.EnableOneDndChillTouchCantrip;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableOneDndChillTouchCantrip"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableOneDndChillTouchCantrip = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchOneDndCantripChillTouch());
        }

        toggle = MenuDraft.Shared.EnableOneDndDamagingSpellsUpgrade;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableOneDndDamagingSpellsUpgrade"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableOneDndDamagingSpellsUpgrade = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchOneDndDamagingSpellsUpgrade());
        }

        toggle = MenuDraft.Shared.EnableOneDndHealingSpellsUpgrade;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableOneDndHealingSpellsUpgrade"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableOneDndHealingSpellsUpgrade = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchOneDndHealingSpellsUpgrade());
        }

        toggle = MenuDraft.Shared.EnableOneDndDivineFavorSpell;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableOneDndDivineFavorSpell"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableOneDndDivineFavorSpell = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchOneDndSpellDivineFavor());
        }

        toggle = MenuDraft.Shared.EnableSmiteSpells2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableSmiteSpells2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableSmiteSpells2024 = toggle;
            MenuDraft.Run(() => SmiteSpells2024Context.SwitchSmiteSpells());
        }

        if (MenuDraft.Shared.EnableSmiteSpells2024)
        {
            toggle = MenuDraft.Shared.AddPaladinSmiteToggle;
            if (UI.Toggle(" + " + Gui.Localize("ModUi/&AddPaladinSmiteToggle"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.AddPaladinSmiteToggle = toggle;
                MenuDraft.Run(() => Global.RefreshControlledCharacter());
            }
        }

        toggle = MenuDraft.Shared.EnableOneDndGuidanceSpell;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableOneDndGuidanceSpell"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableOneDndGuidanceSpell = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchOneDndSpellGuidance());
        }

        toggle = MenuDraft.Shared.EnableOneDndHideousLaughterSpell;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableOneDndHideousLaughterSpell"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableOneDndHideousLaughterSpell = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchOneDndSpellHideousLaughter());
        }

        toggle = MenuDraft.Shared.EnableOneDndHuntersMarkSpell;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableOneDndHuntersMarkSpell"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableOneDndHuntersMarkSpell = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchOneDndSpellHuntersMark());
        }

        toggle = MenuDraft.Shared.EnableOneDndLesserRestorationSpell;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableOneDndLesserRestorationSpell"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableOneDndLesserRestorationSpell = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchOneDndSpellLesserRestoration());
        }

        toggle = MenuDraft.Shared.EnableOneDndMagicWeaponSpell;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableOneDndMagicWeaponSpell"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableOneDndMagicWeaponSpell = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchOneDndSpellMagicWeapon());
        }

        toggle = MenuDraft.Shared.EnableOneDndPowerWordStunSpell;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableOneDndPowerWordStunSpell"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableOneDndPowerWordStunSpell = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchOneDndSpellPowerWordStun());
        }

        toggle = MenuDraft.Shared.EnableOneDndSpareTheDyingSpell;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableOneDndSpareTheDyingSpell"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableOneDndSpareTheDyingSpell = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchOneDndSpellSpareTheDying());
        }

        toggle = MenuDraft.Shared.EnableOneDndSpiderClimbSpell;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableOneDndSpiderClimbSpell"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableOneDndSpiderClimbSpell = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchOneDndSpellSpiderClimb());
        }

        toggle = MenuDraft.Shared.EnableOneDndStoneSkinSpell;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableOneDndStoneSkinSpell"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableOneDndStoneSkinSpell = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchOneDndSpellStoneSkin());
        }

        toggle = MenuDraft.Shared.EnableOneDndWitchBoltSpell;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableOneDndWitchBoltSpell"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableOneDndWitchBoltSpell = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchOneDndSpellWitchBolt());
        }

        toggle = MenuDraft.Shared.EnableOneDndTrueStrikeCantrip;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableOneDndTrueStrikeCantrip"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableOneDndTrueStrikeCantrip = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchOneDndSpellTrueStrike());
        }

        UI.Label();

        toggle = MenuDraft.Shared.AllowHasteCasting;
        if (UI.Toggle(Gui.Localize("ModUi/&AllowHasteCasting"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AllowHasteCasting = toggle;
            MenuDraft.Run(() => SpellsContext.SwitchHastedCasing());
        }

        toggle = MenuDraft.Shared.AllowStackedMaterialComponent;
        if (UI.Toggle(Gui.Localize("ModUi/&AllowStackedMaterialComponent"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AllowStackedMaterialComponent = toggle;
        }

        toggle = MenuDraft.Shared.EnableRelearnSpells;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRelearnSpells"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRelearnSpells = toggle;
        }

        toggle = MenuDraft.Shared.ChooseNewPreparedSpellsAtLevelUp;
        if (UI.Toggle(Gui.Localize("ModUi/&ChooseNewPreparedSpellsAtLevelUp"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.ChooseNewPreparedSpellsAtLevelUp = toggle;
        }

        toggle = MenuDraft.Shared.SwapShineCantrip;
        if (UI.Toggle(Gui.Localize("ModUI/&SwapShineCantrip"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.SwapShineCantrip = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchShineCantripDC());
        }
    }

    internal static void DisplaySpells()
    {
        UI.Label();

        UI.ActionButton(Gui.Localize("ModUi/&DocsSpells").Bold().Khaki(),
            () => UpdateContext.OpenDocumentation("Spells.md"), UI.Width(189f));

        UI.Label();

        DisplaySpellsGeneral();

        UI.Label();

        var intValue = SpellLevelFilter;
        // ReSharper disable once InvertIf
        if (UI.Slider(Gui.Localize("ModUi/&SpellLevelFilter"), ref intValue, ShowAll, 9, ShowAll))
        {
            SpellLevelFilter = intValue;
            SpellsContext.RecalculateDisplayedSpells();
        }

        UI.Label();

        // The menu's settings are another object after a room is joined or left, and their display filters may differ.
        // Checked in the Layout pass only, so every pass of a frame draws the same spells.
        if (UnityEngine.Event.current.type == UnityEngine.EventType.Layout &&
            !ReferenceEquals(_filteredWith, MenuDraft.Shared))
        {
            _filteredWith = MenuDraft.Shared;
            SpellsContext.RecalculateDisplayedSpells();
        }

        var toggle = MenuDraft.Shared.AllowDisplayingOfficialSpells;
        if (UI.Toggle(Gui.Localize("ModUi/&AllowDisplayingOfficialSpells"), ref toggle,
                UI.Width(ModUi.PixelsPerColumn)))
        {
            MenuDraft.Shared.AllowDisplayingOfficialSpells = toggle;
            SpellsContext.RecalculateDisplayedSpells();
        }

        toggle = MenuDraft.Shared.AllowDisplayingNonSuggestedSpells;
        if (UI.Toggle(Gui.Localize("ModUi/&AllowDisplayingNonSuggestedSpells"), ref toggle,
                UI.Width(ModUi.PixelsPerColumn)))
        {
            MenuDraft.Shared.AllowDisplayingNonSuggestedSpells = toggle;
            SpellsContext.RecalculateDisplayedSpells();
        }

        toggle = MenuDraft.Shared.AddNewScrollsToShops;
        if (UI.Toggle(Gui.Localize(Gui.Localize("ModUi/&AddNewScrollsToShops")), ref toggle,
                UI.Width(ModUi.PixelsPerColumn)))
        {
            MenuDraft.Shared.AddNewScrollsToShops = toggle;
            MenuDraft.Run(() => ShopStockContext.Sync());
        }

        toggle = MenuDraft.Shared.AddNewScrollsToTreasure;
        if (UI.Toggle(Gui.Localize(Gui.Localize("ModUi/&AddNewScrollsToTreasure")), ref toggle,
                UI.Width(ModUi.PixelsPerColumn)))
        {
            MenuDraft.Shared.AddNewScrollsToTreasure = toggle;
            MenuDraft.Run(() => ScrollsData.SwitchScrollsInTreasure());
        }

        UI.Label();

        using (UI.HorizontalScope())
        {
            var displaySpellListsToggle = MenuDraft.Local.DisplaySpellListsToggle.All(x => x.Value);

            toggle = displaySpellListsToggle;
            if (UI.Toggle(Gui.Localize("ModUi/&ExpandAll"), ref toggle, UI.Width(ModUi.PixelsPerColumn)))
            {
                foreach (var key in MenuDraft.Local.DisplaySpellListsToggle.Keys.ToHashSet())
                {
                    MenuDraft.Local.DisplaySpellListsToggle[key] = toggle;
                }
            }

            toggle = SpellsContext.IsSuggestedSetSelected();
            if (UI.Toggle(Gui.Localize("ModUi/&SelectSuggested"), ref toggle, UI.Width(ModUi.PixelsPerColumn)))
            {
                SpellsContext.SelectSuggestedSet(toggle);
            }

            toggle = SpellsContext.IsTabletopSetSelected();
            if (UI.Toggle(Gui.Localize("ModUi/&SelectTabletop"), ref toggle, UI.Width(ModUi.PixelsPerColumn)))
            {
                SpellsContext.SelectTabletopSet(toggle);
            }

            if (displaySpellListsToggle)
            {
                toggle = SpellsContext.IsAllSetSelected();
                if (UI.Toggle(Gui.Localize("ModUi/&SelectDisplayed"), ref toggle, UI.Width(ModUi.PixelsPerColumn)))
                {
                    SpellsContext.SelectAllSet(toggle);
                }
            }
        }

        UI.Div();

        foreach (var kvp in SpellsContext.SpellLists)
        {
            var spellListDefinition = kvp.Value;
            var spellListContext = SpellsContext.SpellListContextTab[spellListDefinition];
            var name = spellListDefinition.name;
            var displayToggle = MenuDraft.Local.DisplaySpellListsToggle[name];
            var sliderPos = MenuDraft.Local.SpellListSliderPosition[name];
            var spellEnabled = MenuDraft.Shared.SpellListSpellEnabled[name];
            var allowedSpells = spellListContext.DisplayedSpells;

            ModUi.DisplayDefinitions(
                kvp.Key.Khaki(),
                spellListContext.SwitchFromMenu,
                allowedSpells,
                spellEnabled,
                ref displayToggle,
                ref sliderPos,
                additionalRendering: AdditionalRendering);

            MenuDraft.Local.DisplaySpellListsToggle[name] = displayToggle;
            MenuDraft.Local.SpellListSliderPosition[name] = sliderPos;

            continue;

            void AdditionalRendering()
            {
                toggle = spellListContext.IsSuggestedSetSelected;
                if (UI.Toggle(Gui.Localize("ModUi/&SelectSuggested"), ref toggle, UI.Width(ModUi.PixelsPerColumn)))
                {
                    spellListContext.SelectSuggestedSetInternal(toggle);
                }

                toggle = spellListContext.IsTabletopSetSelected;
                if (UI.Toggle(Gui.Localize("ModUi/&SelectTabletop"), ref toggle, UI.Width(ModUi.PixelsPerColumn)))
                {
                    spellListContext.SelectTabletopSetInternal(toggle);
                }

                toggle = spellListContext.IsAllSetSelected;
                if (UI.Toggle(Gui.Localize("ModUi/&SelectDisplayed"), ref toggle, UI.Width(ModUi.PixelsPerColumn)))
                {
                    spellListContext.SelectAllSetInternal(toggle);
                }
            }
        }

        UI.Label();
    }
}
