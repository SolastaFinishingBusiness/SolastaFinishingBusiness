using SolastaUnfinishedBusiness.Api.LanguageExtensions;
using SolastaUnfinishedBusiness.Api.ModKit;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Displays;

internal static class ProficienciesDisplay
{
    private static bool _displayTabletop;

    private static void DisplayProficienciesGeneral()
    {
        var toggle = MenuDraft.Local.DisplayProficienciesGeneralToggle;
        if (UI.DisclosureToggle(Gui.Localize("ModUi/&General"), ref toggle, 200))
        {
            MenuDraft.Local.DisplayProficienciesGeneralToggle = toggle;
        }

        if (!MenuDraft.Local.DisplayProficienciesGeneralToggle)
        {
            return;
        }

        UI.Label();

        toggle = MenuDraft.Shared.DisableLevelPrerequisitesOnModFeats;
        if (UI.Toggle(Gui.Localize("ModUi/&DisableClassPrerequisitesOnModFeats"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.DisableLevelPrerequisitesOnModFeats = toggle;
        }

        toggle = MenuDraft.Shared.DisableRacePrerequisitesOnModFeats;
        if (UI.Toggle(Gui.Localize("ModUi/&DisableRacePrerequisitesOnModFeats"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.DisableRacePrerequisitesOnModFeats = toggle;
        }

        toggle = MenuDraft.Shared.DisableCastSpellPreRequisitesOnModFeats;
        if (UI.Toggle(Gui.Localize("ModUi/&DisableCastSpellPreRequisitesOnModFeats"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.DisableCastSpellPreRequisitesOnModFeats = toggle;
            MenuDraft.Run(() => FeatsContext.SwitchCastSpellPrerequisiteOnModFeats());
        }

        UI.Label();


        var intValue = MenuDraft.Shared.TotalFeatsGrantedFirstLevel;
        if (UI.Slider(Gui.Localize("ModUi/&TotalFeatsGrantedFirstLevel"), ref intValue,
                FeatsContext.MinInitialFeats, FeatsContext.MaxInitialFeats, 0, "",
                UI.AutoWidth()))
        {
            MenuDraft.Shared.TotalFeatsGrantedFirstLevel = intValue;
            MenuDraft.Run(() => FeatsContext.SwitchFirstLevelTotalFeats());
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnablesAsiAndFeat;
        if (UI.Toggle(Gui.Localize("ModUi/&EnablesAsiAndFeat"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnablesAsiAndFeat = toggle;
            MenuDraft.Run(() => FeatsContext.SwitchAsiAndFeat());
        }

        toggle = MenuDraft.Shared.EnableFeatsAtEveryFourLevels;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableFeatsAtEvenLevels"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableFeatsAtEveryFourLevels = toggle;
            MenuDraft.Run(() => FeatsContext.SwitchEveryFourLevelsFeats());
        }

        toggle = MenuDraft.Shared.EnableFeatsAtEveryFourLevelsMiddle;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableFeatsAtEvenLevelsMiddle"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableFeatsAtEveryFourLevelsMiddle = toggle;
            MenuDraft.Run(() => FeatsContext.SwitchEveryFourLevelsFeats(true));
        }

        UI.Label();

        toggle = MenuDraft.Shared.AccountForAllDiceOnFollowUpStrike;
        if (UI.Toggle(Gui.Localize("ModUi/&AccountForAllDiceOnFollowUpStrike"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AccountForAllDiceOnFollowUpStrike = toggle;
        }

        toggle = MenuDraft.Shared.AllowCantripsTriggeringOnWarMagic;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableCantripsTriggeringOnWarMagic"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AllowCantripsTriggeringOnWarMagic = toggle;
        }
    }

    internal static void DisplayProficiencies()
    {
        UI.Label();

        OtherHeaders();

        var displayToggle = MenuDraft.Local.DisplayFeatGroupsToggle;
        var sliderPos = MenuDraft.Local.FeatGroupSliderPosition;
        ModUi.DisplayDefinitions(
            Gui.Localize("ModUi/&FeatGroups"),
            MenuDraft.SwitchFeatGroup,
            FeatsContext.FeatGroups,
            MenuDraft.Shared.FeatGroupEnabled,
            ref displayToggle,
            ref sliderPos,
            headerRendering: () =>
            {
                UI.Label(Gui.Localize("ModUi/&FeatGroupsHelp"));
                UI.Label();
            },
            displaySelectTabletop: false);
        MenuDraft.Local.DisplayFeatGroupsToggle = displayToggle;
        MenuDraft.Local.FeatGroupSliderPosition = sliderPos;

        displayToggle = MenuDraft.Local.DisplayFeatsToggle;
        sliderPos = MenuDraft.Local.FeatSliderPosition;
        var isFeatTabletop = ModUi.DisplayDefinitions(
            Gui.Localize("ModUi/&Feats"),
            MenuDraft.SwitchFeat,
            FeatsContext.Feats,
            MenuDraft.Shared.FeatEnabled,
            ref displayToggle,
            ref sliderPos);
        MenuDraft.Local.DisplayFeatsToggle = displayToggle;
        MenuDraft.Local.FeatSliderPosition = sliderPos;

        displayToggle = MenuDraft.Local.DisplayFightingStylesToggle;
        sliderPos = MenuDraft.Local.FightingStyleSliderPosition;
        var isFightingStyleTabletop = ModUi.DisplayDefinitions(
            Gui.Localize("ModUi/&FightingStyles"),
            MenuDraft.SwitchFightingStyle,
            FightingStyleContext.FightingStyles,
            MenuDraft.Shared.FightingStyleEnabled,
            ref displayToggle,
            ref sliderPos);
        MenuDraft.Local.DisplayFightingStylesToggle = displayToggle;
        MenuDraft.Local.FightingStyleSliderPosition = sliderPos;

        displayToggle = MenuDraft.Local.DisplayInvocationsToggle;
        sliderPos = MenuDraft.Local.InvocationSliderPosition;
        var isInvocationTabletop = ModUi.DisplayDefinitions(
            Gui.Localize("ModUi/&Invocations"),
            MenuDraft.SwitchInvocation,
            InvocationsContext.Invocations,
            MenuDraft.Shared.InvocationEnabled,
            ref displayToggle,
            ref sliderPos);
        MenuDraft.Local.DisplayInvocationsToggle = displayToggle;
        MenuDraft.Local.InvocationSliderPosition = sliderPos;

        displayToggle = MenuDraft.Local.DisplayMetamagicToggle;
        sliderPos = MenuDraft.Local.MetamagicSliderPosition;
        var isMetamagicTabletop = ModUi.DisplayDefinitions(
            Gui.Localize("ModUi/&Metamagic"),
            MenuDraft.SwitchMetamagic,
            MetamagicContext.Metamagic,
            MenuDraft.Shared.MetamagicEnabled,
            ref displayToggle,
            ref sliderPos);
        MenuDraft.Local.DisplayMetamagicToggle = displayToggle;
        MenuDraft.Local.MetamagicSliderPosition = sliderPos;

        _displayTabletop = isFeatTabletop && isFightingStyleTabletop && isInvocationTabletop && isMetamagicTabletop;

        UI.Label();
    }

    private static void OtherHeaders()
    {
        using (UI.HorizontalScope())
        {
            UI.ActionButton(Gui.Localize("ModUi/&DocsFeats").Bold().Khaki(),
                () => UpdateContext.OpenDocumentation("Feats.md"), UI.Width(189f));
            UI.ActionButton(Gui.Localize("ModUi/&DocsFightingStyles").Bold().Khaki(),
                () => UpdateContext.OpenDocumentation("FightingStyles.md"), UI.Width(189f));
            UI.ActionButton(Gui.Localize("ModUi/&DocsInvocations").Bold().Khaki(),
                () => UpdateContext.OpenDocumentation("Invocations.md"), UI.Width(189f));
            UI.ActionButton(Gui.Localize("ModUi/&DocsMetamagic").Bold().Khaki(),
                () => UpdateContext.OpenDocumentation("Metamagic.md"), UI.Width(189f));
        }

        using (UI.HorizontalScope())
        {
            UI.ActionButton(Gui.Localize("ModUi/&DocsArcaneShots").Bold().Khaki(),
                () => UpdateContext.OpenDocumentation("ArcaneShots.md"), UI.Width(189f));
            UI.ActionButton(Gui.Localize("ModUi/&DocsInfusions").Bold().Khaki(),
                () => UpdateContext.OpenDocumentation("Infusions.md"), UI.Width(189f));
            UI.ActionButton(Gui.Localize("ModUi/&DocsManeuvers").Bold().Khaki(),
                () => UpdateContext.OpenDocumentation("Maneuvers.md"), UI.Width(189f));
            UI.ActionButton(Gui.Localize("ModUi/&DocsVersatilities").Bold().Khaki(),
                () => UpdateContext.OpenDocumentation("Versatilities.md"), UI.Width(189f));
        }

        UI.Label();

        DisplayProficienciesGeneral();

        UI.Label();

        using (UI.HorizontalScope())
        {
            var toggle =
                MenuDraft.Local.DisplayFeatsToggle &&
                MenuDraft.Local.DisplayFeatGroupsToggle &&
                MenuDraft.Local.DisplayFightingStylesToggle &&
                MenuDraft.Local.DisplayInvocationsToggle &&
                MenuDraft.Local.DisplayMetamagicToggle;

            if (UI.Toggle(Gui.Localize("ModUi/&ExpandAll"), ref toggle, UI.Width(ModUi.PixelsPerColumn)))
            {
                MenuDraft.Local.DisplayFeatsToggle = toggle;
                MenuDraft.Local.DisplayFeatGroupsToggle = toggle;
                MenuDraft.Local.DisplayFightingStylesToggle = toggle;
                MenuDraft.Local.DisplayInvocationsToggle = toggle;
                MenuDraft.Local.DisplayMetamagicToggle = toggle;
            }

            toggle =
                FeatsContext.Feats.Count == MenuDraft.Shared.FeatEnabled.Count &&
                FeatsContext.FeatGroups.Count == MenuDraft.Shared.FeatGroupEnabled.Count &&
                FightingStyleContext.FightingStyles.Count == MenuDraft.Shared.FightingStyleEnabled.Count &&
                InvocationsContext.Invocations.Count == MenuDraft.Shared.InvocationEnabled.Count &&
                MetamagicContext.Metamagic.Count == MenuDraft.Shared.MetamagicEnabled.Count;

            if (UI.Toggle(Gui.Localize("ModUi/&SelectAll"), ref toggle, UI.Width(ModUi.PixelsPerColumn)))
            {
                foreach (var feat in FeatsContext.Feats)
                {
                    MenuDraft.SwitchFeat(feat, toggle);
                }

                foreach (var featGroup in FeatsContext.FeatGroups)
                {
                    MenuDraft.SwitchFeatGroup(featGroup, toggle);
                }

                foreach (var fightingStyles in FightingStyleContext.FightingStyles)
                {
                    MenuDraft.SwitchFightingStyle(fightingStyles, toggle);
                }

                foreach (var invocation in InvocationsContext.Invocations)
                {
                    MenuDraft.SwitchInvocation(invocation, toggle);
                }

                foreach (var metamagic in MetamagicContext.Metamagic)
                {
                    MenuDraft.SwitchMetamagic(metamagic, toggle);
                }
            }

            toggle = _displayTabletop;
            if (UI.Toggle(Gui.Localize("ModUi/&SelectTabletop"), ref toggle, UI.Width(ModUi.PixelsPerColumn)))
            {
                foreach (var feat in FeatsContext.Feats)
                {
                    MenuDraft.SwitchFeat(feat,
                        toggle && ModUi.TabletopDefinitions.Contains(feat));
                }

                foreach (var featGroup in FeatsContext.FeatGroups)
                {
                    MenuDraft.SwitchFeatGroup(featGroup, toggle);
                }

                foreach (var fightingStyles in FightingStyleContext.FightingStyles)
                {
                    MenuDraft.SwitchFightingStyle(fightingStyles,
                        toggle && ModUi.TabletopDefinitions.Contains(fightingStyles));
                }

                foreach (var invocation in InvocationsContext.Invocations)
                {
                    MenuDraft.SwitchInvocation(invocation,
                        toggle && ModUi.TabletopDefinitions.Contains(invocation));
                }

                foreach (var metamagic in MetamagicContext.Metamagic)
                {
                    MenuDraft.SwitchMetamagic(metamagic,
                        toggle && ModUi.TabletopDefinitions.Contains(metamagic));
                }
            }
        }

        UI.Div();
    }
}
