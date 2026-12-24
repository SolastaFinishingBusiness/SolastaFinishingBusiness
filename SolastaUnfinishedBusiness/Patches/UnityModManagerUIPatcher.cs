using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Threading.Tasks;
using HarmonyLib;
using JetBrains.Annotations;
using UnityModManagerNet;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class UnityModManagerUIPatcher
{
    [HarmonyPatch(typeof(UnityModManager.UI), nameof(UnityModManager.UI.ToggleWindow), typeof(bool))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ToggleWindow_Patch
    {
        //PATCH: prevents game from receiving input if Mod UI is open
        [UsedImplicitly]
        // ReSharper disable once AsyncVoidMethod
        public static async void Postfix(bool open)
        {
            await ModManagerUI.Set(open);
        }
    }

    // The method that draws the manager's window saves every mod's settings when its Save button is clicked, through the
    // same UnityModManager.SaveSettingsAndParams that runs when the game exits, so a mod's save handler can't tell the
    // two apart. The call in the window goes through SaveFromButton instead, which marks it while it runs.
    [HarmonyPatch(typeof(UnityModManager.UI), "WindowFunction", typeof(int))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class WindowFunction_Patch
    {
        // true only while the settings are being saved because the Save button was clicked
        internal static bool IsSaveButton { get; private set; }

        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var save = AccessTools.Method(typeof(UnityModManager), nameof(UnityModManager.SaveSettingsAndParams));
            var calls = code.Where(x => save != null && x.Calls(save)).ToList();

            // With another number of calls it isn't known which one is the button. The window is then left as it is, so
            // an online host's draft is never sent, rather than sent by something other than the Save button.
            if (calls.Count != 1)
            {
                Main.Error($"The mod manager's Save button wasn't found ({calls.Count} calls): " +
                           "settings changed while hosting a multiplayer game can't be saved.");

                return code;
            }

            // only the operand changes, so the labels of jumps to this call stay valid
            calls[0].operand = AccessTools.Method(typeof(WindowFunction_Patch), nameof(SaveFromButton));

            return code;
        }

        [UsedImplicitly]
        public static void SaveFromButton()
        {
            IsSaveButton = true;

            try
            {
                UnityModManager.SaveSettingsAndParams();
            }
            finally
            {
                IsSaveButton = false;
            }
        }
    }

    public static class ModManagerUI
    {
        public static bool IsOpen { get; private set; }

        public static async Task Set(bool open)
        {
            if (open)
            {
                IsOpen = true;
            }
            else
            {
                // wait 100ms to allow UI to close before setting IsOpen to false
                await Task.Delay(100);

                // but use actual state of UI in case someone quickly opens it again
                IsOpen = UnityModManager.UI.Instance.Opened;
            }

            //PATCH: the plain arrow while the Mod UI is open, and the game's own cursor again once it closes
            if (ServiceRepository.GetService<ICursorService>() is not CursorManager cursorManager)
            {
                return;
            }

            if (IsOpen)
            {
                CursorManagerPatcher.ShowPlainArrow(cursorManager);
            }
            else
            {
                CursorManagerPatcher.RestoreGameCursor(cursorManager);
            }
        }
    }
}
