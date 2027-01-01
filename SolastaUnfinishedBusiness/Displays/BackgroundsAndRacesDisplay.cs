using SolastaUnfinishedBusiness.Api.LanguageExtensions;
using SolastaUnfinishedBusiness.Api.ModKit;
using SolastaUnfinishedBusiness.Feats;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Displays;

internal static class BackgroundsAndRacesDisplay
{
    private static bool _displayTabletop;

    private static void DisplayBackgroundsAndRacesGeneral()
    {
        var toggle = MenuDraft.Local.DisplayBackgroundsAndRacesGeneralToggle;
        if (UI.DisclosureToggle(Gui.Localize("ModUi/&General"), ref toggle, 200))
        {
            MenuDraft.Local.DisplayBackgroundsAndRacesGeneralToggle = toggle;
        }

        if (!MenuDraft.Local.DisplayBackgroundsAndRacesGeneralToggle)
        {
            return;
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnableFlexibleBackgrounds;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableFlexibleBackgrounds"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableFlexibleBackgrounds = toggle;

            if (toggle)
            {
                // Turning Flexible Backgrounds ON disables Background Bonus Feats
                MenuDraft.Shared.EnableBackgroundBonusFeats = false;
            }

            MenuDraft.Run(() => FlexibleBackgroundsContext.SwitchFlexibleBackgrounds());
            MenuDraft.Run(() => Tabletop2024Context.SwitchBackgroundBonusFeats()); // update bonus-feat state if needed
        }

        toggle = MenuDraft.Shared.EnableFlexibleRaces;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableFlexibleRaces"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableFlexibleRaces = toggle;

            if (toggle)
            {
                // Turning Flexible Races ON disables Background ASI
                MenuDraft.Shared.EnableBackgroundASI = false;
            }

            MenuDraft.Run(() => FlexibleRacesContext.SwitchFlexibleRaces());
            MenuDraft.Run(() => Tabletop2024Context.SwitchBackgroundASI()); // update ASI state if needed
        }

        toggle = MenuDraft.Shared.EnableBackgroundASI;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableBackgroundAbilityScoreIncreases"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBackgroundASI = toggle;

            if (toggle)
            {
                // Turning Background ASI ON disables Flexible Races
                MenuDraft.Shared.EnableFlexibleRaces = false;
            }

