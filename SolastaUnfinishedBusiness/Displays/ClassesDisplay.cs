using SolastaUnfinishedBusiness.Api.LanguageExtensions;
using SolastaUnfinishedBusiness.Api.ModKit;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;
using SolastaUnfinishedBusiness.Subclasses.Builders;

namespace SolastaUnfinishedBusiness.Displays;

internal static class ClassesDisplay
{
    internal static void DisplayClasses()
    {
        UI.Label();

        UI.ActionButton(Gui.Localize("ModUi/&DocsClasses").Bold().Khaki(),
            () => UpdateContext.OpenDocumentation("Classes.md"), UI.Width(189f));

        UI.Label();
        UI.Label("<color=#F0DAA0>" + Gui.Localize("Class/&InventorTitle") + ":</color>");
        UI.Label();

        var toggle = MenuDraft.Shared.InfusionsOnlyOnNonMagicalItems;
        if (UI.Toggle(Gui.Localize("ModUi/&InfusionsOnlyOnNonMagicalItems"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.InfusionsOnlyOnNonMagicalItems = toggle;
            MenuDraft.Run(() => InventorInfusions.SwitchInfusionTargetRule());
        }

        toggle = MenuDraft.Shared.InfusionSlotsReturnOnLongRestOnly;
        if (UI.Toggle(Gui.Localize("ModUi/&InfusionSlotsReturnOnLongRestOnly"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.InfusionSlotsReturnOnLongRestOnly = toggle;
            MenuDraft.Run(() => InventorInfusions.SwitchInfusionTargetRule());
        }

        UI.Label();
        UI.Label("<color=#F0DAA0>" + Gui.Localize("Class/&BardTitle") + ":</color>");
        UI.Label();

        toggle = MenuDraft.Shared.EnableBardCounterCharm2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableBardCounterCharm2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBardCounterCharm2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchBardCounterCharm());
        }

        toggle = MenuDraft.Shared.EnableBardExpertiseOneLevelBefore2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableBardExpertiseOneLevelBefore2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBardExpertiseOneLevelBefore2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchBardExpertiseOneLevelBefore());
        }

        toggle = MenuDraft.Shared.EnableBardSuperiorInspiration2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableBardSuperiorInspiration2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBardSuperiorInspiration2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchBardSuperiorInspiration());
        }

        toggle = MenuDraft.Shared.EnableBardWordsOfCreation2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableBardWordsOfCreation2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBardWordsOfCreation2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchBardWordsOfCreation());
        }

        toggle = MenuDraft.Shared.EnableBardScimitarSpecialization;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableScimitarSpecialization"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBardScimitarSpecialization = toggle;
            MenuDraft.Run(() => ClassesContext.SwitchBardScimitarSpecialization());
        }

        toggle = MenuDraft.Shared.RemoveBardSongOfRest2024;
        if (UI.Toggle(Gui.Localize("ModUi/&RemoveBardSongOfRest2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.RemoveBardSongOfRest2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchBardSongOfRest());
        }

        toggle = MenuDraft.Shared.EnableBardicInspiration2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableBardicInspiration2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBardicInspiration2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchBardBardicInspiration());
        }

        toggle = MenuDraft.Shared.EnableBardMagicalSecrets2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableBardMagicalSecrets2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBardMagicalSecrets2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchBardBardMagicalSecrets());
        }

        UI.Label();
        UI.Label("<color=#F0DAA0>" + Gui.Localize("Class/&BarbarianTitle") + ":</color>");
        UI.Label();

        toggle = MenuDraft.Shared.EnableBarbarianBrutalStrike2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableBarbarianBrutalStrike2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBarbarianBrutalStrike2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchBarbarianBrutalStrike());
        }

        toggle = MenuDraft.Shared.EnableBarbarianFightingStyle;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableBarbarianFightingStyle"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBarbarianFightingStyle = toggle;
            MenuDraft.Run(() => ClassesContext.SwitchBarbarianFightingStyle());
        }

        toggle = MenuDraft.Shared.EnableBarbarianInstinctivePounce2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableBarbarianInstinctivePounce2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBarbarianInstinctivePounce2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchBarbarianInstinctivePounce());
        }

        toggle = MenuDraft.Shared.EnableBarbarianPrimalKnowledge2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableBarbarianPrimalKnowledge2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBarbarianPrimalKnowledge2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchBarbarianPrimalKnowledge());
        }

        toggle = MenuDraft.Shared.EnableBarbarianPersistentRage2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableBarbarianPersistentRage2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBarbarianPersistentRage2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchBarbarianPersistentRage());
        }

        toggle = MenuDraft.Shared.EnableBarbarianRage2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableBarbarianRage2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBarbarianRage2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchBarbarianRage());
        }

        toggle = MenuDraft.Shared.EnableBarbarianReckless2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableBarbarianReckless2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBarbarianReckless2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchBarbarianReckless());
        }

        toggle = MenuDraft.Shared.EnableBarbarianRelentlessRage2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableBarbarianRelentlessRage2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBarbarianRelentlessRage2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchBarbarianRelentlessRage());
        }

        UI.Label();
        UI.Label("<color=#F0DAA0>" + Gui.Localize("Class/&ClericTitle") + ":</color>");
        UI.Label();

        toggle = MenuDraft.Shared.EnableClericBlessedStrikes2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableClericBlessedStrikes2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableClericBlessedStrikes2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchClericBlessedStrikes());
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnableClericDivineOrder2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableClericDivineOrder2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableClericDivineOrder2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchClericDivineOrder());
        }

        toggle = MenuDraft.Shared.EnableClericToLearnDomainAtLevel3;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableClericToLearnDomainAtLevel3"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableClericToLearnDomainAtLevel3 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchClericDomainLearningLevel());
        }

        toggle = MenuDraft.Shared.EnableClericSearUndead2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableClericSearUndead2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableClericSearUndead2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchClericSearUndead());
        }

        toggle = MenuDraft.Shared.EnableClericChannelDivinity2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableClericChannelDivinity2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableClericChannelDivinity2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchClericChannelDivinity());
            MenuDraft.Run(() => Tabletop2024Context.ApplyChannelDivinityRuleChange());
            // Redraws the selected hero's panel, so its Channel Divinity counter shows the new count at once
            MenuDraft.Run(() => CampaignsContext.GameHud.RefreshCharacterControlPanel());
        }

