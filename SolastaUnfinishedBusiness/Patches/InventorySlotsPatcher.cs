using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

// Patches for InventorySlotsContext that aren't on RulesetContainer itself (those are in RulesetContainerPatcher).
[UsedImplicitly]
public static class InventorySlotsPatcher
{
    //PATCH: the game's own fit of the bags queued by item changes (equip, release, stack change), run from its fixed
    // update, is marked while it runs so those fits are known as "deferred"
    [HarmonyPatch(typeof(RulesetItemFactoryManager), nameof(RulesetItemFactoryManager.UpdateImpl))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RulesetItemFactoryManager_UpdateImpl
    {
        [UsedImplicitly]
        public static void Prefix()
        {
            InventorySlotsContext.EnterCaller(InventorySlotsContext.SourceDeferred);
        }

        // a finalizer, so the mark is taken off when a fit throws too
        [UsedImplicitly]
        public static void Finalizer()
        {
            InventorySlotsContext.ExitCaller(InventorySlotsContext.SourceDeferred);
        }
    }

    //PATCH: a bag queued for the game's deferred fit while an item command or the action manager's update runs is also
    // noted for the fit the mod makes when that command or update ends (multiplayer). The game's own queuing goes on
    // unchanged.
    [HarmonyPatch(typeof(RulesetItemFactoryManager), nameof(RulesetItemFactoryManager.DeferredFitSlotsToContent))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RulesetItemFactoryManager_DeferredFitSlotsToContent
    {
        [UsedImplicitly]
        public static void Prefix(RulesetContainer container)
        {
            InventorySlotsContext.NoteDeferredFit(container);
        }
    }

    //PATCH: the network coroutine of each command that can change a bag (InventorySlotsContext.ItemCommands) is
    // bracketed, so the bags it queued are fitted when it ends, at the same point on every computer.
    // The coroutines are compiler-made classes nested in NetworkingManager, named "<EquipItemAsync>d__427" and the
    // like; they are found by the name's first part, as the number can change with a game update. One that isn't
    // found is reported in the mod's log and left unpatched: its bags are then fitted by the game's deferred fit, as
    // without the mod.
    [HarmonyPatch]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class NetworkingManager_ItemCommands
    {
        // each patched MoveNext's command name, as Harmony hands the patch only the method
        private static readonly Dictionary<MethodBase, string> Names = [];

        [UsedImplicitly]
        public static IEnumerable<MethodBase> TargetMethods()
        {
            var nested = typeof(NetworkingManager).GetNestedTypes(AccessTools.all);

            foreach (var name in InventorySlotsContext.ItemCommands)
            {
                var prefix = $"<{name}Async>d__";
                var type = nested.FirstOrDefault(x => x.Name.StartsWith(prefix));
                var method = type == null ? null : AccessTools.DeclaredMethod(type, "MoveNext");

                if (method == null)
                {
                    Main.Error($"inventory slots: no network coroutine found for the {name} command; " +
                               "its bags keep the game's deferred fit");

                    continue;
                }

                Names[method] = name;

                yield return method;
            }
        }

        [UsedImplicitly]
        public static void Prefix(MethodBase __originalMethod)
        {
            InventorySlotsContext.EnterCommand(
                Names.TryGetValue(__originalMethod, out var name) ? name : __originalMethod.DeclaringType?.Name);
        }

        // A finalizer, not a postfix: it runs when the command throws too, so a failed command can't leave itself
        // marked as running. It hands the exception on unchanged.
        [UsedImplicitly]
        public static void Finalizer()
        {
            InventorySlotsContext.ExitScope();
        }
    }

    //PATCH: the action manager's update is bracketed like an item command, so a bag queued by a character action's
    // step (an item given by a spell or power effect) is fitted when that update ends, inside the same call that
    // changed the bag, instead of at the item factory's own later update (multiplayer; see InventorySlotsContext).
    // UpdateImpl is the one method that advances the characters' actions.
    [HarmonyPatch(typeof(GameLocationActionManager), nameof(GameLocationActionManager.UpdateImpl))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class GameLocationActionManager_UpdateImpl
    {
        [UsedImplicitly]
        public static void Prefix()
        {
            InventorySlotsContext.EnterActionUpdate();
        }

        // A finalizer, so the update is marked as over when an action's step throws too; it runs after the other
        // patches' postfixes of this method, whose item changes are therefore covered as well.
        [UsedImplicitly]
        public static void Finalizer()
        {
            InventorySlotsContext.ExitScope();
        }
    }

    //PATCH: a tick reset drops the pending command coroutines; anything noted for a command is dropped with them
    [HarmonyPatch(typeof(NetworkingManager), nameof(NetworkingManager.ResetTick))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class NetworkingManager_ResetTick
    {
        [UsedImplicitly]
        public static void Prefix()
        {
            InventorySlotsContext.DiscardCommand();
        }
    }
}
