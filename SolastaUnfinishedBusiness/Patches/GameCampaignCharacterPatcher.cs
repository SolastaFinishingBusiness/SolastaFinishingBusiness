using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GameCampaignCharacterPatcher
{
    //PATCH: a spell cast while travelling on the world map (Goodberry, Create Food) is made at the lowest level something
    // pays (SharedSpellsContext.LowestLegalCastLevel). The game makes it at the spell's own level (IL_000e-0015)
    // after a check that accepts any slot of that level or higher (RulesetSpellRepertoire.CanCastSpellOfLevel), so
    // with only a higher slot left (a slot a Sorcerer made, for example) it would cast at a level nothing pays.
    [HarmonyPatch(typeof(GameCampaignCharacter), nameof(GameCampaignCharacter.CastSpell))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CastSpell_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var codes = instructions.ToList();
            var spellLevel = typeof(SpellDefinition).GetProperty(nameof(SpellDefinition.SpellLevel))!.GetGetMethod();
            var myLevel = new Func<int, RulesetSpellRepertoire, SpellDefinition, int>(
                SharedSpellsContext.LowestLegalCastLevel).Method;
            var index = codes.FindIndex(x => x.Calls(spellLevel));

            if (index < 0)
            {
                Main.Error("Harmony patch GameCampaignCharacter.CastSpell: SpellLevel read not found");

                return codes;
            }

            // level, then the spell list (argument 2) and the spell (argument 1)
            codes.InsertRange(index + 1, [
                new CodeInstruction(OpCodes.Ldarg_2),
                new CodeInstruction(OpCodes.Ldarg_1),
                new CodeInstruction(OpCodes.Call, myLevel)
            ]);

            return codes;
        }
    }

    [HarmonyPatch(typeof(GameCampaignCharacter), nameof(GameCampaignCharacter.EngageRest))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class EngageRest_Patch
    {
        [UsedImplicitly]
        public static bool Prefix([NotNull] GameCampaignCharacter __instance, RestType restType)
        {
            //PATCH: terminates effects correctly on world travel
            // call `RefreshEffectsForRest` instead of `ApplyRestForConditions` for heroes
            // this makes powers and spells that last until rest properly terminate on rest during world travel
            if (__instance.RulesetCharacter is not RulesetCharacterHero hero)
            {
                return true;
            }

            hero.RefreshEffectsForRest(restType);
            return false;
        }
    }
}
