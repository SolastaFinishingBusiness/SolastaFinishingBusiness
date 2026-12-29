using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Models;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace SolastaUnfinishedBusiness.CustomUI;

// The Update Hero window, opened from the rest screen's Update Hero button (HeroUpdateContext): the choices a class
// correction asks for one hero, and Confirm and Cancel.
//
// Each row cycles through its options with two arrow buttons; a row with nothing chosen yet shows that and starts on
// the first option. Confirm checks the answer as the command will (HeroUpdateContext.WindowAnswer: the shared
// checks, then the corrector's own rules), sends it as one ordered command and waits for its result here: the window
// then can't be closed, and the rest screen behind takes no clicks and doesn't close (RestModal.OnCloseCb). An applied
// answer closes the window and the rest screen is rebuilt by the command itself; a refused one says so; one with no
// result in time says the result isn't known and closes, and the rebuilt rest screen shows the hero as it is. Cancel
// only closes, changing nothing.
//
// Built like DungeonMakerCommandsPopup, from the same pieces: the game has no window of rows of choices outside a
// level-up, so this is a panel of the mod's own in the tooltip's look over the rest screen.
internal static class HeroUpdateModal
{
    private const string PanelName = "FbHeroUpdate";
    private const float Width = 780f;
    private const float Padding = 24f;
    private const float TitleHeight = 40f;
    private const float RowTitleHeight = 28f;
    private const float SelectorHeight = 40f;
    private const float RowGap = 16f;
    private const float ArrowWidth = 48f;
    private const float ButtonsHeight = 56f;
    private const float ButtonWidth = 200f;
    private const float ButtonGap = 24f;
    private const string TitleColor = "#F0DAA0";
    private const string NoteColor = "#E0B070";
    private const string ErrorColor = "#FF8060";

    // over the rest screen and its tooltips
    private const int Order = DungeonMakerNameHints.HintOrder - 100;

    private static GameObject _dim;
    private static RectTransform _window;
    private static TextMeshProUGUI _textStyle;
    private static Color _textColor = Color.white;

    private static RulesetCharacterHero _hero;
    private static IHeroCorrector _corrector;

    // the correctors due, and their revisions, when the window opened: its answer is for exactly these
    private static Dictionary<string, int> _revisions;
    private static readonly List<HeroUpdateRow> Rows = [];
    private static readonly List<TextMeshProUGUI> ValueLabels = [];
    private static TextMeshProUGUI _status;
    private static Button _confirm;
    private static Button _cancel;
    private static bool _waiting;

    internal static bool IsOpen => _dim && _dim.activeSelf;

    internal static void Open(RulesetCharacterHero hero, IHeroCorrector corrector)
    {
        var modal = Gui.GuiService.GetScreen<RestModal>();
        var nearest = modal ? modal.GetComponentInParent<Canvas>() : null;
        var canvas = nearest ? nearest.rootCanvas : null;

        if (!canvas)
        {
            return;
        }

        Close();

        _hero = hero;
        _corrector = corrector;
        _revisions = HeroUpdateContext.DueRevisions(hero);
        Rows.Clear();
        Rows.AddRange(corrector.Rows(hero));

        if (Rows.Count == 0)
        {
            return;
        }

        Build(canvas.transform, modal);
        _dim.SetActive(true);
        _dim.transform.SetAsLastSibling();
    }

    // Takes the window down and forgets its hero. A send still waiting reports to no window.
    internal static void Close()
    {
        if (_dim)
        {
            Object.Destroy(_dim);
        }

        _dim = null;
        _hero = null;
        _corrector = null;
        _revisions = null;
        _waiting = false;
        Rows.Clear();
        ValueLabels.Clear();
    }

    // A failed correction froze this hero (HeroUpdateOutcomes): its window closes, whatever it was doing
    internal static void DropFor(RulesetCharacterHero hero)
    {
        if (IsOpen && _hero == hero)
        {
            Close();
        }
    }

    // RestModal.OnCloseCb (Escape or the rest screen's Close): with the window open the rest screen stays; Escape
    // closes the window instead, unless it waits for its answer. Returns false when the rest screen must not close.
    internal static bool LetRestScreenClose()
    {
        if (!IsOpen)
        {
            return true;
        }

        if (!_waiting)
        {
            Close();
        }

        return false;
    }

