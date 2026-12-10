using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     Gives the map tooltip of a party member or guest a detailed view, as a monster's tooltip has.
///     <para>
///         The game's hero tooltip class (HeroDescription) has only parts shown in every scope, so holding Alt (or
///         the controller's hold button) changes nothing on a hero and no "Hold for more info" line is shown. This
///         adds two parts to that class: the game's own hold line (the part the MonsterDefinition class uses, in the
///         simplified view only) and a hit point bar (in the detailed view only). The game's tooltip screen and the
///         lasting area column both build their panels from the class, so both show them.
///     </para>
/// </summary>
internal static class HeroTooltipHealth
{
    private const string HeroClassName = "HeroDescription";
    private const string MonsterClassName = "MonsterDefinition";

    // TooltipPanel.SetupFeatures keeps a panel's parts by prefab name, so the bar's prefab needs a name of its own
    private const string HealthPrefabName = "TooltipFeatureFinishingBusinessHeroHealth";

    // the bar's width in characters
    private const int BarCells = 20;

    // the dark bar's top and bottom margin inside the part
    internal const float BarMargin = 4f;

    // the dark bar's side inset inside the part, from the hold prefab (see Prepare)
    internal static float BarInset { get; private set; }

    private static GameObject _healthPrefab;
    private static TooltipDefinitions.FeatureInfo _holdInfo;
    private static TooltipDefinitions.FeatureInfo _health;
    private static bool _prepared;

    // whether Apply added the hold part, so only that one is taken out again
    private static bool _holdAdded;

    /// <summary>Makes the two parts once, then adds them to the hero class or takes them out, by the setting.</summary>
    internal static void Apply()
    {
        if (ServiceRepository.GetService<IGuiService>() is not GuiManager gui ||
            !gui.tooltipClassDefinitions.TryGetValue(HeroClassName, out var heroClass) ||
            (!_prepared && !Prepare(gui, heroClass)))
        {
            return;
        }

        var features = heroClass.tooltipFeatures;

        features.RemoveAll(x => x.featurePrefab == _healthPrefab);

        if (_holdAdded)
        {
            features.Remove(_holdInfo);
            _holdAdded = false;
        }

        if (!Main.Settings.ShowHeroHealthOnTooltip)
        {
            return;
        }

        // the bar right under the name and side, the hold line last, as on a monster's tooltip
        var descriptionIndex = features.FindIndex(x =>
            x.featurePrefab && x.featurePrefab.GetComponent<TooltipFeatureCharacterDescription>());

        features.Insert(descriptionIndex + 1, _health);

        // the hold part only when the class doesn't already have one of its own
        if (!features.Exists(x => x.featurePrefab && x.featurePrefab.GetComponent<TooltipFeatureHoldInfo>()))
        {
            features.Add(_holdInfo);
            _holdAdded = true;
        }
    }