#if false
        toggle = MenuDraft.Shared.EnableClericDivineIntervention2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableClericDivineIntervention2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableClericDivineIntervention2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchClericDivineIntervention());
        }
#endif

        UI.Label();
        UI.Label("<color=#F0DAA0>" + Gui.Localize("Class/&DruidTitle") + ":</color>");
        UI.Label();

        toggle = MenuDraft.Shared.EnableDruidToLearnCircleAtLevel3;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableDruidToLearnCircleAtLevel3"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableDruidToLearnCircleAtLevel3 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchDruidCircleLearningLevel());
        }

        toggle = MenuDraft.Shared.EnableDruidWeaponProficiency2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableDruidWeaponProficiency2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableDruidWeaponProficiency2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchDruidWeaponProficiency());
        }

        toggle = MenuDraft.Shared.EnableDruidWildResurgence2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableDruidWildResurgence2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableDruidWildResurgence2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchDruidWildResurgence());
        }

        toggle = MenuDraft.Shared.EnableDruidMetalArmor2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableDruidMetalArmor2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableDruidMetalArmor2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchDruidMetalArmor());
        }

        toggle = MenuDraft.Shared.EnableDruidArchDruid2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableDruidArchDruid2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableDruidArchDruid2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchDruidArchDruid());
        }

        toggle = MenuDraft.Shared.EnableDruidWildshape2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableDruidWildshape2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableDruidWildshape2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchDruidWildshape());
        }

        UI.Label();
        UI.Label("<color=#F0DAA0>" + Gui.Localize("Class/&FighterTitle") + ":</color>");
        UI.Label();

        toggle = MenuDraft.Shared.EnableFighterSkillOptions2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableFighterSkillOptions2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableFighterSkillOptions2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchFighterSkillOptions());
        }

#if false
        toggle = MenuDraft.Shared.EnableFighterWeaponSpecialization;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableFighterWeaponSpecialization"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableFighterWeaponSpecialization = toggle;
            MenuDraft.Run(() => ClassesContext.SwitchFighterWeaponSpecialization());
        }
