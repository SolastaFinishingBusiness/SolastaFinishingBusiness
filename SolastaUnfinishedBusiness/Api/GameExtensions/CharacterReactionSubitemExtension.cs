using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Behaviors.Specific;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Api.GameExtensions;

internal static class CharacterReactionSubitemExtension
{
    internal static void BindWarcaster(
        [NotNull] this CharacterReactionSubitem instance,
        [NotNull] ReactionRequestWarcaster reactionRequest,
        int slotLevel,
        bool interactable,
        CharacterReactionSubitem.SubitemSelectedHandler subitemSelected)
    {
        var spellRepertoire = reactionRequest.ReactionParams.SpellRepertoire;
        var label = instance.label;
        var toggle = instance.toggle;
        var tooltip = GetOrMakeBackgroundTooltip(toggle.transform);

        string title;

        if (slotLevel == 0)
        {
            title = "Reaction/&WarcasterAttackTitle";

            if (tooltip)
            {
                tooltip.Disabled = false;
                if (reactionRequest.ReactionParams.attackMode?.sourceObject is RulesetItem weapon)
                {
                    ServiceRepository.GetService<IGuiWrapperService>()
                        .GetGuiItemDefinition(weapon.Name)
                        .SetupTooltip(tooltip, reactionRequest.Character.RulesetActor);
                }
                else
                {
                    tooltip.Content = "Reaction/&WarcasterAttackDescription";
                }
            }
        }
        else
        {
            var spell = spellRepertoire.KnownSpells[slotLevel - 1];

            title = spell.GuiPresentation.Title;

            if (tooltip)
            {
                tooltip.Disabled = false;
                ServiceRepository.GetService<IGuiWrapperService>()
                    .GetGuiSpellDefinition(spell.Name)
                    .SetupTooltip(tooltip, reactionRequest.Character.RulesetActor);
            }
        }

        label.Text = title;
        toggle.interactable = interactable;
        instance.canvasGroup.interactable = interactable;
        instance.SubitemSelected = subitemSelected;

        var rectTransform = toggle.GetComponent<RectTransform>();

        rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, 250);

        // Hide all slots
        var slotStatusTable = instance.slotStatusTable;

