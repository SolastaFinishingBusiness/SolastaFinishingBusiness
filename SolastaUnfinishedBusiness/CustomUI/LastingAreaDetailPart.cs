using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     The tooltip part that draws the body of a lasting area's detailed hover panel from a
///     <see cref="LastingAreaDetail" />: the values under their labels and the boxes that explain the conditions the
///     effect sentence names.
///     <para>
///         It is a tooltip part like the game's own (a TooltipFeature in the area tooltip class's list), so the
///         game's panel code makes one for each panel copy, binds it, asks it for its size and stacks it under the
///         parts before it (TooltipPanel.SetupFeatures and DelayedShow). The tooltip hands over its texts through
///         ITooltip.Context.
///     </para>
///     <para>
///         The part places its children itself in <see cref="ComputeSize" />, from each text's preferred height
///         at its width, instead of through Unity layout groups: the panel reads the part's height right after
///         ComputeSize, before any layout pass of the canvas would have run, and
///         <see cref="LastingAreaStack" /> measures the panel from the same figures.
///     </para>
/// </summary>
internal sealed class LastingAreaDetailPart : TooltipFeature
{
    internal const string TemplateName = "FinishingBusinessAreaDetail";

    private const string AffectsHeaderName = "AffectsHeader";
    private const string AffectsValueName = "AffectsValue";
    private const string TriggerHeaderName = "TriggerHeader";
    private const string TriggerValueName = "TriggerValue";
    private const string TerrainHeaderName = "TerrainHeader";
    private const string TerrainValueName = "TerrainValue";
    private const string EffectHeaderName = "EffectHeader";
    private const string EffectValueName = "EffectValue";
    private const string DividerName = "Divider";
    private const string BoxName = "Box";
    private const string BoxTextName = "Text";

    // distances in canvas units
    private const float TopPadding = 4f;
    private const float BottomPadding = 12f;
    private const float ColumnGap = 12f;
    private const float HeaderGap = 1f;
    private const float GroupGap = 8f;
    private const float BoxGap = 8f;
    private const float BoxPaddingX = 8f;
    private const float BoxPaddingY = 6f;
    private const float DividerHeight = 1f;

    // the side margins of the text in the heading part above, which this part's contents line up with; the same
    // for every copy, read from the game's prefab when the template is made
    private static float _marginLeft = 30f;
    private static float _marginRight = 30f;

    // keeps the template out of every scene and inactive, so its copies are made without running anything on it
    private static GameObject _holder;

    private readonly List<BoxView> _boxes = [];

    private GuiLabel _affectsHeader;
    private GuiLabel _affectsValue;
    private GameObject _boxTemplate;
    private LastingAreaDetail _detail;
    private RectTransform _divider;
    private GuiLabel _effectHeader;
    private GuiLabel _effectValue;
    private bool _ready;
    private GuiLabel _terrainHeader;
    private GuiLabel _terrainValue;
    private GuiLabel _triggerHeader;
    private GuiLabel _triggerValue;