            MenuDraft.Run(() => FlexibleRacesContext.SwitchFlexibleRaces()); // update flexible races state if needed
            MenuDraft.Run(() => Tabletop2024Context.SwitchBackgroundASI());

        }

        toggle = MenuDraft.Shared.EnableBackgroundBonusFeats;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableBackgroundBonusFeats"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBackgroundBonusFeats = toggle;

            if (toggle)
            {
                // Turning Bonus Feats ON disables Flexible Backgrounds
                MenuDraft.Shared.EnableFlexibleBackgrounds = false;
                MenuDraft.SwitchFeatGroup(GroupFeats.FeatGroupOrigin, true);
            }

            MenuDraft.Run(() => Tabletop2024Context.SwitchBackgroundBonusFeats());
            MenuDraft.Run(() => FlexibleBackgroundsContext.SwitchFlexibleBackgrounds()); // update flexible-backgrounds state if needed
        }

        if (MenuDraft.Shared.EnableBackgroundBonusFeats)
        {
            toggle = MenuDraft.Shared.AddOriginFeatsToAutoLearn;
            if (UI.Toggle(Gui.Localize("ModUi/&AddOriginFeatsToAutoLearn"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.AddOriginFeatsToAutoLearn = toggle;
                MenuDraft.Run(() => Tabletop2024Context.SwitchAddOriginFeatsToAutoLearn());
            }
        }

        UI.Label();

        toggle = MenuDraft.Shared.ChangeDragonbornElementalBreathUsages;
        if (UI.Toggle(Gui.Localize("ModUi/&ChangeDragonbornElementalBreathUsages"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.ChangeDragonbornElementalBreathUsages = toggle;
            MenuDraft.Run(() => RacesContext.SwitchDragonbornElementalBreathUsages());
        }

        toggle = MenuDraft.Shared.EnableAlternateHuman;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableAlternateHuman"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableAlternateHuman = toggle;
            MenuDraft.Run(() => FeatsContext.SwitchFirstLevelTotalFeats());
            MenuDraft.Run(() => Tabletop2024Context.SwitchBackgroundBonusFeats());
            MenuDraft.Run(() => Tabletop2024Context.SwitchBackgroundASI());
        }

        toggle = MenuDraft.Shared.UseOfficialSmallRacesDisWithHeavyWeapons;
        if (UI.Toggle(Gui.Localize("ModUi/&UseOfficialSmallRacesDisWithHeavyWeapons"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.UseOfficialSmallRacesDisWithHeavyWeapons = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.DisableSenseDarkVisionFromAllRaces;
        if (UI.Toggle(Gui.Localize("ModUi/&DisableSenseDarkVisionFromAllRaces"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.DisableSenseDarkVisionFromAllRaces = toggle;
            MenuDraft.Run(() => RacesContext.SwitchVision());
        }

        toggle = MenuDraft.Shared.DisableSenseSuperiorDarkVisionFromAllRaces;
        if (UI.Toggle(Gui.Localize("ModUi/&DisableSenseSuperiorDarkVisionFromAllRaces"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.DisableSenseSuperiorDarkVisionFromAllRaces = toggle;
            MenuDraft.Run(() => RacesContext.SwitchVision());
        }

        UI.Label();

        toggle = MenuDraft.Shared.AddDarknessPerceptiveToDarkRaces;
        if (UI.Toggle(Gui.Localize("ModUi/&AddDarknessPerceptiveToDarkRaces"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AddDarknessPerceptiveToDarkRaces = toggle;
            MenuDraft.Run(() => RacesContext.SwitchDarknessPerceptive());
        }

        UI.Label();

        toggle = MenuDraft.Shared.RaceLightSensitivityApplyOutdoorsOnly;
        if (UI.Toggle(Gui.Localize("ModUi/&RaceLightSensitivityApplyOutdoorsOnly"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.RaceLightSensitivityApplyOutdoorsOnly = toggle;
        }

        UI.Label();
    }

    internal static void DisplayBackgroundsAndRaces()
    {
        UI.Label();

        using (UI.HorizontalScope())
        {
            UI.ActionButton(Gui.Localize("ModUi/&DocsBackgrounds").Bold().Khaki(),
                () => UpdateContext.OpenDocumentation("Backgrounds.md"), UI.Width(189f));
            UI.ActionButton(Gui.Localize("ModUi/&DocsRaces").Bold().Khaki(),
                () => UpdateContext.OpenDocumentation("Races.md"), UI.Width(189f));
            UI.ActionButton(Gui.Localize("ModUi/&DocsSubraces").Bold().Khaki(),
                () => UpdateContext.OpenDocumentation("Subraces.md"), UI.Width(189f));
        }

        UI.Label();
        DisplayBackgroundsAndRacesGeneral();
        UI.Label();

        using (UI.HorizontalScope())
        {
            var toggle =
                MenuDraft.Local.DisplayBackgroundsToggle &&
                MenuDraft.Local.DisplayRacesToggle &&
                MenuDraft.Local.DisplaySubracesToggle;

            if (UI.Toggle(Gui.Localize("ModUi/&ExpandAll"), ref toggle, UI.Width(ModUi.PixelsPerColumn)))
            {
                MenuDraft.Local.DisplayBackgroundsToggle = toggle;
                MenuDraft.Local.DisplayRacesToggle = toggle;
                MenuDraft.Local.DisplaySubracesToggle = toggle;
            }

            toggle =
                BackgroundsContext.Backgrounds.Count == MenuDraft.Shared.BackgroundEnabled.Count &&
                RacesContext.Races.Count == MenuDraft.Shared.RaceEnabled.Count &&
                RacesContext.Subraces.Count == MenuDraft.Shared.SubraceEnabled.Count;

            if (UI.Toggle(Gui.Localize("ModUi/&SelectAll"), ref toggle, UI.Width(ModUi.PixelsPerColumn)))
            {
                foreach (var background in BackgroundsContext.Backgrounds)
                {
                    MenuDraft.SwitchBackground(background, toggle);
                }

                foreach (var race in RacesContext.Races)
                {
                    MenuDraft.SwitchRace(race, toggle);
                }

                foreach (var subrace in RacesContext.Subraces)
                {
                    MenuDraft.SwitchSubrace(subrace, toggle);
                }
            }

            toggle = _displayTabletop;
            if (UI.Toggle(Gui.Localize("ModUi/&SelectTabletop"), ref toggle, UI.Width(ModUi.PixelsPerColumn)))
            {
                foreach (var background in BackgroundsContext.Backgrounds)
                {
                    MenuDraft.SwitchBackground(background, toggle && ModUi.TabletopDefinitions.Contains(background));
                }

                foreach (var race in RacesContext.Races)
                {
                    MenuDraft.SwitchRace(race, toggle && ModUi.TabletopDefinitions.Contains(race));
                }

                foreach (var subrace in RacesContext.Subraces)
                {
                    MenuDraft.SwitchSubrace(subrace, toggle && ModUi.TabletopDefinitions.Contains(subrace));
                }
            }
        }

        UI.Div();

        var displayToggle = MenuDraft.Local.DisplayBackgroundsToggle;
        var sliderPos = MenuDraft.Local.BackgroundSliderPosition;
        var isBackgroundTabletop = ModUi.DisplayDefinitions(
            Gui.Localize("ModUi/&Backgrounds"),
            MenuDraft.SwitchBackground,
            BackgroundsContext.Backgrounds,
            MenuDraft.Shared.BackgroundEnabled,
            ref displayToggle,
            ref sliderPos);
        MenuDraft.Local.DisplayBackgroundsToggle = displayToggle;
        MenuDraft.Local.BackgroundSliderPosition = sliderPos;

        displayToggle = MenuDraft.Local.DisplayRacesToggle;
        sliderPos = MenuDraft.Local.RaceSliderPosition;
        var isRaceTabletop = ModUi.DisplayDefinitions(
            Gui.Localize("ModUi/&Races"),
            MenuDraft.SwitchRace,
            RacesContext.Races,
            MenuDraft.Shared.RaceEnabled,
            ref displayToggle,
            ref sliderPos);
        MenuDraft.Local.DisplayRacesToggle = displayToggle;
        MenuDraft.Local.RaceSliderPosition = sliderPos;

        displayToggle = MenuDraft.Local.DisplaySubracesToggle;
        sliderPos = MenuDraft.Local.SubraceSliderPosition;
        var isSubraceTabletop = ModUi.DisplayDefinitions(
            Gui.Localize("ModUi/&Subraces"),
            MenuDraft.SwitchSubrace,
            RacesContext.Subraces,
            MenuDraft.Shared.SubraceEnabled,
            ref displayToggle,
            ref sliderPos);
        MenuDraft.Local.DisplaySubracesToggle = displayToggle;
        MenuDraft.Local.SubraceSliderPosition = sliderPos;

        _displayTabletop = isBackgroundTabletop && isRaceTabletop && isSubraceTabletop;

#if false
        displayToggle = Main.Settings.DisplayDeitiesToggle;
        sliderPos = Main.Settings.DeitySliderPosition;
        ModUi.DisplayDefinitions(
            Gui.Localize("ModUi/&Deities"),
            DeitiesContext.Switch,
            DeitiesContext.Deities,
            Main.Settings.DeityEnabled,
            ref displayToggle,
            ref sliderPos);
        Main.Settings.DisplayDeitiesToggle = displayToggle;
        Main.Settings.DeitySliderPosition = sliderPos;
#endif

        UI.Label();
    }
}
