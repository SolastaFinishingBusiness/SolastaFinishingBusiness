using JetBrains.Annotations;

namespace SolastaUnfinishedBusiness.Api.GameExtensions;

internal static class GameLocationActionManagerExtensions
{
    // The action chain a character is running, if any. The game keeps an entry in actionChainByCharacter for every
    // character, and that entry is null whenever the character runs no chain: CharacterCreated adds it as null
    // (TryAdd(character, null)) and TerminateChain sets it back to null. TryGetValue alone therefore succeeds for an idle
    // character and hands out a null slot; this succeeds only when a chain is actually running.
    internal static bool TryGetRunningActionChain(
        [CanBeNull] this GameLocationActionManager manager,
        [CanBeNull] GameLocationCharacter character,
        out GameLocationActionManager.ActionChainSlot slot)
    {
        slot = null;

        return manager?.actionChainByCharacter != null &&
               character != null &&
               manager.actionChainByCharacter.TryGetValue(character, out slot) &&
               slot != null;
    }
}
