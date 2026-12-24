using System;
using System.Diagnostics;
using System.Linq;
using SolastaUnfinishedBusiness.Api.ModKit;
using SolastaUnfinishedBusiness.Feats;
using SolastaUnfinishedBusiness.Models;
using SolastaUnfinishedBusiness.Subclasses;
#if DEBUG
using UnityExplorer;
#endif

namespace SolastaUnfinishedBusiness.Displays;

internal static class ToolsDisplay
{
    private static string ExportFileName { get; set; } =
        ServiceRepository.GetService<INetworkingService>().GetUserName();

#if DEBUG
    private static bool IsUnityExplorerEnabled { get; set; }
#endif

    internal static void DisplayGameplay()
    {
        DisplayGeneral();
        UI.Label();
        DisplayMultiplayer();

        UI.Label();
        UI.Label(Gui.Localize("ModUi/&TableTopHelp1"));
        UI.Label(Gui.Localize("ModUi/&TableTopHelp2"));
        // The preset buttons only store the settings; their switch functions run at the next start.
        UI.Label(Gui.Localize("ModUi/&TableTopHelp3"));
        UI.Label();

        var width = UI.Width(195f);

        using (UI.HorizontalScope())
        {
            UI.ActionButton(Gui.Localize("ModUi/&TableTopButton"), SelectTabletopSet, width);
            UI.ActionButton(Gui.Localize("ModUi/&ModQoL"), () => SwitchTabletop(TagType.QoL), width);
        }

        using (UI.HorizontalScope())
        {
            UI.ActionButton(Gui.Localize("ModUi/&TableTop2014"), () => SwitchTabletop(TagType.T2014), width);
            UI.ActionButton(Gui.Localize("ModUi/&TableTop2024"), () => SwitchTabletop(TagType.T2024), width);
        }

        UI.Label();
        DisplayTabletop2014();
        UI.Label();
        DisplayTabletop2024();
        UI.Label();
    }

    private static void SwitchTabletop(TagType tagType)
    {
        var properties = typeof(Settings).GetProperties()
            .Where(prop =>
                prop.IsDefined(typeof(Tag), false) &&
                ((Tag[])prop.GetCustomAttributes(typeof(Tag), false)).Any(x => x.Type == tagType))
            .ToArray();

        foreach (var property in properties)
        {
            property.SetValue(MenuDraft.For(property.Name), true);
        }

        // setting the properties directly skips their switch functions; run the ones a client also runs when it
        // takes these settings from a host, so both computers build the same definitions from them. The preset's
        // other options still take effect after a restart.
        //
        // A 2024 preset turns both Channel Divinity options on: with every setting assigned, the heroes' counts are
        // converted once to the resulting options (nothing changes when they already follow them), before the
        // switches and the redraw below. For an online host all of it waits for the Save that applies the draft.
        MenuDraft.Run(() => Tabletop2024Context.ApplyChannelDivinityRuleChange());
        MenuDraft.Run(() => MultiplayerSessionContext.ReapplyDefinitionSwitches());
    }

    private static void SelectTabletopSet()
    {
        foreach (var background in BackgroundsContext.Backgrounds)
        {
            MenuDraft.SwitchBackground(background, ModUi.TabletopDefinitions.Contains(background));
        }

        foreach (var race in RacesContext.Races)
        {
            MenuDraft.SwitchRace(race, ModUi.TabletopDefinitions.Contains(race));
        }

        foreach (var subrace in RacesContext.Subraces)
        {
            MenuDraft.SwitchSubrace(subrace, ModUi.TabletopDefinitions.Contains(subrace));
        }

        foreach (var feat in FeatsContext.Feats)
        {
            MenuDraft.SwitchFeat(feat, ModUi.TabletopDefinitions.Contains(feat));
        }

        foreach (var featGroup in FeatsContext.FeatGroups)
        {
            MenuDraft.SwitchFeatGroup(featGroup, true);
        }

        foreach (var fightingStyles in FightingStyleContext.FightingStyles)
        {
            MenuDraft.SwitchFightingStyle(fightingStyles, ModUi.TabletopDefinitions.Contains(fightingStyles));
        }

        foreach (var invocation in InvocationsContext.Invocations)
        {
            MenuDraft.SwitchInvocation(invocation, ModUi.TabletopDefinitions.Contains(invocation));
        }

        foreach (var metamagic in MetamagicContext.Metamagic)
        {
            MenuDraft.SwitchMetamagic(metamagic, ModUi.TabletopDefinitions.Contains(metamagic));
        }

        SpellsContext.SelectTabletopSet(true);
        SubclassesContext.SelectTabletopSet(true);
    }

#if DEBUG
    private static void EnableUnityExplorerUi()
    {
        IsUnityExplorerEnabled = true;

        try
        {
            ExplorerStandalone.CreateInstance();
        }
        catch
        {
            // ignored
        }
    }
#endif

