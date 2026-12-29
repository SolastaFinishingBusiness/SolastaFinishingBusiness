using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.CustomUI;
using UnityEngine.UI;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class TooltipFeaturePrerequisitesPatcher
{
    [HarmonyPatch(typeof(TooltipFeaturePrerequisites), nameof(TooltipFeaturePrerequisites.Bind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Bind_Patch
    {
        // When the tooltip's provider asks for it (CustomTooltipProvider.PrerequisitesAtDescriptionSize), the
        // prerequisites text the game has just set is drawn at the font size of the same tooltip's description label
        // instead of the prerequisites label's own larger size. Only the text gets a TextMeshPro size tag, not the
        // label, and Bind sets the text again every time, so other tooltips that reuse the label are unaffected.
        [UsedImplicitly]
        public static void Postfix(TooltipFeaturePrerequisites __instance, ITooltip tooltip)
        {
            if (tooltip?.DataProvider is not CustomTooltipProvider { PrerequisitesAtDescriptionSize: true })
            {
                return;
            }

            var value = __instance.prerequisitesValue.TMP_Text;
            var description = __instance.GetComponentInParent<TooltipPanel>()?
                .GetComponentInChildren<TooltipFeatureDescription>(true)?.DescriptionLabel?.TMP_Text;

            if (!description || string.IsNullOrEmpty(value.text))
            {
                return;
            }

            // the size in points with an invariant decimal point, as TextMeshPro's size tag reads it
            var size = description.fontSize.ToString(System.Globalization.CultureInfo.InvariantCulture);

            value.text = $"<size={size}>{value.text}</size>";
            LayoutRebuilder.ForceRebuildLayoutImmediate(__instance.RectTransform);
        }
    }
}