    /// <summary>
    ///     Makes the object the game's panel code copies for each panel (a tooltip part "prefab"), from the game's
    ///     own tooltip prefabs so the part looks like the game's tooltips:
    ///     <list type="bullet">
    ///         <item>
    ///             the root is a copy of the heading part's prefab (a description part), which gives it that part's
    ///             width, anchors and backing image;
    ///         </item>
    ///         <item>
    ///             the labels and their values are copies of the range header and range value of the spell
    ///             tooltip's parameters part (TooltipFeatureBaseMagicParameters), with their font and colour, and the
    ///             headers with their size (the values' size is set in Configure); without that prefab, copies of
    ///             the description text, the labels smaller and fainter.
    ///         </item>
    ///     </list>
    ///     A thin pale line at the part's top divides the heading part above from this part's contents. Null when
    ///     the description prefab has no description part.
    /// </summary>
    internal static GameObject MakeTemplate(GuiManager gui, GameObject descriptionPrefab)
    {
        if (!_holder)
        {
            _holder = new GameObject("FinishingBusinessAreaDetailTemplates");
            _holder.SetActive(false);
            DontDestroyOnLoad(_holder);
        }

        var root = Instantiate(descriptionPrefab, _holder.transform, false);

        root.name = TemplateName;

        if (!root.TryGetComponent<TooltipFeatureDescription>(out var description) ||
            !description.DescriptionLabel)
        {
            DestroyImmediate(root);

            return null;
        }

        var bodyLabel = description.DescriptionLabel;
        var bodyRect = (RectTransform)bodyLabel.transform;

        _marginLeft = Mathf.Max(0f, bodyRect.offsetMin.x);
        _marginRight = Mathf.Max(0f, -bodyRect.offsetMax.x);

        // the description part's own code would write the tooltip's text into its label; this part has its own.
        // Removed at once, so the panel code finds this part's component alone on the copies.
        DestroyImmediate(description);

        GameObject headerSource = null;
        GameObject valueSource = null;

        foreach (var tooltipClass in gui.tooltipClassDefinitions.Values)
        {
            foreach (var feature in tooltipClass.tooltipFeatures)
            {
                if (feature.featurePrefab &&
                    feature.featurePrefab.TryGetComponent<TooltipFeatureBaseMagicParameters>(out var parameters) &&
                    parameters.rangeHeader &&
                    parameters.rangeLabel)
                {
                    headerSource = parameters.rangeHeader.gameObject;
                    valueSource = parameters.rangeLabel.gameObject;

                    break;
                }
            }

            if (headerSource)
            {
                break;
            }
        }

        var gameStyle = headerSource;

        headerSource ??= bodyLabel.gameObject;
        valueSource ??= bodyLabel.gameObject;

        foreach (var headerName in new[] { AffectsHeaderName, TriggerHeaderName, TerrainHeaderName, EffectHeaderName })
        {
            var header = MakeLabel(headerSource, root.transform, headerName);

            if (gameStyle)
            {
                continue;
            }

            // the description text standing in for the game's label style: smaller and fainter than a value
            var text = header.GetComponent<TMP_Text>();

            text.fontSize *= 0.8f;
            text.color = new Color(text.color.r, text.color.g, text.color.b, text.color.a * 0.7f);
        }

        foreach (var valueName in new[] { AffectsValueName, TriggerValueName, TerrainValueName, EffectValueName })
        {
            MakeLabel(valueSource, root.transform, valueName);
        }

        // A condition's box: a darker field with a thin pale edge, holding one text. Copied for each explained
        // condition; the template itself stays switched off.
        var box = new GameObject(BoxName, typeof(RectTransform), typeof(Image));
        var boxRect = (RectTransform)box.transform;

        boxRect.SetParent(root.transform, false);
        SetTopLeft(boxRect);

        var field = box.GetComponent<Image>();

        field.color = new Color(0f, 0f, 0f, 0.18f);
        field.raycastTarget = false;

        var edge = new Color(1f, 1f, 1f, 0.18f);

        MakeLine(boxRect, "Top", new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0f, 1f), edge);
        MakeLine(boxRect, "Bottom", new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), edge);
        MakeLine(boxRect, "Left", new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 0f), edge);
        MakeLine(boxRect, "Right", new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(1f, 0f), edge);
        MakeLabel(valueSource, boxRect, BoxTextName);
        box.SetActive(false);

        // The line between the heading and the contents: a plain pale rectangle, a little stronger than a condition
        // box's edge. ComputeSize gives it its place and width.
        var divider = MakeLine((RectTransform)root.transform, DividerName, Vector2.zero, Vector2.zero,
            Vector2.zero, new Color(1f, 1f, 1f, 0.28f));

        SetTopLeft(divider);

        // the description text was only needed as a source of copies
        DestroyImmediate(bodyLabel.gameObject);
        root.AddComponent<LastingAreaDetailPart>();

        return root;
    }

    // a copy of one of the game's labels as a child, placed from its top-left corner
    private static GameObject MakeLabel(GameObject source, Transform parent, string labelName)
    {
        var label = Instantiate(source, parent, false);

        label.name = labelName;
        label.SetActive(true);
        SetTopLeft((RectTransform)label.transform);

        return label;
    }

    // a plain coloured rectangle as a child; with stretched anchors the size is what it adds to the stretch
    private static RectTransform MakeLine(
        RectTransform parent, string lineName, Vector2 anchorMin, Vector2 anchorMax, Vector2 size, Color colour)
    {
        var line = new GameObject(lineName, typeof(RectTransform), typeof(Image));
        var rect = (RectTransform)line.transform;

        rect.SetParent(parent, false);
        rect.anchorMin = anchorMin;
        rect.anchorMax = anchorMax;
        rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = size;

        var image = line.GetComponent<Image>();

        image.color = colour;
        // Prevents the line from taking the pointer
        image.raycastTarget = false;

        return rect;
    }

    private static void SetTopLeft(RectTransform rect)
    {
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = new Vector2(0f, 1f);
        rect.pivot = new Vector2(0f, 1f);
    }

    /// <summary>
    ///     Takes the panel's texts from the tooltip and writes them into the labels; a place whose text is missing
    ///     is switched off. A tooltip without area texts switches the whole part off, which makes the panel code
    ///     leave it out of the stack (TooltipPanel.DelayedShow tests the part's active state after Bind).
    /// </summary>
    public override void Bind(ITooltip tooltip)
    {
        _detail = tooltip?.Context as LastingAreaDetail;

        if (_detail == null || !EnsureParts())
        {
            _detail = null;
            gameObject.SetActive(false);

            return;
        }

        SetPair(_affectsHeader, _affectsValue, "UI/&LastingAreaAffects", _detail.Affects);
        SetPair(_triggerHeader, _triggerValue, "UI/&LastingAreaTrigger", _detail.Trigger);
        SetPair(_terrainHeader, _terrainValue, "UI/&LastingAreaTerrain", _detail.Terrain);
        SetPair(_effectHeader, _effectValue, "UI/&LastingAreaEffect", _detail.Effect);

        var format = Gui.Localize("UI/&LastingAreaConditionBox");

        for (var i = 0; i < _detail.Boxes.Count; i++)
        {
            if (i == _boxes.Count)
            {
                var copy = Instantiate(_boxTemplate, transform, false);
                var label = copy.transform.Find(BoxTextName).GetComponent<GuiLabel>();

                // switched on before its text is set up: the label's Awake runs at that moment and applies the
                // game's label styles, which the set-up must come after
                copy.SetActive(true);
                Configure(label, false);
                _boxes.Add(new BoxView { Rect = (RectTransform)copy.transform, Label = label });
            }

            _boxes[i].Rect.gameObject.SetActive(true);
            _boxes[i].Label.SetRawText(LastingAreaDetail.BoxText(format, _detail.Boxes[i]));
        }

        for (var i = _detail.Boxes.Count; i < _boxes.Count; i++)
        {
            _boxes[i].Rect.gameObject.SetActive(false);
        }
    }

    public override void Unbind()
    {
        _detail = null;
    }

    /// <summary>
    ///     Places the shown children from the top down and sets the part's height to what they take: the dividing
    ///     line, the "Affects" and "Trigger" labels side by side in two columns, each with its value under it (one column
    ///     over the whole width when there is no trigger), then "Terrain" and "Effect" over the whole width, then
    ///     the condition boxes. Every text is as high as it needs at its width, so long values wrap.
    /// </summary>
    public override void ComputeSize()
    {
        if (_detail == null || !_ready)
        {
            return;
        }

        var width = RectTransform.rect.width;
        var inner = Mathf.Max(1f, width - _marginLeft - _marginRight);
        var y = TopPadding;

        // the dividing line, as wide as the texts, with the padding above it and a group's gap under it; its
        // height is part of the figure the panel is measured from
        if (_divider)
        {
            _divider.anchoredPosition = new Vector2(_marginLeft, -y);
            _divider.sizeDelta = new Vector2(inner, DividerHeight);
            y += DividerHeight + GroupGap;
        }

        var hasAffects = _affectsValue.gameObject.activeSelf;
        var hasTrigger = _triggerValue.gameObject.activeSelf;

        if (hasAffects || hasTrigger)
        {
            var columnWidth = hasAffects && hasTrigger ? (inner - ColumnGap) * 0.5f : inner;
            var triggerLeft = hasAffects ? _marginLeft + columnWidth + ColumnGap : _marginLeft;
            var affectsHeight = hasAffects
                ? PlacePair(_affectsHeader, _affectsValue, _marginLeft, y, columnWidth)
                : 0f;
            var triggerHeight = hasTrigger
                ? PlacePair(_triggerHeader, _triggerValue, triggerLeft, y, columnWidth)
                : 0f;

            y += Mathf.Max(affectsHeight, triggerHeight) + GroupGap;
        }

        if (_terrainValue.gameObject.activeSelf)
        {
            y += PlacePair(_terrainHeader, _terrainValue, _marginLeft, y, inner) + GroupGap;
        }

        if (_effectValue.gameObject.activeSelf)
        {
            y += PlacePair(_effectHeader, _effectValue, _marginLeft, y, inner) + GroupGap;
        }

        foreach (var box in _boxes)
        {
            if (!box.Rect.gameObject.activeSelf)
            {
                continue;
            }

            var textHeight = Place(box.Label, BoxPaddingX, BoxPaddingY, inner - (2f * BoxPaddingX));

            box.Rect.anchoredPosition = new Vector2(_marginLeft, -y);
            box.Rect.sizeDelta = new Vector2(inner, textHeight + (2f * BoxPaddingY));
            y += textHeight + (2f * BoxPaddingY) + BoxGap;
        }

        // the last gap gives way to the part's bottom padding
        y += BottomPadding - (y > TopPadding ? Mathf.Min(GroupGap, BoxGap) : 0f);
        RectTransform.sizeDelta = new Vector2(width, y);
    }

    // a label with its value under it; returns the height the two take together
    private static float PlacePair(GuiLabel header, GuiLabel value, float left, float top, float width)
    {
        var headerHeight = Place(header, left, top, width);

        return headerHeight + HeaderGap + Place(value, left, top + headerHeight + HeaderGap, width);
    }

    // Puts a text's top-left corner at the given point (down is positive), as wide as given and as high as its
    // contents need at that width; returns that height.
    private static float Place(GuiLabel label, float left, float top, float width)
    {
        var rect = (RectTransform)label.transform;

        rect.anchoredPosition = new Vector2(left, -top);
        rect.sizeDelta = new Vector2(width, rect.sizeDelta.y);

        var height = Mathf.Ceil(label.TMP_Text.GetPreferredValues(width, 0f).y);

        rect.sizeDelta = new Vector2(width, height);

        return height;
    }

    // writes a label and its value, or switches both off when there is no value
    private static void SetPair(GuiLabel header, GuiLabel value, string headerTerm, string text)
    {
        var shown = !string.IsNullOrEmpty(text);

        header.gameObject.SetActive(shown);
        value.gameObject.SetActive(shown);

        if (!shown)
        {
            return;
        }

        header.SetRawText(Gui.Localize(headerTerm));
        value.SetRawText(text);
    }

    // Finds this copy's children by name (references held in fields are not carried over to a copy of a part
    // whose class lives in the mod) and sets up their texts. Done on the first Bind, after the labels' own Awake,
    // which applies the game's label styles and would undo settings made earlier. False when a child is missing.
    private bool EnsureParts()
    {
        if (_ready)
        {
            return true;
        }

        _affectsHeader = FindLabel(AffectsHeaderName, true);
        _affectsValue = FindLabel(AffectsValueName, false);
        _triggerHeader = FindLabel(TriggerHeaderName, true);
        _triggerValue = FindLabel(TriggerValueName, false);
        _terrainHeader = FindLabel(TerrainHeaderName, true);
        _terrainValue = FindLabel(TerrainValueName, false);
        _effectHeader = FindLabel(EffectHeaderName, true);
        _effectValue = FindLabel(EffectValueName, false);

        var box = transform.Find(BoxName);

        _boxTemplate = box ? box.gameObject : null;
        _divider = transform.Find(DividerName) as RectTransform;
        _ready = _affectsHeader && _affectsValue && _triggerHeader && _triggerValue && _terrainHeader &&
                 _terrainValue && _effectHeader && _effectValue && _boxTemplate;

        return _ready;
    }

    private GuiLabel FindLabel(string labelName, bool header)
    {
        var child = transform.Find(labelName);

        if (!child || !child.TryGetComponent<GuiLabel>(out var label))
        {
            return null;
        }

        Configure(label, header);

        return label;
    }

    // Makes a copied label fit this part: it wraps at its width and grows downwards from its top-left corner,
    // whatever box and alignment it had in the game's prefab. A header is written in capitals, as the game's
    // parameter labels are.
    private static void Configure(GuiLabel label, bool header)
    {
        var text = label.TMP_Text;

        text.enableWordWrapping = true;
        text.overflowMode = TextOverflowModes.Overflow;
        text.alignment = TextAlignmentOptions.TopLeft;
        text.enableAutoSizing = false;
        text.margin = Vector4.zero;
        // Prevents the text from taking the pointer
        text.raycastTarget = false;

        if (header)
        {
            text.fontStyle |= FontStyles.UpperCase;

            return;
        }

        // Values and box texts at the game's description text size, like the "Cast by" subtitle, instead of the
        // copied spell-tooltip value's 20 points; the headers keep the game's size. Set here, after the label's Awake, whose label styles would
        // otherwise put the copied size back.
        if (LastingAreaRows.BodySize > 0f)
        {
            text.fontSize = LastingAreaRows.BodySize;
        }
    }

    // one condition box of this copy: its rectangle and the text in it
    private sealed class BoxView
    {
        internal GuiLabel Label;
        internal RectTransform Rect;
    }
}