    #region Building

    private static void Build(Transform canvas, RestModal modal)
    {
        // the dimmed layer over the whole screen takes the clicks, so the rest screen behind isn't worked by mistake
        var dim = DungeonMakerNameHints.NewPanel(canvas, PanelName, Order, true);

        _dim = dim.gameObject;
        dim.anchorMin = Vector2.zero;
        dim.anchorMax = Vector2.one;
        dim.offsetMin = dim.offsetMax = Vector2.zero;
        _dim.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.55f);

        var windowObject = new GameObject("Window", typeof(RectTransform), typeof(Image));

        _window = windowObject.GetComponent<RectTransform>();
        _window.SetParent(dim, false);
        _window.anchorMin = _window.anchorMax = _window.pivot = new Vector2(0.5f, 0.5f);
        windowObject.GetComponent<Image>().color = new Color(0.06f, 0.06f, 0.08f, 0.98f);

        // a label only to take the tooltip's font and colour from, never shown
        _textStyle = DungeonMakerNameHints.NewLabel(_window, null);
        _textColor = DungeonMakerNameHints.StyleLikeTooltip(_window, _textStyle) ?? Color.white;
        _textStyle.gameObject.SetActive(false);

        var textWidth = Width - (2 * Padding);
        var y = -Padding;

        var title = NewText(Gui.Localize("RestActivity/&RestActivityHeroUpdateTitle"), 1.3f, TitleColor);

        title.alignment = TextAlignmentOptions.Midline;
        Place(title.rectTransform, y, TitleHeight, textWidth);
        y -= TitleHeight + 8f;

        var intro = NewText(Gui.Format("ModUi/&HeroUpdateIntro", _hero.Name), 1f, null);

        y -= PlaceWrapped(intro, y, textWidth) + RowGap;

        for (var i = 0; i < Rows.Count; i++)
        {
            var row = Rows[i];
            var rowTitle = NewText($"<b>{row.Title}</b>", 1.05f, null);

            Place(rowTitle.rectTransform, y, RowTitleHeight, textWidth);
            y -= RowTitleHeight;

            if (!string.IsNullOrEmpty(row.Note))
            {
                var note = NewText(row.Note, 0.9f, NoteColor);

                y -= PlaceWrapped(note, y, textWidth) + 4f;
            }

            ValueLabels.Add(BuildSelector(i, y, textWidth));
            y -= SelectorHeight + RowGap;
        }

        _status = NewText(string.Empty, 0.95f, ErrorColor);
        _status.alignment = TextAlignmentOptions.Midline;
        Place(_status.rectTransform, y, RowTitleHeight, textWidth);
        y -= RowTitleHeight + 8f;

        // Confirm a copy of the rest screen's own Close button, Cancel another, or plain boxes without it
        var look = DungeonMakerCommandsPopup.FindButton(modal, "OnCloseCb");

        _confirm = MakeButton(look, "Confirm", Gui.Localize("ModUi/&HeroUpdateConfirm"), OnConfirm);
        _cancel = MakeButton(look, "Cancel", Gui.Localize("ModUi/&HeroUpdateCancel"), () =>
        {
            if (!_waiting)
            {
                Close();
            }
        });

        var left = -((2 * ButtonWidth) + ButtonGap) / 2f;

        PlaceButton((RectTransform)_confirm.transform, left);
        PlaceButton((RectTransform)_cancel.transform, left + ButtonWidth + ButtonGap);

        var height = -y + ButtonsHeight + Padding;

        _window.sizeDelta = new Vector2(Width, height);