#endif

        toggle = MenuDraft.Shared.EnableFighterStudiedAttacks2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableFighterStudiedAttacks2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableFighterStudiedAttacks2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchFighterStudiedAttacks());
        }

        toggle = MenuDraft.Shared.EnableFighterTacticalMaster2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableFighterTacticalMaster2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableFighterTacticalMaster2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchFighterTacticalMaster());
        }

        toggle = MenuDraft.Shared.EnableFighterTacticalProgression2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableFighterTacticalProgression2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableFighterTacticalProgression2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchFighterTacticalProgression());
        }

        toggle = MenuDraft.Shared.EnableFighterIndomitableSaving2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableFighterIndomitableSaving2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableFighterIndomitableSaving2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchFighterIndomitableSaving());
        }

        toggle = MenuDraft.Shared.EnableFighterSecondWind2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableFighterSecondWind2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableFighterSecondWind2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchFighterSecondWind());
        }

        UI.Label();
        UI.Label("<color=#F0DAA0>" + Gui.Localize("Class/&MonkTitle") + ":</color>");
        UI.Label();

        toggle = MenuDraft.Shared.EnableMonkAbundantKi;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableMonkAbundantKi"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableMonkAbundantKi = toggle;
            MenuDraft.Run(() => ClassesContext.SwitchMonkAbundantKi());
        }

        toggle = MenuDraft.Shared.EnableMonkBodyAndMind2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableMonkBodyAndMind2024"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableMonkBodyAndMind2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchMonkBodyAndMind());
        }

        toggle = MenuDraft.Shared.EnableMonkDeflectAttacks2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableMonkDeflectAttacks2024"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableMonkDeflectAttacks2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchMonkDeflectAttacks());
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnableMonkFightingStyle;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableMonkFightingStyle"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableMonkFightingStyle = toggle;
            MenuDraft.Run(() => ClassesContext.SwitchMonkFightingStyle());
        }

        toggle = MenuDraft.Shared.EnableMonkHandwrapsOnGauntletSlot;
        if (UI.Toggle(Gui.Localize(Gui.Localize("ModUi/&EnableMonkHandwrapsOnGauntletSlot")), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableMonkHandwrapsOnGauntletSlot = toggle;
            MenuDraft.Run(() => ClassesContext.SwitchMonkHandwrapsGauntletSlot());
        }

        toggle = MenuDraft.Shared.EnableMonkHeightenedFocus2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableMonkHeightenedFocus2024"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableMonkHeightenedFocus2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchMonkHeightenedFocus());
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnableMonkImprovedUnarmoredMovement;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableMonkImprovedUnarmoredMovement"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableMonkImprovedUnarmoredMovement = toggle;
            MenuDraft.Run(() => ClassesContext.SwitchMonkImprovedUnarmoredMovement());
        }

        toggle = MenuDraft.Shared.EnableMonkSelfRestoration2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableMonkSelfRestoration2024"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableMonkSelfRestoration2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchMonkSelfRestoration());
        }

        toggle = MenuDraft.Shared.EnableMonkSuperiorDefense2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableMonkSuperiorDefense2024"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableMonkSuperiorDefense2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchMonkSuperiorDefense());
        }

        toggle = MenuDraft.Shared.EnableMonkUncannyMetabolism2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableMonkUncannyMetabolism2024"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableMonkUncannyMetabolism2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchMonkUncannyMetabolism());
        }

        toggle = MenuDraft.Shared.EnableMonkKatanaSpecialization;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableMonkKatanaSpecialization"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableMonkKatanaSpecialization = toggle;
            MenuDraft.Run(() => ClassesContext.SwitchMonkKatanaSpecialization());
        }

        toggle = MenuDraft.Shared.EnableMonkFocus2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableMonkFocus2024"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableMonkFocus2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchMonkFocus());
        }

        toggle = MenuDraft.Shared.EnableMonkMartialArts2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableMonkMartialArts2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableMonkMartialArts2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchMonkMartialArts());
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnableMonkStunningStrike2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableMonkStunningStrike2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableMonkStunningStrike2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchMonkStunningStrike());
        }

        UI.Label();
        UI.Label("<color=#F0DAA0>" + Gui.Localize("Class/&PaladinTitle") + ":</color>");
        UI.Label();

        toggle = MenuDraft.Shared.AddPaladinSmiteToggle;
        if (UI.Toggle(Gui.Localize("ModUi/&AddPaladinSmiteToggle"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AddPaladinSmiteToggle = toggle;
            MenuDraft.Run(() => Global.RefreshControlledCharacter());
        }

        toggle = MenuDraft.Shared.EnablePaladinAbjureFoes2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnablePaladinAbjureFoes2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnablePaladinAbjureFoes2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchPaladinAbjureFoes());
        }

        toggle = MenuDraft.Shared.EnablePaladinRechargeLv20Feature;
        if (UI.Toggle(Gui.Localize("ModUi/&EnablePaladinRestoreLevel20Feature"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnablePaladinRechargeLv20Feature = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchPaladinRechargeLv20Power());
        }

        toggle = MenuDraft.Shared.EnablePaladinRestoringTouch2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnablePaladinRestoringTouch2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnablePaladinRestoringTouch2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchPaladinRestoringTouch());
        }

        toggle = MenuDraft.Shared.EnablePaladinSpellCastingAtLevel1;
        if (UI.Toggle(Gui.Localize("ModUi/&EnablePaladinSpellCastingAtLevel1"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnablePaladinSpellCastingAtLevel1 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchPaladinSpellCastingAtOne());
        }

        UI.Label(Gui.Format("ModUi/&EnableSpellCastingAtLevel1Help", Gui.Localize("RestActivity/&RestActivityRespecTitle"),
            $"{Gui.Localize("ModUi/&Gameplay")} > {Gui.Localize("ModUi/&Rules")}"));

        toggle = MenuDraft.Shared.EnablePaladinAnyFightingStyle2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnablePaladinAnyFightingStyle2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnablePaladinAnyFightingStyle2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchPaladinAnyFightingStyle());
        }

        toggle = MenuDraft.Shared.ShowChannelDivinityOnPortrait;
        if (UI.Toggle(Gui.Localize("ModUi/&ShowChannelDivinityOnPortrait"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.ShowChannelDivinityOnPortrait = toggle;
        }

        toggle = MenuDraft.Shared.EnablePaladinChannelDivinity2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnablePaladinChannelDivinity2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnablePaladinChannelDivinity2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchPaladinChannelDivinity());
            MenuDraft.Run(() => Tabletop2024Context.ApplyChannelDivinityRuleChange());
            // Redraws the selected hero's panel, so its Channel Divinity counter shows the new count at once
            MenuDraft.Run(() => CampaignsContext.GameHud.RefreshCharacterControlPanel());
        }

        toggle = MenuDraft.Shared.EnablePaladinSmite2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnablePaladinSmite2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnablePaladinSmite2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchPaladinDivineSmite());
        }

        if (MenuDraft.Shared.EnablePaladinSmite2024)
        {
            toggle = MenuDraft.Shared.EnableSmiteSpells2024;
            if (UI.Toggle(" + " + Gui.Localize("ModUi/&EnableSmiteSpells2024"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.EnableSmiteSpells2024 = toggle;
                MenuDraft.Run(() => SmiteSpells2024Context.SwitchSmiteSpells());
            }
        }

        toggle = MenuDraft.Shared.EnablePaladinLayOnHands2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnablePaladinLayOnHands2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnablePaladinLayOnHands2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchPaladinLayOnHand());
        }

        UI.Label();
        UI.Label("<color=#F0DAA0>" + Gui.Localize("Class/&RangerTitle") + ":</color>");
        UI.Label();

        toggle = MenuDraft.Shared.AddHumanoidFavoredEnemyToRanger;
        if (UI.Toggle(Gui.Localize("ModUi/&AddHumanoidFavoredEnemyToRanger"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AddHumanoidFavoredEnemyToRanger = toggle;
            MenuDraft.Run(() => ClassesContext.SwitchRangerHumanoidFavoredEnemy());
        }

        toggle = MenuDraft.Shared.EnableRangerDeftExplorer2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRangerDeftExplorer2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRangerDeftExplorer2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchRangerDeftExplorer());
        }

        toggle = MenuDraft.Shared.EnableRangerExpertise2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRangerExpertise2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRangerExpertise2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchRangerExpertise());
        }

        toggle = MenuDraft.Shared.EnableRangerNatureShroud2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRangerNatureShroud2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRangerNatureShroud2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchRangerNatureShroud());
        }

        toggle = MenuDraft.Shared.EnableRangerPreciseHunter2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRangerPreciseHunter2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRangerPreciseHunter2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchRangerPreciseHunter());
        }

        toggle = MenuDraft.Shared.EnableRangerRelentlessHunter2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRangerRelentlessHunter2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRangerRelentlessHunter2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchRangerRelentlessHunter());

            if (toggle)
            {
                MenuDraft.Shared.EnableRangerRelentlessHunter2024AsNoConcentration = false;
            }
        }

        if (MenuDraft.Shared.EnableRangerRelentlessHunter2024)
        {
            toggle = MenuDraft.Shared.EnableRangerRelentlessHunter2024AsNoConcentration;
            if (UI.Toggle(Gui.Localize("ModUi/&EnableRangerRelentlessHunter2024AsNoConcentration"), ref toggle,
                    UI.AutoWidth()))
            {
                MenuDraft.Shared.EnableRangerRelentlessHunter2024AsNoConcentration = toggle;
            }
        }

        toggle = MenuDraft.Shared.EnableRangerRoving2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRangerRoving2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRangerRoving2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchRangerRoving());
        }

        toggle = MenuDraft.Shared.EnableRangerSpellCastingAtLevel1;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRangerSpellCastingAtLevel1"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRangerSpellCastingAtLevel1 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchRangerSpellCastingAtOne());
        }

        UI.Label(Gui.Format("ModUi/&EnableSpellCastingAtLevel1Help", Gui.Localize("RestActivity/&RestActivityRespecTitle"),
            $"{Gui.Localize("ModUi/&Gameplay")} > {Gui.Localize("ModUi/&Rules")}"));

        toggle = MenuDraft.Shared.EnableRangerTireless2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRangerTireless2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRangerTireless2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchRangerTireless());
        }

        toggle = MenuDraft.Shared.EnableRangerAnyFightingStyle2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRangerAnyFightingStyle2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRangerAnyFightingStyle2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchRangerAnyFightingStyle());
        }

        toggle = MenuDraft.Shared.RemoveRangerPrimevalAwareness2024;
        if (UI.Toggle(Gui.Localize("ModUi/&RemoveRangerPrimevalAwareness2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.RemoveRangerPrimevalAwareness2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchRangerPrimevalAwareness());
        }

        toggle = MenuDraft.Shared.EnableRangerFavoredEnemy2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRangerFavoredEnemy2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRangerFavoredEnemy2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchRangerFavoredEnemy());
        }

