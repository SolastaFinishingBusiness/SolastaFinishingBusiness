using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class SpellBoxPatcher
{
    [HarmonyPatch(typeof(SpellBox), nameof(SpellBox.Bind))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Bind_Patch
    {
        [UsedImplicitly]
        public static void Prefix(
            ref bool autoPrepared,
            ref bool extraSpell,
            ref string tag,
            out string __state)
        {
            // The class or subclass tag of this call, handed to its Postfix through Harmony's per-call state
            __state = null;

            if (string.IsNullOrEmpty(tag))
            {
                return;
            }

            //PATCH: show actual class/subclass name in the multiclass tag during spell selection on level up
            if (tag.StartsWith(LevelUpHelper.ExtraClassTag)
                || tag.StartsWith(LevelUpHelper.ExtraSubclassTag))
            {
                //store original extra tag and reset both - actual texts would be handled on Postfix for this case
                __state = tag;
                autoPrepared = false;
                extraSpell = false;
                return;
            }

            //PATCH: if extra spell tag has no translation, but auto prepared translation for same tag exists - use that one.
            if (TranslatorContext.HasTranslation($"Screen/&{tag}ExtraSpellTitle")
                || !TranslatorContext.HasTranslation($"Screen/&{tag}SpellTitle"))
            {
                return;
            }

            autoPrepared = true;
            extraSpell = false;
        }

        [UsedImplicitly]
        public static void Postfix(SpellBox __instance, string __state)
        {
            //PATCH: show actual class/subclass name in the multiclass tag during spell selection on level up
            if (string.IsNullOrEmpty(__state))
            {
                return;
            }

            var parts = __state.Split('|');

            if (parts.Length != 2)
            {
                return;
            }

            var type = parts[0];
            var name = parts[1];

            const string CLASS_FORMAT = "Screen/&ClassExtraSpellDescriptionFormat";
            const string SUBCLASS_FORMAT = "Screen/&SubclassClassExtraSpellDescriptionFormat";

            // The game's SpellBox.Bind wrote the raw tag (e.g. "@Class|Wizard") as the box's origin label, as the Prefix
            // cleared both label flags; the label and its tooltip are replaced with the class or subclass title here.
            // An unknown definition leaves the game's text.
            switch (type)
            {
                case LevelUpHelper.ExtraClassTag when
                    DatabaseHelper.TryGetDefinition<CharacterClassDefinition>(name, out var classDef):
                    name = classDef.FormatTitle();
                    __instance.autoPreparedTitle.Text = name;
                    __instance.autoPreparedTooltip.Content = Gui.Format(CLASS_FORMAT, name);
                    break;

                case LevelUpHelper.ExtraSubclassTag when
                    DatabaseHelper.TryGetDefinition<CharacterSubclassDefinition>(name, out var subDef):
                    name = subDef.FormatTitle();
                    __instance.autoPreparedTitle.Text = name;
                    __instance.autoPreparedTooltip.Content = Gui.Format(SUBCLASS_FORMAT, name);
                    break;
            }
        }
    }
}
