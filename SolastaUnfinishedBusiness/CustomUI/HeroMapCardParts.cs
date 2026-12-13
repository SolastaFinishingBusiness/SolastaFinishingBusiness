using System.Text;
using SolastaUnfinishedBusiness.Models;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace SolastaUnfinishedBusiness.CustomUI;

// Shared by the hero card's parts: their templates are copies of the game's own part prefabs. Most parts remove the
// game component from the copy and fill it with their own; the stats part keeps the game component, so its Bind still
// fills the copy, and adds its own beside it. The children a part writes to are renamed to fixed names when the
// template is made and found by those names on each copy, so nothing depends on how Unity copies a component's
// fields.
internal static class HeroMapCardPartTools
{
    internal static GameObject Copy(GameObject prefab, Transform holder, string name)
    {
        var root = Object.Instantiate(prefab, holder, false);

        root.name = name;

        return root;
    }

    internal static T Find<T>(Transform root, string name) where T : Component
    {
        if (root.name == name)
        {
            return root.GetComponent<T>();
        }

        foreach (Transform child in root)
        {
            var found = Find<T>(child, name);

            if (found)
            {
                return found;
            }
        }

        return null;
    }

    // The child of the root that holds the object: what to switch off to remove the object and the row it sits in.
    internal static Transform RowOf(Transform root, Transform item)
    {
        while (item && item.parent && item.parent != root)
        {
            item = item.parent;
        }

        return item && item.parent == root ? item : null;
    }

    // Lays the part out at once, so parts sized by their layout components (a ContentSizeFitter or a layout group)
    // have their new height when the panel's show routine reads it right after binding (TooltipPanel.DelayedShow).
    internal static void FitHeight(RectTransform rect)
    {
        LayoutRebuilder.ForceRebuildLayoutImmediate(rect);

        var height = LayoutUtility.GetPreferredHeight(rect);

        if (height > 0f)
        {
            rect.sizeDelta = new Vector2(rect.rect.width, height);
        }
    }
}

/// <summary>
///     The hero card's header: the hero's portrait, name, and size and type. Made from the creature card's header,
///     whose sprite image becomes a raw image, since hero portraits are textures drawn by the game's portrait
///     service.
/// </summary>
internal sealed class HeroMapCardHeader : TooltipFeature
{
    private const string TemplateName = "FinishingBusinessHeroCardHeader";
    private const string PortraitName = "FbHeroCardPortrait";
    private const string MaskName = "FbHeroCardPortraitMask";
    private const string TitleName = "FbHeroCardTitle";
    private const string SubtitleName = "FbHeroCardSubtitle";

    private bool _found;
    private RectTransform _mask;
    private RawImage _portrait;

    // Counts portrait requests. A request answers later, through the game's portrait service, and the part may by
    // then show another hero; an answer whose number isn't the latest belongs to the hero shown before.
    private int _request;
    private GuiLabel _subtitle;

    // the current hero's portrait once it has arrived, put back after a late answer for a previous hero
    private Texture _texture;
    private GuiLabel _title;

    internal static GameObject MakeTemplate(Transform holder, TooltipFeatureHeader source)
    {
        if (!source.image || !source.titleLabel)
        {
            return null;
        }

        var root = HeroMapCardPartTools.Copy(source.gameObject, holder, TemplateName);
        var header = root.GetComponent<TooltipFeatureHeader>();

        header.titleLabel.name = TitleName;

        if (header.subTitleLabel)
        {
            header.subTitleLabel.name = SubtitleName;
        }

        if (header.mask)
        {
            header.mask.name = MaskName;
        }

        var imageObject = header.image.gameObject;

        imageObject.name = PortraitName;
        // the game's header code would write a creature sprite into the image; removed at once, so the panel code
        // finds this part's component alone on the copies
        Object.DestroyImmediate(header);
        Object.DestroyImmediate(imageObject.GetComponent<Image>());

        // an object can hold one graphic only: the raw image takes the sprite image's place, size and mask
        var portrait = imageObject.AddComponent<RawImage>();

        if (!portrait)
        {
            Object.DestroyImmediate(root);

            return null;
        }

        // Prevents the portrait from catching the pointer under the tooltip
        portrait.raycastTarget = false;
        root.AddComponent<HeroMapCardHeader>();

        return root;
    }

    public override void Bind(ITooltip tooltip)
    {
        FindParts();

        if (!_title || !_portrait ||
            tooltip.DataProvider is not GuiCharacter guiCharacter ||
            guiCharacter.RulesetCharacterHero is not { } hero)
        {
            gameObject.SetActive(false);

            return;
        }

        _title.Text = guiCharacter.Name;

        if (_subtitle)
        {
            _subtitle.Text = SizeAndType(hero);
            _subtitle.gameObject.SetActive(!string.IsNullOrEmpty(_subtitle.Text));
        }

        var request = ++_request;

        _texture = null;
        // The game's portrait request hides the image, and its answer shows it with the hero's texture
        // (GuiCharacter.AssignPortraitImage); the answer may come at once or later.
        guiCharacter.AssignPortraitImage(_portrait, null, null, () => OnPortrait(guiCharacter, request));
    }