    private static void DisplayGeneral()
    {
        UI.Label();

#if DEBUG
        var size = IsUnityExplorerEnabled ? 195f : 145f;
#else
        // ReSharper disable once ConvertToConstant.Local
        var size = 195f;
#endif

        var width = UI.Width(size);

        using (UI.HorizontalScope())
        {
            // Update only when a newer version is out, Rollback only while the last update's backup is complete
            // The percentage button is only a placeholder for the transfer. Checking and the install that follows the
            // download show their own text in the status line below, and no Update action is offered meanwhile
            // (IsUpdateAvailable needs the Available state).
            if (UpdateContext.State == UpdateContext.UpdateState.Downloading)
            {
                UI.ActionButton($"{UpdateContext.Progress}%", () => { }, width);
            }
            else if (UpdateContext.IsUpdateAvailable)
            {
                UI.ActionButton(Gui.Localize("ModUi/&Update"), UpdateContext.UpdateMod, width);
            }

            if (UpdateContext.CanCheck)
            {
                UI.ActionButton(Gui.Localize("ModUi/&CheckForUpdates"), () => UpdateContext.CheckForUpdates(true),
                    width);
            }

            if (UpdateContext.CanRollback)
            {
                UI.ActionButton(Gui.Localize("ModUi/&Rollback"), UpdateContext.DisplayRollbackMessage, width);
            }

            UI.ActionButton(Gui.Localize("ModUi/&Changelog"), UpdateContext.OpenChangeLog, width);

#if FB_DEVELOPMENT
            // development builds only: the update's progress message with made-up progress (nothing is downloaded)
            if (UpdateContext.CanPreviewProgress)
            {
                UI.ActionButton(Gui.Localize("ModUi/&UpdateProgressPreview"), UpdateContext.StartProgressPreview,
                    UI.Width(220f));
            }

            // development builds only: writes and reads back a hero's spell points elements, results in the log
            UI.ActionButton(Gui.Localize("ModUi/&SpellPointsSerializationCheck"), SpellPointsSerializationCheck.Run,
                UI.Width(220f));
#endif

#if DEBUG
            if (!IsUnityExplorerEnabled)
            {
                UI.ActionButton(Gui.Localize("ModUi/&UnityExplorer"), EnableUnityExplorerUi, UI.Width(145f));
            }
#endif
        }

        // what the last check, download or install did
        var updateStatus = UpdateContext.StatusText;

        if (updateStatus.Length > 0)
        {
            UI.Label(updateStatus);
        }

        UI.Label();

        var toggle = MenuDraft.Shared.EnablePcgRandom;
        if (UI.Toggle(Gui.Localize("ModUi/&EnablePcgRandom"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnablePcgRandom = toggle;
        }

        toggle = MenuDraft.Shared.EnableCustomPortraits;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableCustomPortraits"), ref toggle))
        {
            MenuDraft.Shared.EnableCustomPortraits = toggle;
        }

        if (MenuDraft.Shared.EnableCustomPortraits)
        {
            UI.Label();

            UI.ActionButton(Gui.Localize("ModUi/&PortraitsOpenFolder"), () =>
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = PortraitsContext.PortraitsFolder, UseShellExecute = true, Verb = "open"
                });
            }, UI.Width(292f));

            UI.Label();
            UI.Label(Gui.Localize("ModUi/&EnableCustomPortraitsHelp"));
        }

        UI.Label();

