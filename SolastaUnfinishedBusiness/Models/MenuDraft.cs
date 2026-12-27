using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace SolastaUnfinishedBusiness.Models;

// The settings objects the mod menu reads and writes.
//
// The host of an online room and a player outside one each edit a draft that takes effect at the next Save, so the menu
// must neither write the settings gameplay reads nor run what a setting changes in the game's definitions. The two
// drafts are separate objects (MultiplayerSessionContext), so unsaved offline edits never reach a room. A computer that
// plays with a host's settings has no draft: the menu shows the active settings, read-only.
//
// The Switch methods of the model contexts stay the ones that act on the active settings: they are called when a saved
// draft is applied, while a host may already be editing the next one. So the choice between the draft and an immediate
// change is made here, by the menu, and never inside those methods.
internal static class MenuDraft
{
    private static HashSet<string> _localNames;

    // The gameplay settings the menu shows and edits: the offline or the host's draft, and the active settings on a
    // computer without one. Reading it starts the draft, so code that isn't part of the menu must not use it.
    internal static Settings Shared => MultiplayerSessionContext.EditingOfflineSettings
        ? MultiplayerSessionContext.OfflineDraft
        : MultiplayerSessionContext.MenuSettings;

    // This computer's own display choices, such as which sections are open. They are never part of a room's settings
    // and apply at once, whether or not the gameplay settings are a draft.
    internal static Settings Local => MultiplayerSessionContext.SettingsToSave;

    // True while the menu's changes wait for Save
    internal static bool IsPending =>
        MultiplayerSessionContext.EditingOfflineSettings || MultiplayerSessionContext.EditingHostSettings;

    internal static bool IsLocal(string settingName)
    {
        _localNames ??= [.. MultiplayerSessionContext.LocalOnlySettings];

        return _localNames.Contains(settingName);
    }

    // The object that holds a setting known only by its name (presets and the menu search go through reflection)
    internal static Settings For(string settingName)
    {
        return IsLocal(settingName) ? Local : Shared;
    }

    // Runs what a changed setting does to the game, unless the change waits for Save. Applying the saved draft then does
    // it, in a room on every computer.
    internal static void Run(Action effect)
    {
        if (!IsPending)
        {
            effect();
        }
    }

    // The mod manager's Save button: writes the draft to the settings file and puts it in force
    internal static void Save()
    {
        if (MultiplayerSessionContext.EditingHostSettings)
        {
            MultiplayerSessionContext.SaveHostDraft();
        }
        else
        {
            MultiplayerSessionContext.SaveOfflineDraft(RefreshAfterOfflineSave);
        }
    }

    // What an offline Save changes beyond the rules a room shares. It runs once the saved settings are active and the
    // definitions follow them. A room's ordered command must not do any of this, as each computer has another hero
    // selected and its own default party. Each step is guarded, so one that fails doesn't keep the others from running.
    private static void RefreshAfterOfflineSave(Settings before, Settings after)
    {
        if (before.OverridePartySize != after.OverridePartySize)
        {
            MultiplayerContext.Guarded("trimming the default party", () =>
            {
                var heroes = Local.DefaultPartyHeroes;

                while (heroes.Count > after.OverridePartySize)
                {
                    heroes.RemoveAt(heroes.Count - 1);
                }
            });
        }

        MultiplayerContext.Guarded("applying the saved formation",
            () => CampaignsContext.ApplyFormationChange(before, after));

        // lists the running game's heroes for the menu's table and keeps the choices already made for them
        if (!before.EnableHeroesControlledByComputer && after.EnableHeroesControlledByComputer)
        {
            MultiplayerContext.Guarded("listing the heroes the computer can control",
                PlayerControllerContext.RefreshGuiState);
        }

        // these options change features, powers or actions the selected hero already has
        if (before.AddPaladinSmiteToggle != after.AddPaladinSmiteToggle ||
            before.EnableSmiteSpells2024 != after.EnableSmiteSpells2024 ||
            before.EnableBg3AbjurationArcaneWard != after.EnableBg3AbjurationArcaneWard ||
            before.EnablePullPushOnVerticalDirection != after.EnablePullPushOnVerticalDirection ||
            before.ModifyGravitySlam != after.ModifyGravitySlam)
        {
            MultiplayerContext.Guarded("refreshing the selected hero", Global.RefreshControlledCharacter);
        }
    }

