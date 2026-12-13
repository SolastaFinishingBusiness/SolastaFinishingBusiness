using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace SolastaUnfinishedBusiness.Models;

public static class InputContext
{
    private const int ModCommandBaseline = 424200;

    internal static void Load()
    {
        // register commands by name
        const string Max = "Max";

        var inputManager = ServiceRepository.GetService<IInputService>() as InputManager;
        var commandByName = inputManager!.commandByName;

        commandByName.Remove(Max);
        commandByName.Remove("SelectCharacter5");
        commandByName.Remove("SelectCharacter6");

        foreach (InputCommandsExtra id in Enum.GetValues(typeof(InputCommandsExtra)))
        {
            commandByName.Add(id.ToString(), (InputCommands.Id)id);
        }

        commandByName.Add(Max, (InputCommands.Id)commandByName.Count);

        // register default commands
        inputManager.RegisterCommand((InputCommands.Id)InputCommandsExtra.ToggleHud, (int)KeyCode.H);
        inputManager.RegisterCommand((InputCommands.Id)InputCommandsExtra.CharacterExport, (int)KeyCode.X);
        inputManager.RegisterCommand((InputCommands.Id)InputCommandsExtra.DebugOverlay, (int)KeyCode.O);
        inputManager.RegisterCommand((InputCommands.Id)InputCommandsExtra.TeleportParty, -1);
        inputManager.RegisterCommand((InputCommands.Id)InputCommandsExtra.RejoinParty, -1);
        inputManager.RegisterCommand((InputCommands.Id)InputCommandsExtra.SpawnEncounter, -1);
        inputManager.RegisterCommand((InputCommands.Id)InputCommandsExtra.VttCamera, (int)KeyCode.Backspace);
        inputManager.RegisterCommand((InputCommands.Id)InputCommandsExtra.FormationSet1, -1);
        inputManager.RegisterCommand((InputCommands.Id)InputCommandsExtra.FormationSet2, -1);
        inputManager.RegisterCommand((InputCommands.Id)InputCommandsExtra.FormationSet3, -1);
        inputManager.RegisterCommand((InputCommands.Id)InputCommandsExtra.FormationSet4, -1);
        inputManager.RegisterCommand((InputCommands.Id)InputCommandsExtra.FormationSet5, -1);
        inputManager.RegisterCommand((InputCommands.Id)InputCommandsExtra.FormationSet5, -1);
        inputManager.RegisterCommand((InputCommands.Id)InputCommandsExtra.SelectCharacter5, -1);
        inputManager.RegisterCommand((InputCommands.Id)InputCommandsExtra.SelectCharacter6, -1);
        inputManager.RegisterCommand((InputCommands.Id)InputCommandsExtra.Hide, -1);
        inputManager.RegisterCommand((InputCommands.Id)InputCommandsExtra.ToggleAreaEffects, (int)KeyCode.G);

        RegisterVanillaCommand(InputCommands.Id.EditorRotate);
        RegisterVanillaCommand(InputCommands.Id.EditorKnudgeEast);
        RegisterVanillaCommand(InputCommands.Id.EditorKnudgeNorth);
        RegisterVanillaCommand(InputCommands.Id.EditorKnudgeSouth);
        RegisterVanillaCommand(InputCommands.Id.EditorKnudgeWest);
    }

    private static void RegisterVanillaCommand(InputCommands.Id id)
    {
        var inputManager = ServiceRepository.GetService<IInputService>() as InputManager;
        var property = typeof(SettingsContext.IInputModSettingsService).GetProperty(id.ToString());

        if (property == null)
        {
            return;
        }

        var value = (string)Convert.ChangeType(property.GetValue(SettingsContext.InputModManagerInstance, null),
            typeof(string));

        if (!string.IsNullOrEmpty(value))
        {
            return;
        }

        var commandMapping = inputManager!.commandsMap[(int)id];

        property.SetValue(SettingsContext.InputModManagerInstance, commandMapping.DumpToString(), null);
    }

    // properly registers extended commands to use the InputModManager instance instead of the vanilla one
    internal static void RegisterCommand(
        InputManager __instance, InputCommands.Id command,
        int primaryKeyCode, int primaryModifier1 = -1, int primaryModifier2 = -1,
        int secondaryKeyCode = -1, int secondaryModifier1 = -1, int secondaryModifier2 = -1)
    {
        var input = string.Empty;
        var commandMapping = new InputCommands.CommandMapping();
        var isExtendedCommand = (int)command > ModCommandBaseline;
        var property = isExtendedCommand
            ? typeof(SettingsContext.IInputModSettingsService).GetProperty(((InputCommandsExtra)command)
                .ToString())
            : typeof(IInputSettingsService).GetProperty(command.ToString());
        object finalInstance = isExtendedCommand ? SettingsContext.InputModManagerInstance : __instance;

        if (property != null)
        {
            input = (string)Convert.ChangeType(property.GetValue(finalInstance, null), typeof(string));
        }

        if (string.IsNullOrEmpty(input))
        {
            commandMapping.PrimaryKeyCode = primaryKeyCode;
            commandMapping.PrimaryModifier1 = primaryModifier1;
            commandMapping.PrimaryModifier2 = primaryModifier2;
            commandMapping.SecondaryKeyCode = secondaryKeyCode;
            commandMapping.SecondaryModifier1 = secondaryModifier1;
            commandMapping.SecondaryModifier2 = secondaryModifier2;
            property?.SetValue(finalInstance, commandMapping.DumpToString(), null);
        }
        else
        {
            commandMapping.ReadFromString(input);
        }

        __instance.commandsMap[(int)command] = commandMapping;
    }