        toggle = MenuDraft.Shared.DisableMultilineSpellOffering;
        if (UI.Toggle(Gui.Localize("ModUi/&DisableMultilineSpellOffering"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.DisableMultilineSpellOffering = toggle;
        }

        // read when the casting panel is bound, so a change shows the next time the panel opens
        toggle = MenuDraft.Shared.CastingPanelSlotsRowAtBottom;
        if (UI.Toggle(Gui.Localize("ModUi/&CastingPanelSlotsRowAtBottom"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.CastingPanelSlotsRowAtBottom = toggle;
        }

        toggle = MenuDraft.Shared.DisableUnofficialTranslations;
        if (UI.Toggle(Gui.Localize("ModUi/&DisableUnofficialTranslations"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.DisableUnofficialTranslations = toggle;
        }

        DisplayFixAsianLanguagesTextWrap();

        toggle = MenuDraft.Shared.WideScreenBattleUI;
        if (UI.Toggle(Gui.Localize("ModUi/&WideScreenBattleUI"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.WideScreenBattleUI = toggle;
        }

        if (!Gui.GameCampaign)
        {
            return;
        }

        UI.Label();

        var gameCampaign = Gui.GameCampaign;

        if (!gameCampaign)
        {
            return;
        }

        UI.Label();

        using (UI.HorizontalScope())
        {
            UI.Label(Gui.Localize("ModUi/&IncreaseGameTimeBy"), UI.Width(300f));
            UI.ActionButton("1 hour", () => gameCampaign.UpdateTime(60 * 60), UI.Width(100f));
            UI.ActionButton("6 hours", () => gameCampaign.UpdateTime(60 * 60 * 6), UI.Width(100f));
            UI.ActionButton("12 hours", () => gameCampaign.UpdateTime(60 * 60 * 12), UI.Width(100f));
            UI.ActionButton("24 hours", () => gameCampaign.UpdateTime(60 * 60 * 24), UI.Width(100f));
        }
    }

    // How this computer wraps text is its own choice (MenuDraft.Local), so a multiplayer guest can change it while the
    // rest of the menu shows the host's settings greyed out. The text patches read it each time they wrap a text.
    private static void DisplayFixAsianLanguagesTextWrap()
    {
        UI.AlwaysEnabled(() =>
        {
            var toggle = MenuDraft.Local.FixAsianLanguagesTextWrap;
            if (UI.Toggle(Gui.Localize("ModUi/&FixAsianLanguagesTextWrap"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Local.FixAsianLanguagesTextWrap = toggle;
            }
        });
    }

    private static void DisplayMultiplayer()
    {
        var toggle = MenuDraft.Local.DisplayMultiplayerToggle;
        if (UI.DisclosureToggle(Gui.Localize("ModUi/&Multiplayer"), ref toggle, 200))
        {
            MenuDraft.Local.DisplayMultiplayerToggle = toggle;
        }

        if (!MenuDraft.Local.DisplayMultiplayerToggle)
        {
            return;
        }

        UI.Label(Gui.Localize("ModUi/&SettingsHelp"));
        UI.Label();

        using (UI.HorizontalScope())
        {
            UI.ActionButton(Gui.Localize("ModUi/&SettingsExport"), () =>
            {
                Main.SaveSettings(ExportFileName);
            }, UI.Width(144f));

            UI.ActionButton(Gui.Localize("ModUi/&SettingsRemove"), () =>
            {
                Main.RemoveSettings(ExportFileName);
            }, UI.Width(144f));

            var text = ExportFileName;

            UI.ActionTextField(ref text, string.Empty, s => { ExportFileName = s; }, null, UI.Width(144f));
        }

        using (UI.HorizontalScope())
        {
            UI.ActionButton(Gui.Localize("ModUi/&SettingsRefresh"), Main.LoadSettingFilenames, UI.Width(144f));
            UI.ActionButton(Gui.Localize("ModUi/&SettingsOpenFolder"), () =>
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = Main.SettingsFolder, UseShellExecute = true, Verb = "open"
                });
            }, UI.Width(292f));
        }

        if (Main.SettingsFiles.Length == 0)
        {
            return;
        }

        UI.Label();
        UI.Label(Gui.Localize("ModUi/&SettingsLoad"));
        UI.Label();

        var intValue = -1;
        if (UI.SelectionGrid(ref intValue, Main.SettingsFiles, Main.SettingsFiles.Length, 4, UI.Width(440f)))
        {
            Main.LoadSettings(Main.SettingsFiles[intValue]);
        }
    }

    private static void DisplayTabletop2024()
    {
        var toggle = MenuDraft.Local.DisplayTabletop2024;
        if (UI.DisclosureToggle(Gui.Localize("ModUi/&OneDnd"), ref toggle, 200))
        {
            MenuDraft.Local.DisplayTabletop2024 = toggle;
        }

        if (!MenuDraft.Local.DisplayTabletop2024)
        {
            return;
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

        toggle = MenuDraft.Shared.EnableSurprisedToEnforceDisadvantage;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableSurprisedToEnforceDisadvantage"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableSurprisedToEnforceDisadvantage = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchSurprisedEnforceDisadvantage());
        }

        toggle = MenuDraft.Shared.UseWeaponMasterySystem;
        if (UI.Toggle(Gui.Localize("ModUi/&UseWeaponMasterySystem"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.UseWeaponMasterySystem = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchWeaponMastery());
        }

        if (MenuDraft.Shared.UseWeaponMasterySystem)
        {
            toggle = MenuDraft.Shared.UseWeaponMasteryMonkWayOfBlade;
            if (UI.Toggle(Gui.Localize("ModUi/&UseWeaponMasteryMonkWayOfBlade"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.UseWeaponMasteryMonkWayOfBlade = toggle;
                MenuDraft.Run(() => Tabletop2024Context.SwitchWayOfBladeWeaponMastery());
            }

            toggle = MenuDraft.Shared.UseWeaponMasterySystemAddWeaponTag;
            if (UI.Toggle(Gui.Localize("ModUi/&UseWeaponMasterySystemAddWeaponTag"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.UseWeaponMasterySystemAddWeaponTag = toggle;
            }

            toggle = MenuDraft.Shared.UseWeaponMasterySystemAddCleaveDamage;
            if (UI.Toggle(Gui.Localize("ModUi/&UseWeaponMasterySystemAddCleaveDamage"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.UseWeaponMasterySystemAddCleaveDamage = toggle;
            }

            toggle = MenuDraft.Shared.UseWeaponMasterySystemFlurryTriggersMastery;
            if (UI.Toggle(Gui.Localize("ModUi/&UseWeaponMasterySystemFlurryTriggersMastery"), ref toggle,
                    UI.AutoWidth()))
            {
                MenuDraft.Shared.UseWeaponMasterySystemFlurryTriggersMastery = toggle;
            }

            toggle = MenuDraft.Shared.UseWeaponMasterySystemNickExtraAttackTriggersMastery;
            if (UI.Toggle(Gui.Localize("ModUi/&UseWeaponMasterySystemNickExtraAttackTriggersMastery"), ref toggle,
                    UI.AutoWidth()))
            {
                MenuDraft.Shared.UseWeaponMasterySystemNickExtraAttackTriggersMastery = toggle;
            }

            toggle = MenuDraft.Shared.UseWeaponMasterySystemNickDualFlurry;
            if (UI.Toggle(Gui.Localize("ModUi/&UseWeaponMasterySystemNickDualFlurry"), ref toggle,
                    UI.AutoWidth()))
            {
                MenuDraft.Shared.UseWeaponMasterySystemNickDualFlurry = toggle;
            }

            toggle = MenuDraft.Shared.UseWeaponMasterySystemPushSave;
            if (UI.Toggle(Gui.Localize("ModUi/&UseWeaponMasterySystemPushSave"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.UseWeaponMasterySystemPushSave = toggle;
            }

            Tabletop2024Context.DisplayWeaponMasteryCustomization();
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

        toggle = MenuDraft.Shared.EnableDruidElementalFury2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableDruidElementalFury2024"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableDruidElementalFury2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchDruidElementalFury());
        }

        toggle = MenuDraft.Shared.EnableDruidPrimalOrder2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableDruidPrimalOrder2024"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableDruidPrimalOrder2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchDruidPrimalOrder());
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

        toggle = MenuDraft.Shared.EnableMonkHeightenedFocus2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableMonkHeightenedFocus2024"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableMonkHeightenedFocus2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchMonkHeightenedFocus());
        }

        UI.Label();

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

        UI.Label();
        UI.Label("<color=#F0DAA0>" + Gui.Localize("ModUi/&DocsRaces") + ":</color>");
        UI.Label();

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

            MenuDraft.Run(() => FlexibleBackgroundsContext.SwitchFlexibleBackgrounds()); // update flexible-backgrounds state if needed
            MenuDraft.Run(() => Tabletop2024Context.SwitchBackgroundBonusFeats());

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

        toggle = MenuDraft.Shared.RaceLightSensitivityApplyOutdoorsOnly;
        if (UI.Toggle(Gui.Localize("ModUi/&RaceLightSensitivityApplyOutdoorsOnly"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.RaceLightSensitivityApplyOutdoorsOnly = toggle;
        }

        UI.Label();

        UI.Label();
        UI.Label("<color=#F0DAA0>" + Gui.Localize("ModUi/&DocsSpells") + ":</color>");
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
        UI.Label("<color=#F0DAA0>" + Gui.Localize("ModUi/&DocsSubclasses") + ":</color>");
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
        // ReSharper disable once InvertIf
        if (UI.Toggle(Gui.Localize("ModUi/&SwapMartialChampion"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableMartialChampion2024 = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchMartialChampion());
        }
    }

    private static void DisplayTabletop2014()
    {
        var toggle = MenuDraft.Local.DisplayTabletopToggle;
        if (UI.DisclosureToggle(Gui.Localize("ModUi/&Tabletop"), ref toggle, 200))
        {
            MenuDraft.Local.DisplayTabletopToggle = toggle;
        }

        if (!MenuDraft.Local.DisplayTabletopToggle)
        {
            return;
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnableLevel20;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableLevel20"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableLevel20 = toggle;
        }

        toggle = MenuDraft.Shared.EnableMulticlass;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableMulticlass"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableMulticlass = toggle;
            MenuDraft.Shared.MaxAllowedClasses = MulticlassContext.DefaultClasses;
            MenuDraft.Shared.EnableMinInOutAttributes = true;
            MenuDraft.Shared.DisplayAllKnownSpellsDuringLevelUp = true;
            MenuDraft.Shared.DisplayPactSlotsOnSpellSelectionPanel = true;
            MenuDraft.Shared.AlwaysSpendPactSlotsFirst = true;
        }

        if (MenuDraft.Shared.EnableMulticlass)
        {
            UI.Label();

            var intValue = MenuDraft.Shared.MaxAllowedClasses;
            if (UI.Slider(Gui.Localize("ModUi/&MaxAllowedClasses"), ref intValue,
                    MulticlassContext.MinClasses, MulticlassContext.MaxClasses, MulticlassContext.DefaultClasses,
                    "", UI.AutoWidth()))
            {
                //For some reason Math.Clamp is not available
                MenuDraft.Shared.MaxAllowedClasses = intValue switch
                {
                    < MulticlassContext.MinClasses => MulticlassContext.MinClasses,
                    > MulticlassContext.MaxClasses => MulticlassContext.MaxClasses,
                    _ => intValue
                };
            }

            UI.Label();

            toggle = MenuDraft.Shared.DisplayAllKnownSpellsDuringLevelUp;
            if (UI.Toggle(Gui.Localize("ModUi/&DisplayAllKnownSpellsDuringLevelUp"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.DisplayAllKnownSpellsDuringLevelUp = toggle;
            }

            toggle = MenuDraft.Shared.DisplayPactSlotsOnSpellSelectionPanel;
            if (UI.Toggle(Gui.Localize("ModUi/&DisplayPactSlotsOnSpellSelectionPanel"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.DisplayPactSlotsOnSpellSelectionPanel = toggle;
            }

            toggle = MenuDraft.Shared.EnableMinInOutAttributes;
            if (UI.Toggle(Gui.Localize("ModUi/&EnableMinInOutAttributes"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.EnableMinInOutAttributes = toggle;
            }

            toggle = MenuDraft.Shared.AlwaysSpendPactSlotsFirst;
            if (UI.Toggle(Gui.Localize("ModUi/&AlwaysSpendPactSlotsFirst"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.AlwaysSpendPactSlotsFirst = toggle;
            }

            if (!MenuDraft.Shared.AlwaysSpendPactSlotsFirst)
            {
                UI.Label();
                UI.Label(Gui.Localize("ModUi/&MulticlassKeyHelp"));    
            }
        }

        UI.Label();

        toggle = MenuDraft.Shared.DontEndTurnAfterReady;
        if (UI.Toggle(Gui.Localize("ModUi/&DontEndTurnAfterReady"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.DontEndTurnAfterReady = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnableProneAction;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableProneAction"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableProneAction = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchProneAction());
        }

        toggle = MenuDraft.Shared.EnableGrappleAction;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableGrappleAction"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableGrappleAction = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchGrappleAction());
        }

        toggle = MenuDraft.Shared.EnableHelpAction;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableHelpAction"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableHelpAction = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchHelpPower());
        }

        toggle = MenuDraft.Shared.EnableUnarmedMainAttackAction;
        if (UI.Toggle(Gui.Localize(Gui.Localize("ModUi/&EnableUnarmedMainAttackAction")), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableUnarmedMainAttackAction = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.UseOfficialAdvantageDisadvantageRules;
        if (UI.Toggle(Gui.Localize("ModUi/&UseOfficialAdvantageDisadvantageRules"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.UseOfficialAdvantageDisadvantageRules = toggle;
            MenuDraft.Shared.UseOfficialFlankingRulesAlsoForRanged = false;
        }

        UI.Label();

        toggle = MenuDraft.Shared.BlindedConditionDontAllowAttackOfOpportunity;
        if (UI.Toggle(Gui.Localize("ModUi/&BlindedConditionDontAllowAttackOfOpportunity"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.BlindedConditionDontAllowAttackOfOpportunity = toggle;
        }

        toggle = MenuDraft.Shared.UseOfficialLightingObscurementAndVisionRules;
        if (UI.Toggle(Gui.Localize("ModUi/&UseOfficialObscurementRules"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.UseOfficialLightingObscurementAndVisionRules = toggle;
            MenuDraft.Shared.OfficialObscurementRulesInvisibleCreaturesCanBeTarget = toggle;
            MenuDraft.Shared.OfficialObscurementRulesCancelAdvDisPairs = toggle;
            MenuDraft.Shared.OfficialObscurementRulesHeavilyObscuredAsProjectileBlocker = false;
            MenuDraft.Shared.OfficialObscurementRulesMagicalDarknessAsProjectileBlocker = false;
            MenuDraft.Shared.EnableChanceToPerceiveCloseRange = false;
            MenuDraft.Shared.OfficialObscurementRulesTweakMonsters = toggle;
            MenuDraft.Run(() => LightingAndObscurementContext.SwitchOfficialObscurementRules());
        }

        if (MenuDraft.Shared.UseOfficialLightingObscurementAndVisionRules)
        {
            UI.Label(Gui.Localize("ModUi/&UseOfficialObscurementRulesHelp"));

            toggle = MenuDraft.Shared.OfficialObscurementRulesInvisibleCreaturesCanBeTarget;
            if (UI.Toggle(Gui.Localize("ModUi/&OfficialObscurementRulesInvisibleCreaturesCanBeTarget"), ref toggle,
                    UI.AutoWidth()))
            {
                MenuDraft.Shared.OfficialObscurementRulesInvisibleCreaturesCanBeTarget = toggle;
            }

            toggle = MenuDraft.Shared.OfficialObscurementRulesCancelAdvDisPairs;
            if (UI.Toggle(Gui.Localize("ModUi/&OfficialObscurementRulesCancelAdvDisPairs"), ref toggle,
                    UI.AutoWidth()))
            {
                MenuDraft.Shared.OfficialObscurementRulesCancelAdvDisPairs = toggle;
            }

            toggle = MenuDraft.Shared.OfficialObscurementRulesTweakMonsters;
            if (UI.Toggle(Gui.Localize("ModUi/&OfficialObscurementRulesTweakMonsters"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.OfficialObscurementRulesTweakMonsters = toggle;
                MenuDraft.Run(() => LightingAndObscurementContext.SwitchMonstersOnObscurementRules());
            }

            toggle = MenuDraft.Shared.EnableChanceToPerceiveCloseRange;
            if (UI.Toggle(Gui.Localize("ModUI/&EnableChanceToPerceiveCloseRange"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.EnableChanceToPerceiveCloseRange = toggle;
            }

            if (MenuDraft.Shared.OfficialObscurementRulesTweakMonsters)
            {
                UI.Label(Gui.Localize("ModUi/&OfficialObscurementRulesTweakMonstersHelp"));
            }
        }

        UI.Label();

        toggle = MenuDraft.Shared.StealthDoesNotBreakWithSubtle;
        if (UI.Toggle(Gui.Localize("ModUi/&StealthDoesNotBreakWithSubtle"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.StealthDoesNotBreakWithSubtle = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.StealthBreaksWhenAttackHits;
        if (UI.Toggle(Gui.Localize("ModUi/&StealthBreaksWhenAttackHits"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.StealthBreaksWhenAttackHits = toggle;
        }

        toggle = MenuDraft.Shared.StealthBreaksWhenAttackMisses;
        if (UI.Toggle(Gui.Localize("ModUi/&StealthBreaksWhenAttackMisses"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.StealthBreaksWhenAttackMisses = toggle;
        }

        toggle = MenuDraft.Shared.StealthBreaksWhenCastingVerbose;
        if (UI.Toggle(Gui.Localize("ModUi/&StealthBreaksWhenCastingVerbose"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.StealthBreaksWhenCastingVerbose = toggle;
        }

        toggle = MenuDraft.Shared.StealthBreaksWhenMoving;
        if (UI.Toggle(Gui.Localize("ModUi/&StealthBreaksWhenMoving"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.StealthBreaksWhenMoving = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.StealthRollForBreak;
        if (UI.Toggle(Gui.Localize("ModUi/&StealthRollForBreak"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.StealthRollForBreak = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.AccountForAllDiceOnSavageAttack;
        if (UI.Toggle(Gui.Localize("ModUi/&AccountForAllDiceOnSavageAttack"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AccountForAllDiceOnSavageAttack = toggle;
        }

        toggle = MenuDraft.Shared.AddDexModifierToEnemiesInitiativeRoll;
        if (UI.Toggle(Gui.Localize("ModUi/&AddDexModifierToEnemiesInitiativeRoll"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AddDexModifierToEnemiesInitiativeRoll = toggle;
            MenuDraft.Shared.EnemiesAlwaysRollInitiative = toggle;
        }

        if (MenuDraft.Shared.AddDexModifierToEnemiesInitiativeRoll)
        {
            toggle = MenuDraft.Shared.EnemiesAlwaysRollInitiative;
            if (UI.Toggle(Gui.Localize("ModUi/&EnemiesAlwaysRollInitiative"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.EnemiesAlwaysRollInitiative = toggle;
            }
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnablePullPushOnVerticalDirection;
        if (UI.Toggle(Gui.Localize("ModUi/&EnablePullPushOnVerticalDirection"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnablePullPushOnVerticalDirection = toggle;
            if (!toggle)
            {
                MenuDraft.Shared.ModifyGravitySlam = false;
                MenuDraft.Run(() => Tabletop2014Context.SwitchGravitySlam());
            }
        }

        // Only matters with vertical pushes on, so it is shown under that option while it is on. Read each time a
        // push is worked out (MotionContext), so it needs no restart and no switch function.
        if (MenuDraft.Shared.EnablePullPushOnVerticalDirection)
        {
            using (UI.HorizontalScope())
            {
                // indents the option under the one it belongs to
                UI.Space(20f);

                toggle = MenuDraft.Shared.PushSlidesAlongCeiling;
                if (UI.Toggle(Gui.Localize("ModUi/&PushSlidesAlongCeiling"), ref toggle, UI.AutoWidth()))
                {
                    MenuDraft.Shared.PushSlidesAlongCeiling = toggle;
                }
            }
        }

        toggle = MenuDraft.Shared.FullyControlConjurations;
        if (UI.Toggle(Gui.Localize("ModUi/&FullyControlConjurations"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.FullyControlConjurations = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchFullyControlConjurations());
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnableTeleportToRemoveRestrained;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableTeleportToRemoveRestrained"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableTeleportToRemoveRestrained = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.ColdResistanceAlsoGrantsImmunityToChilledCondition;
        if (UI.Toggle(Gui.Localize("ModUi/&ColdResistanceAlsoGrantsImmunityToChilledCondition"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.ColdResistanceAlsoGrantsImmunityToChilledCondition = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchColdResistanceAndImmunityAlsoGrantsWeatherImmunity());
        }

        toggle = MenuDraft.Shared.ColdImmunityAlsoGrantsImmunityToChilledAndFrozenCondition;
        if (UI.Toggle(Gui.Localize("ModUi/&ColdImmunityAlsoGrantsImmunityToChilledAndFrozenCondition"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.ColdImmunityAlsoGrantsImmunityToChilledAndFrozenCondition = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchColdResistanceAndImmunityAlsoGrantsWeatherImmunity());
        }

        UI.Label();

        toggle = MenuDraft.Shared.UseOfficialFoodRationsWeight;
        if (UI.Toggle(Gui.Localize("ModUi/&UseOfficialFoodRationsWeight"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.UseOfficialFoodRationsWeight = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchOfficialFoodRationsWeight());
        }

        toggle = MenuDraft.Shared.FixRingOfRegenerationHealRate;
        // ReSharper disable once InvertIf
        if (UI.Toggle(Gui.Localize("ModUi/&FixRingOfRegenerationHealRate"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.FixRingOfRegenerationHealRate = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchRingOfRegenerationHealRate());
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnableAlternateHuman;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableAlternateHuman"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableAlternateHuman = toggle;
            MenuDraft.Run(() => FeatsContext.SwitchFirstLevelTotalFeats());
        }

        toggle = MenuDraft.Shared.UseOfficialSmallRacesDisWithHeavyWeapons;
        if (UI.Toggle(Gui.Localize("ModUi/&UseOfficialSmallRacesDisWithHeavyWeapons"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.UseOfficialSmallRacesDisWithHeavyWeapons = toggle;
        }

        UI.Label();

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

        UI.Label();

        toggle = MenuDraft.Shared.AccountForAllDiceOnFollowUpStrike;
        if (UI.Toggle(Gui.Localize("ModUi/&AccountForAllDiceOnFollowUpStrike"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AccountForAllDiceOnFollowUpStrike = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.IllusionSpellsAutomaticallyFailAgainstTrueSightInRange;
        if (UI.Toggle(Gui.Localize("ModUi/&IllusionSpellsAutomaticallyFailAgainstTrueSightInRange"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.IllusionSpellsAutomaticallyFailAgainstTrueSightInRange = toggle;
        }

        toggle = MenuDraft.Shared.BestowCurseNoConcentrationRequiredForSlotLevel5OrAbove;
        if (UI.Toggle(Gui.Localize("ModUi/&BestowCurseNoConcentrationRequiredForSlotLevel5OrAbove"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.BestowCurseNoConcentrationRequiredForSlotLevel5OrAbove = toggle;
        }

        toggle = MenuDraft.Shared.RemoveRecurringEffectOnEntangle;
        if (UI.Toggle(Gui.Localize("ModUi/&RemoveRecurringEffectOnEntangle"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.RemoveRecurringEffectOnEntangle = toggle;
            MenuDraft.Run(() => SpellsContext.SwitchRecurringEffectOnEntangle());
        }

        toggle = MenuDraft.Shared.FixEldritchBlastRange;
        if (UI.Toggle(Gui.Localize("ModUi/&FixEldritchBlastRange"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.FixEldritchBlastRange = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchEldritchBlastRange());
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnableBardHealingBalladOnLongRest;
        // ReSharper disable once InvertIf
        if (UI.Toggle(Gui.Localize("ModUi/&EnableBardHealingBalladOnLongRest"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableBardHealingBalladOnLongRest = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchBardHealingBalladOnLongRest());
        }
    }
}