    public override void ComputeSize()
    {
        HeroMapCardPartTools.FitHeight(RectTransform);
    }

    // "<size> <type>", as the creature card's subtitle without its creature tags
    // (GuiMonsterDefinition.get_Subtitle)
    private static string SizeAndType(RulesetCharacterHero hero)
    {
        var size = hero.SizeDefinition;

        if (!size ||
            !DatabaseRepository.GetDatabase<CharacterFamilyDefinition>()
                .TryGetElement(hero.CharacterFamily, out var family))
        {
            return string.Empty;
        }

        return Gui.Format("Screen/&JournalBestiarySizeAndTypeFormat", size.GuiPresentation.Title,
            family.GuiPresentation.Title);
    }

    private void OnPortrait(GuiCharacter guiCharacter, int request)
    {
        if (!this || !_portrait)
        {
            return;
        }

        if (request != _request)
        {
            // a late portrait of the hero shown before: the game's answer has just put it in the image
            _portrait.texture = _texture;
            _portrait.gameObject.SetActive(_texture);

            return;
        }

        // A custom portrait replaces the game's only once the game's texture is in the image
        // (PortraitsContext.ChangePortrait, which the mod also runs after every AssignPortraitImage call, when an
        // answer that comes later hasn't set the texture yet).
        PortraitsContext.ChangePortrait(guiCharacter, _portrait);
        _texture = _portrait.texture;
        FitPortrait();
    }

    // Covers the mask with the portrait, keeping the texture's proportions, as the game's header does with a
    // creature sprite (TooltipFeatureHeader.Bind).
    private void FitPortrait()
    {
        if (!_mask || !_texture || _mask.rect.height <= 0f || _texture.height <= 0)
        {
            return;
        }

        var maskRatio = _mask.rect.width / _mask.rect.height;
        var textureRatio = (float)_texture.width / _texture.height;
        var rect = _portrait.rectTransform;

        rect.sizeDelta = textureRatio > maskRatio
            ? new Vector2(_mask.rect.height * textureRatio, _mask.rect.height)
            : new Vector2(_mask.rect.width, _mask.rect.width / textureRatio);
    }

    private void FindParts()
    {
        if (_found)
        {
            return;
        }

        _found = true;
        _portrait = HeroMapCardPartTools.Find<RawImage>(transform, PortraitName);
        _mask = HeroMapCardPartTools.Find<RectTransform>(transform, MaskName);
        _title = HeroMapCardPartTools.Find<GuiLabel>(transform, TitleName);
        _subtitle = HeroMapCardPartTools.Find<GuiLabel>(transform, SubtitleName);
    }
}

/// <summary>
///     The hero card's armour class, hit point and move boxes, from the hero's current values: armour class and
///     maximum hit points as the character sheet shows them, and the hero's move modes. Made from the game's
///     creature boxes part.
/// </summary>
internal sealed class HeroMapCardBoxes : TooltipFeature
{
    private const string TemplateName = "FinishingBusinessHeroCardBoxes";
    private const string ArmorClassName = "FbHeroCardArmorClass";
    private const string HitPointsName = "FbHeroCardHitPoints";
    private const string MoveName = "FbHeroCardMove";

    private BestiaryStat _armorClass;
    private bool _found;
    private BestiaryStat _hitPoints;
    private BestiaryStat _move;

    internal static GameObject MakeTemplate(Transform holder, TooltipFeatureMonsterBasicInfo source)
    {
        if (!source.acStat || !source.hpStat || !source.moveStat)
        {
            return null;
        }

        var root = HeroMapCardPartTools.Copy(source.gameObject, holder, TemplateName);
        var boxes = root.GetComponent<TooltipFeatureMonsterBasicInfo>();

        boxes.acStat.name = ArmorClassName;
        boxes.hpStat.name = HitPointsName;
        boxes.moveStat.name = MoveName;

        // the creature card's knowledge and challenge row has no meaning for a hero
        foreach (var item in new Component[]
                 {
                     boxes.knowledgeLabel, boxes.challengeLayout, boxes.challengeLock, boxes.challengeValue
                 })
        {
            if (!item)
            {
                continue;
            }

            var row = HeroMapCardPartTools.RowOf(root.transform, item.transform);

            if (row && row != boxes.acStat.transform && !boxes.acStat.transform.IsChildOf(row))
            {
                row.gameObject.SetActive(false);
            }
        }

        // the game's code would ask the data for creature values a hero doesn't have, and hide the part
        Object.DestroyImmediate(boxes);
        root.AddComponent<HeroMapCardBoxes>();

        return root;
    }