#if FB_DEVELOPMENT
        // development builds only, not saved: each arms one forced outcome for the next Update Hero answer
        toggle = HeroUpdateContext.DevFailNextCorrection;
        if (UI.Toggle(Gui.Localize("ModUi/&HeroUpdateDevFailNext"), ref toggle, UI.AutoWidth()))
        {
            HeroUpdateContext.DevFailNextCorrection = toggle;
        }

        toggle = HeroUpdateContext.DevDelayNextAnswer;
        if (UI.Toggle(Gui.Localize("ModUi/&HeroUpdateDevDelayNext"), ref toggle, UI.AutoWidth()))
        {
            HeroUpdateContext.DevDelayNextAnswer = toggle;
        }

        toggle = HeroUpdateContext.DevDropNextAnswer;
        if (UI.Toggle(Gui.Localize("ModUi/&HeroUpdateDevDropNext"), ref toggle, UI.AutoWidth()))
        {
            HeroUpdateContext.DevDropNextAnswer = toggle;
        }
#endif

        toggle = MenuDraft.Shared.EnableRangerFeralSenses2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRangerFeralSenses2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRangerFeralSenses2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchRangerFeralSenses());
        }

        toggle = MenuDraft.Shared.EnableRangerFoeSlayers2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRangerFoeSlayers2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRangerFoeSlayers2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchRangerFoeSlayers());
        }

        UI.Label();
        UI.Label("<color=#F0DAA0>" + Gui.Localize("Class/&RogueTitle") + ":</color>");
        UI.Label();

        toggle = MenuDraft.Shared.EnableRogueCunningStrike2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRogueCunningStrike2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRogueCunningStrike2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchRogueCunningStrike());
        }

        toggle = MenuDraft.Shared.EnableRogueFightingStyle;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRogueFightingStyle"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRogueFightingStyle = toggle;
            MenuDraft.Run(() => ClassesContext.SwitchRogueFightingStyle());
        }

        toggle = MenuDraft.Shared.EnableRogueSteadyAim2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRogueSteadyAim2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRogueSteadyAim2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchRogueSteadyAim());
        }

        toggle = MenuDraft.Shared.EnableRogueReliableTalent2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRogueReliableTalent2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRogueReliableTalent2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchRogueReliableTalent());
        }

        toggle = MenuDraft.Shared.EnableRogueScimitarSpecialization;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableScimitarSpecialization"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRogueScimitarSpecialization = toggle;
            MenuDraft.Run(() => ClassesContext.SwitchRogueScimitarSpecialization());
        }

        toggle = MenuDraft.Shared.RemoveRogueBlindSense2024;
        if (UI.Toggle(Gui.Localize("ModUi/&RemoveRogueBlindSense2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.RemoveRogueBlindSense2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchRogueBlindSense());
        }

        toggle = MenuDraft.Shared.EnableRogueSlipperyMind2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRogueSlipperyMind2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRogueSlipperyMind2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchRogueSlipperyMind());
        }

        UI.Label();
        UI.Label("<color=#F0DAA0>" + Gui.Localize("Class/&SorcererTitle") + ":</color>");
        UI.Label();

        toggle = MenuDraft.Shared.EnableSorcererArcaneApotheosis2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableSorcererArcaneApotheosis2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableSorcererArcaneApotheosis2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchSorcererArcaneApotheosis());
        }

        toggle = MenuDraft.Shared.EnableSorcererInnateSorcery2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableSorcererInnateSorcery2024"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableSorcererInnateSorcery2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchSorcererInnateSorcery());
        }

        toggle = MenuDraft.Shared.EnableSorcererMagicalGuidance;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableSorcererMagicalGuidance"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableSorcererMagicalGuidance = toggle;
            MenuDraft.Run(() => ClassesContext.SwitchSorcererMagicalGuidance());
        }

        toggle = MenuDraft.Shared.EnableSorcererQuickenedAction;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableSorcererQuickenedAction"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableSorcererQuickenedAction = toggle;
        }

        if (MenuDraft.Shared.EnableSorcererQuickenedAction)
        {
            toggle = MenuDraft.Shared.HideQuickenedActionWhenMetamagicOff;
            if (UI.Toggle(Gui.Localize("ModUi/&HideQuickenedActionWhenMetamagicOff"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.HideQuickenedActionWhenMetamagicOff = toggle;
            }
        }

        toggle = MenuDraft.Shared.EnableSorcererMetamagic2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableSorcererMetamagic2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableSorcererMetamagic2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchSorcererMetamagic());
        }

        toggle = MenuDraft.Shared.EnableSorcererOrigin2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableSorcererOrigin2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableSorcererOrigin2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchSorcererOriginLearningLevel());
        }

        toggle = MenuDraft.Shared.EnableSorcererSorcerousRestoration2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableSorcererSorcerousRestoration2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableSorcererSorcerousRestoration2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchSorcererSorcerousRestorationAtLevel5());
        }

        toggle = MenuDraft.Shared.EnableSorcererDraconicBloodlineAC2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableSorcererDraconicBloodlineAC2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableSorcererDraconicBloodlineAC2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchSorcererDraconicBloodlineAC());
        }

        UI.Label();
        UI.Label("<color=#F0DAA0>" + Gui.Localize("Class/&WarlockTitle") + ":</color>");
        UI.Label();

        toggle = MenuDraft.Shared.EnableWarlockMagicalCunningAndImprovedEldritchMaster2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableWarlockMagicalCunningAndImprovedEldritchMaster2024"),
                ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableWarlockMagicalCunningAndImprovedEldritchMaster2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchWarlockMagicalCunningAndImprovedEldritchMaster());
        }

        toggle = MenuDraft.Shared.EnableWarlockToLearnPatronAtLevel3;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableWarlockToLearnPatronAtLevel3"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableWarlockToLearnPatronAtLevel3 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchWarlockPatronLearningLevel());
        }

        toggle = MenuDraft.Shared.EnableWarlockInvocationProgression2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableWarlockInvocationProgression2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableWarlockInvocationProgression2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchWarlockInvocationsProgression());
        }

        UI.Label();
        UI.Label("<color=#F0DAA0>" + Gui.Localize("Class/&WizardTitle") + ":</color>");
        UI.Label();

        toggle = MenuDraft.Shared.EnableWizardMemorizeSpell2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableWizardMemorizeSpell2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableWizardMemorizeSpell2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchWizardMemorizeSpell());
        }

        toggle = MenuDraft.Shared.EnableWizardToLearnScholarAtLevel2;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableWizardToLearnScholarAtLevel2"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableWizardToLearnScholarAtLevel2 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchWizardScholar());
        }

        toggle = MenuDraft.Shared.EnableWizardToLearnSchoolAtLevel3;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableWizardToLearnSchoolAtLevel3"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableWizardToLearnSchoolAtLevel3 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchWizardSchoolOfMagicLearningLevel());
        }

        toggle = MenuDraft.Shared.EnableSignatureSpellsRelearn;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableSignatureSpellsRelearn"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableSignatureSpellsRelearn = toggle;
        }

        UI.Label();
    }
}