    internal static void HandleInput(GameLocationBaseScreen gameLocationBaseScreen, InputCommands.Id command)
    {
        var isSinglePlayer = !Global.IsMultiplayer;

        // ReSharper disable once SwitchStatementHandlesSomeKnownEnumValuesWithDefault
        switch ((InputCommandsExtra)command)
        {
            case InputCommandsExtra.CharacterExport:
                CharacterExportContext.ExportInspectedCharacter();
                return;
            case InputCommandsExtra.ToggleHud:
                CampaignsContext.GameHud.ShowAll(gameLocationBaseScreen);
                return;
            case InputCommandsExtra.DebugOverlay:
                ServiceRepository.GetService<IDebugOverlayService>()?.ToggleActivation();
                return;
            case InputCommandsExtra.TeleportParty:
                CampaignsContext.Teleporter.ConfirmTeleportParty(CampaignsContext.Teleporter.GetEncounterPosition);
                return;
            case InputCommandsExtra.RejoinParty:
                CampaignsContext.Teleporter.ConfirmTeleportParty(CampaignsContext.Teleporter.GetLeaderPosition);
                return;
            case InputCommandsExtra.VttCamera:
                CampaignsContext.ToggleVttCamera();
                return;
            case InputCommandsExtra.SpawnEncounter
                when EncountersContext.EncounterCharacters.Count > 0:
                EncountersContext.ConfirmStageEncounter();
                return;
            case InputCommandsExtra.FormationSet1 when isSinglePlayer:
                CampaignsContext.SetFormationGrid(0);
                return;
            case InputCommandsExtra.FormationSet2 when isSinglePlayer:
                CampaignsContext.SetFormationGrid(1);
                return;
            case InputCommandsExtra.FormationSet3 when isSinglePlayer:
                CampaignsContext.SetFormationGrid(2);
                return;
            case InputCommandsExtra.FormationSet4 when isSinglePlayer:
                CampaignsContext.SetFormationGrid(3);
                return;
            case InputCommandsExtra.FormationSet5 when isSinglePlayer:
                CampaignsContext.SetFormationGrid(4);
                return;
            case InputCommandsExtra.Hide:
                var actionService = ServiceRepository.GetService<IGameLocationActionService>();

                foreach (var selectedCharacter in ServiceRepository
                             .GetService<IGameLocationSelectionService>().SelectedCharacters)
                {
                    if (Gui.Battle == null)
                    {
                        var actionParams = new CharacterActionParams(selectedCharacter, ActionDefinitions.Id.HideMain);

                        actionService.ExecuteAction(actionParams, null, false);
                    }
                    else if (selectedCharacter.Stealthy)
                    {
                        var actionParams = new CharacterActionParams(selectedCharacter, ActionDefinitions.Id.Unhide);

                        actionService.ExecuteAction(actionParams, null, false);
                    }
                    else if (selectedCharacter.GetActionStatus(ActionDefinitions.Id.HideBonus,
                                 ActionDefinitions.ActionScope.Battle) == ActionDefinitions.ActionStatus.Available)
                    {
                        var actionParams =
                            new CharacterActionParams(selectedCharacter, ActionDefinitions.Id.HideBonus);

                        actionService.ExecuteAction(actionParams, null, false);
                    }
                    else if (selectedCharacter.GetActionStatus(ActionDefinitions.Id.HideMain,
                                 ActionDefinitions.ActionScope.Battle) == ActionDefinitions.ActionStatus.Available)
                    {
                        var actionParams =
                            new CharacterActionParams(selectedCharacter, ActionDefinitions.Id.HideMain);

                        actionService.ExecuteAction(actionParams, null, false);
                    }
                }

                break;
            default:
                return;
        }
    }

    /// <summary>
    ///     The area display hotkey (ToggleAreaEffects), handled before the game's own input: one press moves the
    ///     lasting area display one step, as a click on the HUD's area toggle does. True when the press was used, so
    ///     the caller stops the game from also acting on the key. A press is used only with the area panels setting
    ///     on, no scripted sequence (a cutscene or a dialogue) playing, and nothing open that takes the player's
    ///     input away from the map (<see cref="AreaToggleBlocker" />). It reaches this method through the gameplay
    ///     screen's input handler (GameLocationBaseScreenPatcher), which the game calls only after every screen
    ///     sorted above it has declined the key (GuiManager.OnCommandJustActivated walks its visible screens from
    ///     the top down), and most dialogs decline keys they don't use, so the dialog check is made here.
    /// </summary>
    internal static bool HandleAreaToggle(GameLocationBaseScreen screen, InputCommands.Id command)
    {
        if ((InputCommandsExtra)command != InputCommandsExtra.ToggleAreaEffects ||
            !Main.Settings.ShowLastingAreaNotice ||
            ServiceRepository.GetService<INarrativeDirectionService>()?.CurrentSequence != null)
        {
            return false;
        }

        var blocker = AreaToggleBlocker(screen);

        if (blocker != null)
        {
            // Not used: the key goes on to the game as usual, and the log names what stopped it.
            Main.Info($"Area display hotkey ignored while {blocker} is open.");

            return false;
        }

        LastingAreaFilter.CycleMode();

        return true;
    }