        for (var index = 0; index < slotStatusTable.childCount; ++index)
        {
            slotStatusTable.GetChild(index).gameObject.SetActive(false);
        }
    }

    internal static void BindSmite(
        [NotNull] this CharacterReactionSubitem instance,
        [NotNull] ReactionRequestSelectSmiteSpell reactionRequest,
        int slotLevel,
        bool interactable,
        CharacterReactionSubitem.SubitemSelectedHandler subitemSelected)
    {
        var label = instance.label;
        var toggle = instance.toggle;
        var tooltip = GetOrMakeBackgroundTooltip(toggle.transform);

        var smite = reactionRequest.Smites[slotLevel];
        var spell = smite.Spell;

        var title = spell.GuiPresentation.Title;

        if (tooltip)
        {
            tooltip.Disabled = false;
            ServiceRepository.GetService<IGuiWrapperService>()
                .GetGuiSpellDefinition(spell.Name)
                .SetupTooltip(tooltip, reactionRequest.Character.RulesetActor);
        }

        label.Text = title;
        toggle.interactable = interactable;
        instance.canvasGroup.interactable = interactable;
        instance.SubitemSelected = subitemSelected;

        var rectTransform = toggle.GetComponent<RectTransform>();

        rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, 250);

        // Hide all slots
        var slotStatusTable = instance.slotStatusTable;

        for (var index = 0; index < slotStatusTable.childCount; ++index)
        {
            slotStatusTable.GetChild(index).gameObject.SetActive(false);
        }
    }

    internal static void BindPowerBundle(
        [NotNull] this CharacterReactionSubitem instance,
        [NotNull] ReactionRequestSpendBundlePower reactionRequest,
        int slotLevel,
        bool interactable,
        CharacterReactionSubitem.SubitemSelectedHandler subitemSelected)
    {
        var spellRepertoire = reactionRequest.ReactionParams.SpellRepertoire;
        var label = instance.label;
        var toggle = instance.toggle;
        var tooltip = GetOrMakeBackgroundTooltip(toggle.transform);
        var spell = spellRepertoire.KnownSpells[slotLevel];
        var power = PowerBundle.GetPower(spell);

        if (!power)
        {
            return;
        }

        if (tooltip)
        {
            tooltip.Disabled = false;
            ServiceRepository.GetService<IGuiWrapperService>()
                .GetGuiPowerDefinition(power.Name)
                .SetupTooltip(tooltip, reactionRequest.Character.RulesetActor);
        }

        label.Text = power.GuiPresentation.Title;
        toggle.interactable = interactable;
        instance.canvasGroup.interactable = interactable;
        instance.SubitemSelected = subitemSelected;

        var rectTransform = toggle.GetComponent<RectTransform>();

        rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, 250);

        // Hide all slots
        var slotStatusTable = instance.slotStatusTable;

        for (var index = 0; index < slotStatusTable.childCount; ++index)
        {
            slotStatusTable.GetChild(index).gameObject.SetActive(false);
        }
    }

    internal static void BindSmiteSlot(
        [NotNull] this CharacterReactionSubitem instance,
        RulesetSpellRepertoire spellRepertoire,
        int slotLevel,
        string text,
        bool interactable,
        CharacterReactionSubitem.SubitemSelectedHandler subitemSelected)
    {
        if (slotLevel == 0)
        {
            text = "Action/&ActionTypeFreeOnceTitle";
            var toggle = instance.toggle;
            var rectTransform = toggle.GetComponent<RectTransform>();

            rectTransform.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, 100);

            var tooltip = GetOrMakeBackgroundTooltip(toggle.transform);
            if (tooltip != null)
            {
                tooltip.Disabled = false;
                tooltip.TooltipClass = GuiManager.DefaultTooltipClass;
                tooltip.Content = "Reaction/&ReactionDivineSmite2024SlotFreeDescription";
                tooltip.Context = null;
                tooltip.DataProvider = null;
            }
        }
        instance.Bind(spellRepertoire, slotLevel, text, interactable, subitemSelected);
    }

    // The original colour of each row's level numeral, put back when a row the pool reuses is bound for a level.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CharacterReactionSubitem, object>
        LabelColors = new();

    // Binds a slot level row, or the explicit pact slot row (PactChoiceContext): the pact row is bound as the pact
    // slot level, so the game makes its pips from that level's slots (CharacterReactionSubitem.Bind IL_002e-0095),
    // with the pact level's numeral (the game's text is the Roman numeral of the row's key) in the pact slots'
    // colour. Any other row gets its numeral's own colour back.
    internal static void BindSlotRow(
        [NotNull] this CharacterReactionSubitem instance,
        RulesetSpellRepertoire spellRepertoire,
        int slotLevel,
        string text,
        bool interactable,
        CharacterReactionSubitem.SubitemSelectedHandler subitemSelected,
        bool smiteSlot)
    {
        var pactRow = Models.PactChoiceContext.IsPactEntry(slotLevel);

        if (pactRow)
        {
            slotLevel = Models.PactChoiceContext.LevelOf(slotLevel);
            text = Gui.ToRoman(slotLevel);
        }

        if (smiteSlot)
        {
            instance.BindSmiteSlot(spellRepertoire, slotLevel, text, interactable, subitemSelected);
        }
        else
        {
            instance.Bind(spellRepertoire, slotLevel, text, interactable, subitemSelected);
        }

        if (pactRow)
        {
            instance.label.TMP_Text.color = Models.PactChoiceContext.PactSlotColor;
        }
    }

    // Puts back the colour a row's numeral had when first seen (before any pact slot row coloured it).
    internal static void ResetLabelColor([NotNull] this CharacterReactionSubitem instance)
    {
        var tmpText = instance.label.TMP_Text;

        if (!LabelColors.TryGetValue(instance, out var original))
        {
            original = tmpText.color;
            LabelColors.Add(instance, original);
        }

        tmpText.color = (Color)original;
    }

    private static GuiTooltip GetOrMakeBackgroundTooltip(Transform root)
    {
        var background = root.FindChildRecursive("Background");

        if (!background)
        {
            return null;
        }

        if (background.TryGetComponent<GuiTooltip>(out var tooltip))
        {
            return tooltip;
        }

        tooltip = background.gameObject.AddComponent<GuiTooltip>();
        tooltip.AnchorMode = TooltipDefinitions.AnchorMode.LEFT_CENTER;

        return tooltip;
    }
}
