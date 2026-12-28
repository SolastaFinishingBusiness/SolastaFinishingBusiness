using System.Linq;
using SolastaUnfinishedBusiness.Api.LanguageExtensions;
using SolastaUnfinishedBusiness.Api.ModKit;
using SolastaUnfinishedBusiness.Models;
using SolastaUnfinishedBusiness.Subclasses;

namespace SolastaUnfinishedBusiness.Displays;

internal static class SubclassesDisplay
{
    private static void DisplaySubclassesGeneral()
    {
        var toggle = MenuDraft.Local.DisplaySubClassesGeneralToggle;
        if (UI.DisclosureToggle(Gui.Localize("ModUi/&General"), ref toggle, 200))
        {
            MenuDraft.Local.DisplaySubClassesGeneralToggle = toggle;
        }

        if (!MenuDraft.Local.DisplaySubClassesGeneralToggle)
        {
            return;
        }

        UI.Label();

        toggle = MenuDraft.Shared.AllowAlliesToPerceiveRangerGloomStalkerInNaturalDarkness;
        if (UI.Toggle(Gui.Localize("ModUi/&AllowAlliesToPerceiveRangerGloomStalkerInNaturalDarkness"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.AllowAlliesToPerceiveRangerGloomStalkerInNaturalDarkness = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnableBg3AbjurationArcaneWard;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableBG3AbjurationArcaneWard"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBg3AbjurationArcaneWard = toggle;
            MenuDraft.Run(() => WizardAbjuration.SwapAbjurationBaldurGate3Mode());
        }

        if (MenuDraft.Shared.EnableBg3AbjurationArcaneWard)
        {
            UI.Label(Gui.Localize("ModUi/&EnableBG3AbjurationArcaneWardHelp"));
            UI.Label();
        }

        toggle = MenuDraft.Shared.EnableBardHealingBalladOnLongRest;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableBardHealingBalladOnLongRest"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBardHealingBalladOnLongRest = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchBardHealingBalladOnLongRest());
        }

        toggle = MenuDraft.Shared.EnableRogueStrSaving;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRogueStrSaving"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRogueStrSaving = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.SwapAbjurationSavant;
        if (UI.Toggle(Gui.Localize("ModUi/&SwapAbjurationSavant"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.SwapAbjurationSavant = toggle;
            MenuDraft.Run(() => WizardAbjuration.SwapSavantAndSavant2024());
        }

        toggle = MenuDraft.Shared.SwapEvocationSavant;
        if (UI.Toggle(Gui.Localize("ModUi/&SwapEvocationSavant"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.SwapEvocationSavant = toggle;
            MenuDraft.Run(() => WizardEvocation.SwapSavantAndSavant2024());
        }

        toggle = MenuDraft.Shared.SwapEvocationPotentCantripAndSculptSpell;
        if (UI.Toggle(Gui.Localize("ModUi/&SwapEvocationPotentCantripAndSculptSpell"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.SwapEvocationPotentCantripAndSculptSpell = toggle;
            MenuDraft.Run(() => WizardEvocation.SwapEvocationPotentCantripAndSculptSpell());
        }

        toggle = MenuDraft.Shared.EvocationSculptSpellNoPerception;
        if (UI.Toggle(Gui.Localize("ModUi/&EvocationSculptSpellNoPerception"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EvocationSculptSpellNoPerception = toggle;
        }

        toggle = MenuDraft.Shared.EnableMartialChampion2024;
        if (UI.Toggle(Gui.Localize("ModUi/&SwapMartialChampion"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableMartialChampion2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchMartialChampion());
        }

        UI.Label();

        toggle = MenuDraft.Shared.RemoveSchoolRestrictionsFromShadowCaster;
        if (UI.Toggle(Gui.Localize("ModUi/&RemoveSchoolRestrictionsFromShadowCaster"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.RemoveSchoolRestrictionsFromShadowCaster = toggle;
            MenuDraft.Run(() => SubclassesContext.SwitchSchoolRestrictionsFromShadowCaster());
        }

        toggle = MenuDraft.Shared.RemoveSchoolRestrictionsFromSpellBlade;
        if (UI.Toggle(Gui.Localize("ModUi/&RemoveSchoolRestrictionsFromSpellBlade"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.RemoveSchoolRestrictionsFromSpellBlade = toggle;
            MenuDraft.Run(() => SubclassesContext.SwitchSchoolRestrictionsFromSpellBlade());
        }

        UI.Label();

        var intValue = MenuDraft.Shared.WildSurgeDieRollThreshold;
        if (UI.Slider(Gui.Localize("ModUi/&WildSurgeDieRollThreshold"), ref intValue, 1, 20,
                2, string.Empty, UI.AutoWidth()))
        {
            MenuDraft.Shared.WildSurgeDieRollThreshold = intValue;
            MenuDraft.Run(() => SorcerousWildMagic.SwitchWildSurgeChanceDieThreshold());
        }

        UI.Label();
    }

    internal static void DisplaySubclasses()
    {
        UI.Label();

        UI.ActionButton(Gui.Localize("ModUi/&DocsSubclasses").Bold().Khaki(),
            () => UpdateContext.OpenDocumentation("SubClasses.md"), UI.Width(189f));

        UI.Label();

        DisplaySubclassesGeneral();

        UI.Label();

        using (UI.HorizontalScope())
        {
            var toggle = MenuDraft.Local.DisplayKlassToggle.All(x => x.Value);
            if (UI.Toggle(Gui.Localize("ModUi/&ExpandAll"), ref toggle, UI.Width(ModUi.PixelsPerColumn)))
            {
                foreach (var key in MenuDraft.Local.DisplayKlassToggle.Keys.ToHashSet())
                {
                    MenuDraft.Local.DisplayKlassToggle[key] = toggle;
                }
            }

            toggle = SubclassesContext.IsAllSetSelected();
            if (UI.Toggle(Gui.Localize("ModUi/&SelectAll"), ref toggle, UI.Width(ModUi.PixelsPerColumn)))
            {
                SubclassesContext.SelectAllSet(toggle);
            }

            toggle = SubclassesContext.IsTabletopSetSelected();
            if (UI.Toggle(Gui.Localize("ModUi/&SelectTabletop"), ref toggle, UI.Width(ModUi.PixelsPerColumn)))
            {
                SubclassesContext.SelectTabletopSet(toggle);
            }
        }

        UI.Div();

        foreach (var kvp in SubclassesContext.Klasses)
        {
            var displayName = kvp.Key;
            var klassName = kvp.Value.Item1;
            var klassDefinition = kvp.Value.Item2;
            var subclassListContext = SubclassesContext.KlassListContextTab[klassDefinition];
            var displayToggle = MenuDraft.Local.DisplayKlassToggle[klassName];
            var sliderPos = MenuDraft.Local.KlassListSliderPosition[klassName];
            var subclassEnabled = MenuDraft.Shared.KlassListSubclassEnabled[klassName];

            ModUi.DisplayDefinitions(
                displayName.Khaki(),
                subclassListContext.SwitchFromMenu,
                subclassListContext.AllSubClasses,
                subclassEnabled,
                ref displayToggle,
                ref sliderPos);

            MenuDraft.Local.DisplayKlassToggle[klassName] = displayToggle;
            MenuDraft.Local.KlassListSliderPosition[klassName] = sliderPos;
        }

        UI.Label();
    }
}