    // Screens that sit over the map without taking input from it: tooltips, cursor captions, notifications, the
    // party status popups (GamePartyStatusScreen, shown on entering a location), the markers of things off screen
    // (GameGeoPositioningScreen, shown in exploration and battle), the location name banners and the debug console.
    // Every other visible screen is a dialog, a selection panel or a full screen (inventory, map, journal, merchant)
    // during which the hotkey does nothing.
    private static readonly HashSet<Type> AreaToggleOverlayScreens =
    [
        typeof(TooltipScreen), typeof(GamepadTooltipScreen), typeof(CursorCaptionScreen), typeof(AllyCursorScreen),
        typeof(GamepadCursorScreen), typeof(NotificationScreen), typeof(GuiConsoleScreen),
        typeof(GamePartyStatusScreen), typeof(GameGeoPositioningScreen)
    ];

    /// <summary>
    ///     The name of what keeps the area display hotkey from acting, or null when nothing does: a focused text
    ///     field (typing a V must stay a letter), or a visible screen other than the gameplay screen itself and the
    ///     overlays above. Every visible screen counts, including one still fading in or out: the game's own key
    ///     dispatch list (GuiManager.sortedScreens) leaves those out unless they take keys while animating, so a
    ///     dialog that is just opening would not stop the hotkey there.
    /// </summary>
    private static string AreaToggleBlocker(GameLocationBaseScreen screen)
    {
        var selected = EventSystem.current ? EventSystem.current.currentSelectedGameObject : null;

        if (selected &&
            ((selected.TryGetComponent<TMP_InputField>(out var tmpField) && tmpField.isFocused) ||
             (selected.TryGetComponent<InputField>(out var field) && field.isFocused)))
        {
            return "a text field";
        }

        if (ServiceRepository.GetService<IGuiService>() is not GuiManager gui)
        {
            return null;
        }

        foreach (var other in gui.screensByType.Values)
        {
            if (!other || !other.Visible || other == screen || other is LabelScreen ||
                AreaToggleOverlayScreens.Contains(other.GetType()))
            {
                continue;
            }

            return other.GetType().Name;
        }

        return null;
    }

    /// <summary>
    ///     The key bound to the area display hotkey, written as the game writes keys (CommandMapping.PrettyPrint:
    ///     modifiers and key joined by "+", e.g. "G"): the main binding, or the secondary one when only that is set
    ///     (PrettyPrint gives "" for an unset binding, a key code of -1); empty when neither is set or there is no
    ///     input service yet. Read from the live command table, so a rebinding shows at once.
    /// </summary>
    internal static string AreaToggleKey()
    {
        var mapping = ServiceRepository.GetService<IInputService>()
            ?.GetCommandMapping((InputCommands.Id)InputCommandsExtra.ToggleAreaEffects);

        if (mapping == null)
        {
            return string.Empty;
        }

        // The HUD toggle asks every frame; the text is made again only when either binding changed, so unchanged
        // bindings allocate nothing.
        var binding = (mapping.PrimaryKeyCode, mapping.PrimaryModifier1, mapping.PrimaryModifier2,
            mapping.SecondaryKeyCode, mapping.SecondaryModifier1, mapping.SecondaryModifier2);

        if (_areaToggleKeyText == null || binding != _areaToggleBinding)
        {
            _areaToggleBinding = binding;
            _areaToggleKeyText = mapping.PrimaryKeyCode != -1
                ? mapping.PrettyPrint(true) ?? string.Empty
                : mapping.PrettyPrint(false) ?? string.Empty;
        }

        return _areaToggleKeyText;
    }

    private static (int, int, int, int, int, int) _areaToggleBinding;
    private static string _areaToggleKeyText;

    internal static string GetCommandName(InputCommands.Id command)
    {
        return (int)command > ModCommandBaseline
            ? ((InputCommandsExtra)command).ToString()
            : command.ToString();
    }

    internal enum InputCommandsExtra
    {
        CharacterExport = ModCommandBaseline + 1,
        DebugOverlay,
        RejoinParty,
        SpawnEncounter,
        TeleportParty,
        ToggleHud,
        VttCamera,
        FormationSet1 = ModCommandBaseline + 11,
        FormationSet2,
        FormationSet3,
        FormationSet4,
        FormationSet5,
        SelectCharacter5,
        SelectCharacter6,
        Hide,

        // appended: a command's number is its identity in the game's command table and in the saved key bindings
        ToggleAreaEffects
    }
}
