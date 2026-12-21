using UnityEngine.UI;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     Explains the two buttons of the game's message window. The game's prefab already has a tooltip on each button's
///     background, which it leaves empty. The window is shared by every message, so the patch of MessageModal.Show
///     empties them before each one, and only the message that sets hints has them.
/// </summary>
internal static class MessageButtonHints
{
    // A controller presses these buttons directly, without a pointer or a selection that could show a tooltip, so with
    // one active the hint is added to the message itself.
    internal static string AddForController(string content, string caption, string hint)
    {
        return Gui.GamepadActive && !string.IsNullOrEmpty(hint)
            ? $"{content}\n\n{Gui.Localize(caption)} – {Gui.Localize(hint)}"
            : content;
    }

    // Call right after showing the message. A message that can't be replaced stays open and the new one is dropped, so
    // the window's text is compared first; the hints would otherwise land on that other message.
    internal static void Set(string content, string validateHint, string cancelHint)
    {
        var modal = Gui.GuiService.GetScreen<MessageModal>();

        if (!modal || modal.contentLabel.Text != content)
        {
            return;
        }

        SetTooltip(modal.validateButton, validateHint);
        SetTooltip(modal.cancelButton, cancelHint);
    }

    internal static void Clear(MessageModal modal)
    {
        SetTooltip(modal.validateButton, string.Empty);
        SetTooltip(modal.cancelButton, string.Empty);
    }

    private static void SetTooltip(Button button, string hint)
    {
        var content = string.IsNullOrEmpty(hint) ? string.Empty : Gui.Localize(hint);

        // the graphic the pointer hits; the button's other background has an unused tooltip with a text of its own
        if (button.transform.Find("Background") is { } background &&
            background.TryGetComponent<GuiTooltip>(out var tooltip))
        {
            tooltip.Content = content;
            // below the button: the prefab's placement, to its right, covers the other button
            tooltip.AnchorMode = TooltipDefinitions.AnchorMode.BOTTOM_CENTER;
        }
    }
}
