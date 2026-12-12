using System.Text;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace SolastaUnfinishedBusiness.CustomUI;

// Shared by the hero card's parts: their templates are copies of the game's own part prefabs whose game component
// is removed and replaced by the part's own. The children a part writes to are renamed to fixed names when the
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
///     The hero card's adventure statistics (<see cref="HeroStatsText" />), shown only while
///     <c>EnableStatsOnHeroTooltip</c> is on. Made from the game's description part, and sized as it sizes itself
///     (TooltipFeatureDescription.ComputeSize).
/// </summary>
internal sealed class HeroMapCardStats : TooltipFeature
{
    private const string TemplateName = "FinishingBusinessHeroCardStats";
    private const string TextName = "FbHeroCardStatsText";

    private static readonly StringBuilder Text = new();

    private bool _found;
    private GuiLabel _label;

    internal static GameObject MakeTemplate(Transform holder, TooltipFeatureDescription source)
    {
        if (!source.DescriptionLabel)
        {
            return null;
        }

        var root = HeroMapCardPartTools.Copy(source.gameObject, holder, TemplateName);
        var description = root.GetComponent<TooltipFeatureDescription>();

        description.DescriptionLabel.name = TextName;
        // the game's code would write the hero's own description into the label
        Object.DestroyImmediate(description);
        root.AddComponent<HeroMapCardStats>();

        return root;
    }

    public override void Bind(ITooltip tooltip)
    {
        FindParts();

        if (!_label ||
            !Main.Settings.EnableStatsOnHeroTooltip ||
            tooltip.DataProvider is not GuiCharacter { RulesetCharacterHero: { } hero })
        {
            gameObject.SetActive(false);

            return;
        }

        Text.Clear();
        HeroStatsText.AppendRows(Text, hero);
        _label.Text = Text.ToString().TrimEnd();
    }

    public override void ComputeSize()
    {
        if (!_label)
        {
            return;
        }

        var labelRect = _label.RectTransform;
        var preferred = _label.TMP_Text.GetPreferredValues(labelRect.rect.width, 0f);

        RectTransform.sizeDelta = new Vector2(RectTransform.rect.width,
            preferred.y + labelRect.offsetMin.y - labelRect.offsetMax.y);
    }

    private void FindParts()
    {
        if (_found)
        {
            return;
        }

        _found = true;
        _label = HeroMapCardPartTools.Find<GuiLabel>(transform, TextName);
    }
}
