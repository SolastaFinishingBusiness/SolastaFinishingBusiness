using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace SolastaUnfinishedBusiness.Models;

// The settings objects the mod menu reads and writes.
//
// The host of an online room edits a draft that takes effect for everyone at its next Save, so while hosting the menu
// must neither write the settings gameplay reads nor run what a setting changes in the game's definitions. Everywhere
// else the draft is the active settings, and each change takes effect as soon as it is made.
//
// The Switch methods of the model contexts stay the ones that act on the active settings: they are called by the
// ordered command that applies a saved draft, while the host may already be editing the next one. So the choice between
// the draft and an immediate change is made here, by the menu, and never inside those methods.
internal static class MenuDraft
{
    private static HashSet<string> _localNames;

    // The settings every player of a room shares: the draft for a host, the active settings otherwise
    internal static Settings Shared => MultiplayerSessionContext.MenuSettings;

    // This computer's own display choices, such as which sections are open. They are never part of a room's settings
    // and apply at once, for a host and a client too.
    internal static Settings Local => MultiplayerSessionContext.SettingsToSave;

    // True while the menu's changes wait for the host's Save
    internal static bool IsPending => MultiplayerSessionContext.EditingHostSettings;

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

    // Runs what a changed setting does to the game, unless the change waits for the host's Save. The ordered command
    // then does it on every computer.
    internal static void Run(Action effect)
    {
        if (!IsPending)
        {
            effect();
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

    // Puts the settings of a loaded file into the host's draft. The draft object stays the same, and this computer's
    // own display choices are left as they are.
    internal static void Import(Settings loaded)
    {
        CopyProperties(loaded, Shared, name => !IsLocal(name));
    }

    // The settings to write to a file the player exports: what the menu shows, which for a host is the draft with this
    // computer's own display choices, as those aren't kept up to date in it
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