    #region Selections

    // Adds a name to a settings list, or takes it out, keeping it there once
    internal static void SetSelected(List<string> selected, string name, bool active)
    {
        if (!active)
        {
            selected.Remove(name);
        }
        else if (!selected.Contains(name))
        {
            selected.Add(name);
        }
    }

    // The Switch methods change the active list and the definitions together. A pending change is only the name in the
    // draft's list; the same definitions are accepted as by the Switch method.
    private static void Switch<T>(T definition, bool active, HashSet<T> registered, List<string> selected,
        Action<T, bool> apply) where T : BaseDefinition
    {
        if (!IsPending)
        {
            apply(definition, active);
        }
        else if (registered.Contains(definition))
        {
            SetSelected(selected, definition.Name, active);
        }
    }

    internal static void SwitchBackground(CharacterBackgroundDefinition background, bool active)
    {
        Switch(background, active, BackgroundsContext.Backgrounds, Shared.BackgroundEnabled,
            BackgroundsContext.Switch);
    }

    internal static void SwitchRace(CharacterRaceDefinition race, bool active)
    {
        Switch(race, active, RacesContext.Races, Shared.RaceEnabled, RacesContext.Switch);
    }

    internal static void SwitchSubrace(CharacterRaceDefinition subrace, bool active)
    {
        Switch(subrace, active, RacesContext.Subraces, Shared.SubraceEnabled, RacesContext.SwitchSubrace);
    }

    internal static void SwitchFeat(FeatDefinition feat, bool active)
    {
        Switch(feat, active, FeatsContext.Feats, Shared.FeatEnabled, FeatsContext.SwitchFeat);
    }

    internal static void SwitchFeatGroup(FeatDefinition featGroup, bool active)
    {
        Switch(featGroup, active, FeatsContext.FeatGroups, Shared.FeatGroupEnabled, FeatsContext.SwitchFeatGroup);
    }

    internal static void SwitchFightingStyle(FightingStyleDefinition fightingStyle, bool active)
    {
        Switch(fightingStyle, active, FightingStyleContext.FightingStyles, Shared.FightingStyleEnabled,
            FightingStyleContext.Switch);
    }

    internal static void SwitchInvocation(InvocationDefinition invocation, bool active)
    {
        Switch(invocation, active, InvocationsContext.Invocations, Shared.InvocationEnabled,
            InvocationsContext.SwitchInvocation);
    }

    internal static void SwitchMetamagic(MetamagicOptionDefinition metamagic, bool active)
    {
        Switch(metamagic, active, MetamagicContext.Metamagic, Shared.MetamagicEnabled,
            MetamagicContext.SwitchMetamagic);
    }

    #endregion

    #region Settings files

    // Puts the settings of a loaded file into the draft, whose object stays the same. Outside a room the file's display
    // choices apply at once; a host keeps this computer's own.
    internal static void Import(Settings loaded)
    {
        CopyProperties(loaded, Shared, name => !IsLocal(name));

        if (MultiplayerSessionContext.EditingOfflineSettings)
        {
            CopyProperties(loaded, Local, IsLocal);
        }
    }

    // The settings to write to a file the player exports: what the menu shows, unsaved changes included. A draft takes
    // this computer's own display choices first, as those aren't kept up to date in it.
    internal static Settings ForExport()
    {
        var shared = Shared;

        if (IsPending)
        {
            CopyProperties(Local, shared, IsLocal);
        }

        return shared;
    }

    private static void CopyProperties(Settings source, Settings target, Func<string, bool> include)
    {
        foreach (var property in typeof(Settings).GetProperties(BindingFlags.Instance | BindingFlags.Public)
                     .Where(x => x.CanRead && include(x.Name)))
        {
            var value = property.GetValue(source);

            if (property.CanWrite)
            {
                property.SetValue(target, value);
            }
            // the lists without a setter keep their object, so their contents are copied
            else if (value is IList items && property.GetValue(target) is IList list && !ReferenceEquals(items, list))
            {
                list.Clear();

                foreach (var item in items)
                {
                    list.Add(item);
                }
            }
        }
    }

    #endregion
}
