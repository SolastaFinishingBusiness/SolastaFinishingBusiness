using System.Diagnostics.CodeAnalysis;
using HarmonyLib;
using JetBrains.Annotations;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class GraphicsLocationSeeThroughManagerPatcher
{
    [HarmonyPatch(typeof(GraphicsLocationSeeThroughManager),
        nameof(GraphicsLocationSeeThroughManager.CharacterSelectionChange))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class CharacterSelectionChange_Patch
    {
        //BUGFIX: loading a save hangs after the player played an enemy's turn (EnableEnemiesControlledByPlayer) and
        // that enemy was killed later. A selected ally gets an outline that shows through walls. The game takes it off
        // again only if the creature is still an ally when it is deselected, but the enemy has changed back by then.
        // The outline is destroyed with the enemy and stays in the game's list, and clearing that list stops the
        // unloading of the location with an error. So a deselected creature loses its outline whatever its side is.
        // Does nothing for one that has none, or that the game has handled already
        [UsedImplicitly]
        public static void Postfix(
            GraphicsLocationSeeThroughManager __instance,
            GameLocationCharacterSelection.SelectionChangeMode mode,
            GameLocationCharacter character)
        {
            if (mode == GameLocationCharacterSelection.SelectionChangeMode.Remove &&
                ServiceRepository.GetService<IWorldLocationEntityFactoryService>()
                    .TryFindWorldCharacter(character, out var worldLocationCharacter))
            {
                __instance.RemoveSeeThroughElement(worldLocationCharacter);
            }
        }
    }
}