        // blocks the tooltips of the rest screen items under the window
        DungeonMakerNameHints.PutOnGuiLayer(_dim);
    }

    // a row's choice: [<] value [>], the value in a dark box between the arrows
    private static TextMeshProUGUI BuildSelector(int index, float y, float width)
    {
        var box = new GameObject("Value", typeof(RectTransform), typeof(Image));
        var boxRect = box.GetComponent<RectTransform>();

        boxRect.SetParent(_window, false);
        box.GetComponent<Image>().color = new Color(0.14f, 0.14f, 0.17f, 1f);
        Place(boxRect, y, SelectorHeight, width - (2 * (ArrowWidth + 8f)), ArrowWidth + 8f);

        var value = NewText(string.Empty, 1f, null, boxRect);

        value.alignment = TextAlignmentOptions.Midline;
        value.enableWordWrapping = false;
        value.overflowMode = TextOverflowModes.Ellipsis;
        value.rectTransform.anchorMin = Vector2.zero;
        value.rectTransform.anchorMax = Vector2.one;
        value.rectTransform.offsetMin = new Vector2(8f, 0f);
        value.rectTransform.offsetMax = new Vector2(-8f, 0f);

        var previous = PlainButton("Previous", "<", () => Step(index, -1));
        var next = PlainButton("Next", ">", () => Step(index, 1));

        Place((RectTransform)previous.transform, y, SelectorHeight, ArrowWidth);
        Place((RectTransform)next.transform, y, SelectorHeight, ArrowWidth, width - ArrowWidth);

        ShowValue(value, Rows[index]);

        return value;
    }

    private static void ShowValue(TMP_Text label, HeroUpdateRow row)
    {
        var option = row.Options.FirstOrDefault(x => x.Id == row.Value);

        label.text = option.Id == null
            ? $"<i>{Gui.Localize("ModUi/&HeroUpdateNotChosen")}</i>"
            : option.Title;
    }

    // moves a row to the previous or next option; a row with nothing chosen starts at the first or last
    private static void Step(int index, int direction)
    {
        if (_waiting || index >= Rows.Count)
        {
            return;
        }

        var row = Rows[index];

        if (row.Options.Count == 0)
        {
            return;
        }

        var current = row.Options.FindIndex(x => x.Id == row.Value);
        var count = row.Options.Count;
        var target = current < 0
            ? direction > 0 ? 0 : count - 1
            : (current + direction + count) % count;

        row.Value = row.Options[target].Id;
        ShowValue(ValueLabels[index], row);
        _status.text = string.Empty;
    }

    private static TextMeshProUGUI NewText(string text, float scale, string color, RectTransform parent = null)
    {
        var label = DungeonMakerNameHints.NewLabel(parent ? parent : _window, _textStyle);

        label.font = _textStyle.font;
        label.fontSharedMaterial = _textStyle.fontSharedMaterial;
        label.fontSize = _textStyle.fontSize * scale;
        label.color = color != null && ColorUtility.TryParseHtmlString(color, out var parsed) ? parsed : _textColor;
        label.text = text;

        return label;
    }

    // a fixed-height piece along the window's top, y below its top edge, x from its left padding
    private static void Place(RectTransform rect, float y, float height, float width, float x = 0f)
    {
        rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
        rect.sizeDelta = new Vector2(width, height);
        rect.anchoredPosition = new Vector2(Padding + x, y);
        rect.localScale = Vector3.one;
    }

    // a wrapped text as tall as it needs; returns that height
    private static float PlaceWrapped(TextMeshProUGUI label, float y, float width)
    {
        var height = label.GetPreferredValues(label.text, width, 0f).y;

        Place(label.rectTransform, y, height, width);

        return height;
    }

    private static Button MakeButton(Button look, string name, string text, System.Action onClick)
    {
        var copy = DungeonMakerCommandsPopup.CopyButton(look, _window, name, text, onClick);

        if (!copy)
        {
            return PlainButton(name, text, onClick);
        }

        if (copy.TryGetComponent<LayoutElement>(out var layout))
        {
            layout.ignoreLayout = true;
        }

        return copy;
    }

    // a dark box with a centred text that runs the action when clicked
    private static Button PlainButton(string name, string text, System.Action onClick)
    {
        var plain = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
        var rect = plain.GetComponent<RectTransform>();
        var button = plain.GetComponent<Button>();

        rect.SetParent(_window, false);
        plain.GetComponent<Image>().color = new Color(0.22f, 0.22f, 0.26f, 1f);
        button.onClick.AddListener(() => onClick());

        var label = NewText(text, 1.1f, null, rect);

        label.alignment = TextAlignmentOptions.Midline;
        label.enableWordWrapping = false;
        label.rectTransform.anchorMin = Vector2.zero;
        label.rectTransform.anchorMax = Vector2.one;
        label.rectTransform.offsetMin = label.rectTransform.offsetMax = Vector2.zero;

        return button;
    }

    // along the window's bottom edge, its left edge at offset from the window's middle
    private static void PlaceButton(RectTransform rect, float offset)
    {
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0f);
        rect.pivot = new Vector2(0f, 0f);
        rect.sizeDelta = new Vector2(ButtonWidth, ButtonsHeight - 14f);
        rect.anchoredPosition = new Vector2(offset, Padding - 6f);
        rect.localScale = Vector3.one;
    }

    #endregion

    #region Confirm

    private static void OnConfirm()
    {
        if (_waiting || _hero == null || _corrector == null)
        {
            return;
        }

        // checked as the command will check it (the corrector decides which rows may stay empty)
        var answer = HeroUpdateContext.WindowAnswer(
            _hero, _corrector, _revisions, Rows.ToDictionary(x => x.Key, x => x.Value));
        var hero = _hero;

        if (answer == null)
        {
            // another player's answer for the hero was applied in this rest: nothing is left to choose here
            if (HeroUpdateContext.WasUpdatedThisRest(hero))
            {
                Close();
                ShowMessage(Gui.Format("ModUi/&HeroUpdateBeaten", hero.Name));
                LevelDownContext.RefreshRestScreen();

                return;
            }

            _status.text = Gui.Localize("ModUi/&HeroUpdateIncomplete");

            return;
        }

        SetWaiting(true);
        HeroUpdateContext.SendAnswer(hero, answer, outcome =>
        {
            // the window may have been closed meanwhile (the game left, or no result came in time); a new window is
            // another hero's
            if (!IsOpen || _hero != hero)
            {
                LevelDownContext.RefreshRestScreen();

                return;
            }

            // Applied closes the window (the command rebuilt the rest screen). No result yet closes it with that
            // said, so the rest screen can be closed again; a later result only rebuilds the rest screen, as the
            // window has gone. Beaten closes it with that said. A failure that froze the hero closed it already (the
            // failure message says why); a failure that put the hero back keeps it open, its message already shown.
            // Refused, or a command that never ran, keeps it open to try again.
            switch (outcome)
            {
                case HeroUpdateOutcome.Applied:
                    Close();
                    break;
                case HeroUpdateOutcome.Unknown:
                    Close();
                    ShowMessage(Gui.Format("ModUi/&HeroUpdateUnknown", hero.Name));
                    LevelDownContext.RefreshRestScreen();
                    break;
                case HeroUpdateOutcome.Beaten:
                    Close();
                    ShowMessage(Gui.Format("ModUi/&HeroUpdateBeaten", hero.Name));
                    LevelDownContext.RefreshRestScreen();
                    break;
                case HeroUpdateOutcome.Failed when HeroUpdateOutcomes.IsBlocked(hero):
                case HeroUpdateOutcome.NotApplied:
                    Close();
                    break;
                case HeroUpdateOutcome.Failed:
                    // the hero was put back and the failure's own message says so
                    SetWaiting(false);
                    _status.text = string.Empty;
                    break;
                default:
                    SetWaiting(false);
                    _status.text = Gui.Localize("ModUi/&HeroUpdateFailed");
                    break;
            }
        });
    }

    private static void ShowMessage(string text)
    {
        Gui.GuiService.ShowMessage(
            MessageModal.Severity.Informative1,
            "RestActivity/&RestActivityHeroUpdateTitle",
            text,
            "Message/&MessageOkTitle", string.Empty,
            null, null);
    }

    private static void SetWaiting(bool waiting)
    {
        _waiting = waiting;

        if (_confirm)
        {
            _confirm.interactable = !waiting;
        }

        if (_cancel)
        {
            _cancel.interactable = !waiting;
        }

        if (!_status)
        {
            return;
        }

        // "Updating" in the text colour; a refusal after it is shown in the error colour
        _status.color = waiting || !ColorUtility.TryParseHtmlString(ErrorColor, out var error) ? _textColor : error;
        _status.text = waiting ? Gui.Localize("ModUi/&HeroUpdateWaiting") : string.Empty;
    }

    #endregion
}