    private static bool Prepare(GuiManager gui, GuiTooltipClassDefinition heroClass)
    {
        if (!gui.tooltipClassDefinitions.TryGetValue(MonsterClassName, out var monsterClass))
        {
            Main.Error("HeroTooltipHealth: the monster tooltip class is missing");

            return false;
        }

        var holdIndex = monsterClass.tooltipFeatures.FindIndex(x =>
            x.featurePrefab && x.featurePrefab.GetComponent<TooltipFeatureHoldInfo>());
        var descriptionIndex = heroClass.tooltipFeatures.FindIndex(x =>
            x.featurePrefab && x.featurePrefab.GetComponent<TooltipFeatureCharacterDescription>());

        if (holdIndex < 0 || descriptionIndex < 0)
        {
            Main.Error("HeroTooltipHealth: the hold line or the hero description part is missing");

            return false;
        }

        _holdInfo = monsterClass.tooltipFeatures[holdIndex];

        // the bar's prefab: a copy of the hold line's prefab (one text line in the tooltip's style) with its own
        // part in place of the hold line's; kept inactive and across loads, as the game's prefabs are
        var holdPrefab = _holdInfo.featurePrefab;
        var holdPart = holdPrefab.GetComponent<TooltipFeatureHoldInfo>();

        _healthPrefab = Object.Instantiate(holdPrefab);
        _healthPrefab.SetActive(false);
        _healthPrefab.name = HealthPrefabName;
        Object.DontDestroyOnLoad(_healthPrefab);

        var copiedHold = _healthPrefab.GetComponent<TooltipFeatureHoldInfo>();
        var label = FindCopy(holdPrefab, _healthPrefab, holdPart.holdLabel ? holdPart.holdLabel.transform : null);
        var hint = FindCopy(holdPrefab, _healthPrefab, holdPart.gamepadHint);

        if (hint)
        {
            Object.DestroyImmediate(hint.gameObject);
        }

        Object.DestroyImmediate(copiedHold);

        // Tooltip panels have no solid background of their own: every part draws its own Image, and gaps between
        // parts show the blurred scene behind. The hold prefab's root Image is the monster tooltip's pale backing,
        // which doesn't match the hero tooltip, so the root takes the look of the hero description part's own
        // Image instead (the part it sits under). The dark bar ("Background") is a fixed size centred on the root,
        // so two lines of hit point text would hang out of it; it is stretched to the root, keeping the prefab's
        // side inset and a small top and bottom margin, and Bind sets the part's height to its text.
        var descriptionBacking = heroClass.tooltipFeatures[descriptionIndex].featurePrefab.GetComponent<Image>();

        if (_healthPrefab.TryGetComponent<Image>(out var backing))
        {
            if (descriptionBacking)
            {
                backing.sprite = descriptionBacking.sprite;
                backing.type = descriptionBacking.type;
                backing.color = descriptionBacking.color;
                backing.material = descriptionBacking.material;
                backing.pixelsPerUnitMultiplier = descriptionBacking.pixelsPerUnitMultiplier;
                backing.fillCenter = descriptionBacking.fillCenter;
                backing.preserveAspect = descriptionBacking.preserveAspect;
                backing.raycastTarget = descriptionBacking.raycastTarget;
                backing.enabled = true;
            }
            else
            {
                backing.enabled = false;
            }
        }

        if (_healthPrefab.transform is RectTransform root &&
            _healthPrefab.transform.Find("Background") is RectTransform dark)
        {
            // the prefab's own gap between the root's sides and the dark bar's, read before the bar is stretched
            var inset = Mathf.Max(0f, (root.rect.width - dark.rect.width) / 2f);

            BarInset = inset;

            dark.anchorMin = Vector2.zero;
            dark.anchorMax = Vector2.one;
            dark.offsetMin = new Vector2(inset, BarMargin);
            dark.offsetMax = new Vector2(-inset, -BarMargin);
        }

        _healthPrefab.AddComponent<TooltipFeatureHeroHealth>();

        // checks the prefab has a label; each copy the panel makes finds its own (TooltipFeatureHeroHealth.Label)
        if (!label || !label.GetComponent<GuiLabel>())
        {
            Main.Error("HeroTooltipHealth: the hold line prefab has no label");
        }
        // Bind sizes the label to the text's drawn height, so the text starts at the label's top edge
        else if (label.GetComponent<GuiLabel>().TMP_Text is { } labelText)
        {
            labelText.alignment = TextAlignmentOptions.Top;
        }

        var description = heroClass.tooltipFeatures[descriptionIndex];

        _health = new TooltipDefinitions.FeatureInfo
        {
            featurePrefab = _healthPrefab,
            scope = TooltipDefinitions.Scope.Detailed,
            verticalLayout = description.verticalLayout,
            fixedY = description.fixedY
        };
        _prepared = true;

        return true;
    }

    // the object in a copy of a prefab that stands where the given object stands in the prefab
    private static Transform FindCopy(GameObject prefab, GameObject copy, Transform original)
    {
        if (!original)
        {
            return null;
        }

        if (original == prefab.transform)
        {
            return copy.transform;
        }

        var path = original.name;

        for (var parent = original.parent; parent && parent != prefab.transform; parent = parent.parent)
        {
            path = parent.name + "/" + path;
        }

        return copy.transform.Find(path);
    }