    public override void Bind(ITooltip tooltip)
    {
        FindParts();

        if (!_armorClass || !_hitPoints || !_move ||
            tooltip.DataProvider is not GuiCharacter { RulesetCharacterHero: { } hero })
        {
            gameObject.SetActive(false);

            return;
        }

        _armorClass.Bind(hero.TryGetAttributeValue(AttributeDefinitions.ArmorClass).ToString(),
            "Attribute/&ArmorClassDescription");
        _hitPoints.Bind(hero.TryGetAttributeValue(AttributeDefinitions.HitPoints).ToString(),
            "Attribute/&HitPointsDescription");
        _move.Bind(Gui.FormatMoveModes(hero.MoveModes, hero, false, 0), "Attribute/&MovePointsDescription");
    }

    public override void ComputeSize()
    {
        HeroMapCardPartTools.FitHeight(RectTransform);
    }

    private void FindParts()
    {
        if (_found)
        {
            return;
        }

        _found = true;
        _armorClass = HeroMapCardPartTools.Find<BestiaryStat>(transform, ArmorClassName);
        _hitPoints = HeroMapCardPartTools.Find<BestiaryStat>(transform, HitPointsName);
        _move = HeroMapCardPartTools.Find<BestiaryStat>(transform, MoveName);
    }
}

/// <summary>
///     Marks the hero card's detailed copy of the game's relationship part (TooltipFeatureCharacterDescription) and
///     fills the lines it adds there: the hero's adventure statistics (<see cref="HeroStatsText" />), one per line,
///     shown only while <c>EnableStatsOnHeroTooltip</c> is on. The game's component stays on the copy and binds it as
///     usual; <see cref="Bind" /> runs after it.
/// </summary>
internal sealed class HeroMapCardStatsLines : MonoBehaviour
{
    private const string TemplateName = "FinishingBusinessHeroCardDescriptionWithStats";
    private const string LinesName = "FbHeroCardStatsLines";

    private static readonly StringBuilder Text = new();

    private bool _found;
    private TextMeshProUGUI _lines;

    /// <summary>
    ///     A copy of the game's relationship part with one more label: a copy of its header label's object, made at
    ///     run time, so the lines have the header text's own font, size, colour, case and line spacing, and the
    ///     header group's vertical layout and the part's size fitter lay them out and grow the part to fit. Null when
    ///     the prefab has no header label.
    /// </summary>
    internal static GameObject MakeTemplate(Transform holder, GameObject descriptionPrefab)
    {
        var root = HeroMapCardPartTools.Copy(descriptionPrefab, holder, TemplateName);
        var description = root.GetComponent<TooltipFeatureCharacterDescription>();
        var header = description && description.headerLabel
            ? description.headerLabel.TMP_Text as TextMeshProUGUI
            : null;

        if (!header || !header.transform.parent)
        {
            Object.DestroyImmediate(root);

            return null;
        }

        var lines = Object.Instantiate(header.gameObject, header.transform.parent, false);

        // the copy brings the header's children (TextMeshPro's fallback font meshes), which the text component makes
        // again for its own text
        for (var index = lines.transform.childCount - 1; index >= 0; index--)
        {
            Object.DestroyImmediate(lines.transform.GetChild(index).gameObject);
        }

        lines.name = LinesName;
        // right after the header label in its vertical layout group, so the lines come straight under the
        // relationship and distance lines and before the targeting line
        lines.transform.SetSiblingIndex(header.transform.GetSiblingIndex() + 1);
        lines.SetActive(false);
        root.AddComponent<HeroMapCardStatsLines>();

        return root;
    }

    /// <summary>
    ///     Called after TooltipFeatureCharacterDescription.Bind for every relationship part; does nothing on parts
    ///     without this marker. Fills or hides the lines, then lays the part out again: Bind ends with its own layout
    ///     rebuild, and the panel reads the part's height right after Bind to place the parts below it.
    /// </summary>
    internal static void Bind(TooltipFeatureCharacterDescription feature, ITooltip tooltip)
    {
        if (!feature || !feature.TryGetComponent<HeroMapCardStatsLines>(out var part))
        {
            return;
        }

        part.Fill(feature, tooltip);
    }

    private void Fill(TooltipFeatureCharacterDescription feature, ITooltip tooltip)
    {
        if (!_found)
        {
            _found = true;
            _lines = HeroMapCardPartTools.Find<TextMeshProUGUI>(transform, LinesName);
        }

        if (!_lines)
        {
            return;
        }

        if (Main.Settings.EnableStatsOnHeroTooltip &&
            tooltip?.DataProvider is GuiCharacter { RulesetCharacterHero: { } hero })
        {
            Text.Clear();
            // plain rows: the label's own style applies to the whole line, as on the lines above
            HeroStatsText.AppendRows(Text, hero, false);
            // activated before the text is set, as the distance label is, so nothing the label does on enabling
            // replaces the text
            _lines.gameObject.SetActive(true);
            // a blank line first, in the label's own line height, so the statistics read as a block of their own
            // below the relationship and distance lines
            _lines.text = "<br>" + Text.ToString().TrimEnd();
        }
        else
        {
            _lines.gameObject.SetActive(false);
        }

        LayoutRebuilder.ForceRebuildLayoutImmediate(feature.RectTransform);
    }
}
