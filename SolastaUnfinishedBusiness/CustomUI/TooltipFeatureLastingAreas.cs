using UnityEngine;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     The "Area effects here" part of a creature's tooltip: lists the lasting area effects covering the cells the
///     hovered creature occupies. It is part of the monster, hero and effect proxy tooltip classes, which other
///     screens use too (bestiary, character sheet, portraits); there, and for a creature in no area, it switches
///     itself off, which TooltipPanel.DelayedShow treats as a part of no height.
/// </summary>
internal sealed class TooltipFeatureLastingAreas : TooltipFeature
{
    // the text label of the description part this one was copied from
    private GuiLabel _label;

    public override void Bind(ITooltip tooltip)
    {
        var text = LastingAreaTooltip.BindCreatureSection(tooltip);

        if (string.IsNullOrEmpty(text))
        {
            gameObject.SetActive(false);

            return;
        }

        if (!_label)
        {
            _label = GetComponentInChildren<GuiLabel>(true);
        }

        if (!_label)
        {
            gameObject.SetActive(false);

            return;
        }

        _label.Text = text;
    }

    // the label's preferred height at its width plus its margins, as TooltipFeatureDescription.ComputeSize
    public override void ComputeSize()
    {
        if (!_label)
        {
            return;
        }

        var labelTransform = _label.RectTransform;
        var preferred = _label.TMP_Text.GetPreferredValues(labelTransform.rect.width, 0f);

        RectTransform.sizeDelta = new Vector2(
            RectTransform.rect.width,
            preferred.y + labelTransform.offsetMin.y - labelTransform.offsetMax.y);
    }
}