    /// <summary>
    ///     The hit point line: "Hit Points: current / maximum" over a bar of the remaining share, coloured as a
    ///     health gauge (green above half, orange above a quarter, red below). Drawn as text, the bar is a row of
    ///     fixed-width spaces with a highlight colour, so it needs no image of its own.
    /// </summary>
    internal static string FormatHealth(RulesetCharacter character)
    {
        var maximum = Mathf.Max(1, character.TryGetAttributeValue(AttributeDefinitions.HitPoints));
        var current = Mathf.Clamp(character.CurrentHitPoints, 0, maximum);
        var share = (float)current / maximum;
        var filled = current > 0 ? Mathf.Clamp(Mathf.CeilToInt(share * BarCells), 1, BarCells) : 0;
        var colour = share > 0.5f ? "#4CAF50" : share > 0.25f ? "#E0A030" : "#D04040";
        var text = new StringBuilder();

        text.Append(Gui.Format("UI/&HeroTooltipHitPoints", current.ToString(), maximum.ToString()));

        if (character.TemporaryHitPoints > 0)
        {
            text.Append(' ').Append(Gui.Format("UI/&HeroTooltipTemporaryHitPoints",
                character.TemporaryHitPoints.ToString()));
        }

        text.Append("\n<mspace=0.5em>");

        if (filled > 0)
        {
            text.Append("<mark=").Append(colour).Append("FF>").Append(' ', filled).Append("</mark>");
        }

        if (filled < BarCells)
        {
            text.Append("<mark=#00000099>").Append(' ', BarCells - filled).Append("</mark>");
        }

        text.Append("</mspace>");

        return text.ToString();
    }
}

/// <summary>The hit point part of a hero's detailed tooltip (see <see cref="HeroTooltipHealth" />).</summary>
internal sealed class TooltipFeatureHeroHealth : TooltipFeature
{
    // room above and below the text inside the dark bar, plus the bar's own margin in the part
    private const float Padding = 12f + (2 * HeroTooltipHealth.BarMargin);

    // the label's height while its text is measured, more than the two lines ever need
    private const float MeasureHeight = 10000f;

    private GuiLabel _label;

    // Found on first use: Unity copies only serialized fields when the panel instantiates this part from its
    // prefab, so a reference set on the prefab would be missing on the copy. The hold line's label is the
    // prefab's only label once its gamepad hint is removed.
    private GuiLabel Label => _label ? _label : _label = GetComponentInChildren<GuiLabel>(true);

    public override void Bind(ITooltip tooltip)
    {
        // the hero's data, or else the creature the tooltip is about, as the game's description part reads it
        var character = tooltip?.DataProvider switch
        {
            GuiCharacter guiCharacter => guiCharacter.RulesetCharacter,
            _ => tooltip?.Context switch
            {
                GameLocationCharacter locationCharacter => locationCharacter.RulesetCharacter,
                GameCampaignCharacter campaignCharacter => campaignCharacter.RulesetCharacter,
                _ => null
            }
        };

        if (character == null || !Label)
        {
            gameObject.SetActive(false);

            return;
        }

        Label.Text = HeroTooltipHealth.FormatHealth(character);

        // The panel's show routine stacks its parts by their height right after binding them, before Unity's
        // layout pass (TooltipPanel.DelayedShow), so the part's height is set here from the text itself.
        // TextMeshPro's preferred height doesn't cover everything it draws: the cell bar is drawn as <mark>
        // highlights, and each highlight spans its characters' ascender to descender (TMP_Text.DrawTextHighlight),
        // which reached below the preferred height. So the text is laid out at the dark bar's width (the bar's
        // layout group, without padding, gives the label at most that width) and measured from its characters'
        // ascenders and descenders; the label takes that height, top-aligned (see Prepare), and the bar's layout
        // group centres it, with the room around it added to the part.
        var text = Label.TMP_Text;

        if (!text)
        {
            return;
        }

        var labelRect = text.rectTransform;
        var width = RectTransform.rect.width - (2 * HeroTooltipHealth.BarInset);

        // laid out with room for every line, so no overflow mode drops lines from the measurement
        labelRect.sizeDelta = new Vector2(width, MeasureHeight);
        text.ForceMeshUpdate();

        var info = text.textInfo;
        var top = float.MinValue;
        var bottom = float.MaxValue;

        for (var i = 0; i < info.characterCount; i++)
        {
            top = Mathf.Max(top, info.characterInfo[i].ascender);
            bottom = Mathf.Min(bottom, info.characterInfo[i].descender);
        }

        // with Top alignment the text starts below the label's top margin, so both margins are part of its height
        var height = info.characterCount > 0 ? Mathf.Ceil(top - bottom + text.margin.y + text.margin.w) : 0f;

        labelRect.sizeDelta = new Vector2(width, height);
        RectTransform.sizeDelta = new Vector2(RectTransform.sizeDelta.x, height + Padding);
    }
}
