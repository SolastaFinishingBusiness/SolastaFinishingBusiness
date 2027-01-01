using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class CharacterLevelUpScreenPatcher
{
    /// <summary>
    ///     The level up screen waiting for the acknowledgement of a Next Level started in a multiplayer game
    ///     (CharacterEditionScreenPatcher.OnFinishCbDone_Patch); null otherwise. Set on the computer that pressed
    ///     Next Level only, and cleared when that acknowledgement arrives.
    /// </summary>
    internal static CharacterLevelUpScreen PendingContinuation { get; set; }

    /// <summary>
    ///     The level up screen whose Next Level was pressed in a multiplayer game and whose finish acknowledgement
    ///     (CharacterEditionScreen.OnFinishCbDone) hasn't arrived yet; null otherwise. Set by
    ///     CharacterEditionScreenPatcher.OnFinishCb_Patch, read and cleared by its OnFinishCbDone_Patch.
    /// </summary>
    internal static CharacterLevelUpScreen PendingFinish { get; set; }

    /// <summary>
    ///     True while NetworkingManager.ExecuteAllLocalActionReceivedCallbacks runs. The game calls it only from
    ///     OnLeftRoom and OnDisconnected, and it invokes every pending command acknowledgement, whether or not its
    ///     command has run, then forgets them all.
    /// </summary>
    internal static bool InConnectionLossDrain { get; private set; }

    /// <summary>
    ///     True while the level-up open on this computer has sent an AssignClassLevel command that no
    ///     UnassignLastClassLevel command has undone. It follows the order the commands are sent in, not when they
    ///     run, so it is also right while a command is on its way to the other computers.
    /// </summary>
    /// <remarks>
    ///     CharacterStageLevelGainsPanel.EnterStage assigns the level and its CancelStage (Back) undoes it. That
    ///     panel's RefreshCharacter sends an undo and a new assignment together, which changes nothing here.
    /// </remarks>
    internal static bool HasPendingClassLevel { get; set; }

    /// <summary>
    ///     Removes the hero from this computer's list of heroes currently leveling up (CharacterBuildingManager), for
    ///     a Next Level that ends without its next level. Uses the service from the repository rather than the
    ///     screen's cached one, which CharacterEditionScreen.Unload clears (IL_0008). Removing a hero not in the list
    ///     does nothing.
    /// </summary>
    internal static void LiftLevelingUpReservation(RulesetCharacterHero hero)
    {
        if (hero == null)
        {
            return;
        }

        ServiceRepository.GetService<ICharacterBuildingService>()?.RemoveHeroFromCurrentlyLevelingUp(hero);
    }

    /// <summary>
    ///     Cancel only undoes a class level, and its subclass, if this level-up has assigned one.
    /// </summary>
    /// <remarks>
    ///     The game sends both undo commands (IL_001a, IL_0026) every time, as its own level-up starts by assigning
    ///     the level. With the multiclass class panel first, no level is assigned until the player goes past it, and
    ///     the undo commands would remove the hero's last finished level. The computer that is leveling the hero
    ///     ignores them on that panel (IsClassSelectionStage), but that flag isn't set on the other computers.
    ///     The rest of the method is unchanged, including the acknowledgement that closes the screen, which belongs
    ///     to the CleanHeroBuildingData command sent last.
    ///     An Update Hero session skips the whole method (Prefix), as it assigned no level and has no building data.
    /// </remarks>
    [HarmonyPatch(typeof(CharacterLevelUpScreen), nameof(CharacterLevelUpScreen.DoAbort))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class DoAbort_Patch
    {
        /// <summary>
        ///     Ends an Update Hero session in place of the level up's abort.
        /// </summary>
        /// <remarks>
        ///     The game's abort removes the hero's last subclass and class level and cleans its building data through
        ///     building commands (IL_001a-008d). A session gained no level and has no building data, so none of that
        ///     may run. Reached from the screen leaving the game for the main menu (RuntimeStateChanged); Cancel and
        ///     Escape go through OnAbortCb.
        /// </remarks>
        [UsedImplicitly]
        public static bool Prefix([NotNull] CharacterLevelUpScreen __instance)
        {
            if (!HeroUpdateSession.Owns(__instance))
            {
                return true;
            }

            HeroUpdateSession.Close(true);

            return false;
        }

        private static void UnassignLastSubclass(
            IHeroBuildingCommandService service, RulesetCharacterHero hero, bool onlyIfCurrentLevel)
        {
            if (HasPendingClassLevel)
            {
                service.UnassignLastSubclass(hero, onlyIfCurrentLevel);
            }
        }

        private static void UnassignLastClassLevel(IHeroBuildingCommandService service, RulesetCharacterHero hero)
        {
            if (HasPendingClassLevel)
            {
                service.UnassignLastClassLevel(hero);
            }
        }

        [NotNull]
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var unassignSubclass = AccessTools.Method(
                typeof(IHeroBuildingCommandService), nameof(IHeroBuildingCommandService.UnassignLastSubclass));
            var unassignClassLevel = AccessTools.Method(
                typeof(IHeroBuildingCommandService), nameof(IHeroBuildingCommandService.UnassignLastClassLevel));

            return instructions
                .ReplaceCalls(unassignSubclass, "CharacterLevelUpScreen.DoAbort.UnassignLastSubclass",
                    new CodeInstruction(OpCodes.Call,
                        new Action<IHeroBuildingCommandService, RulesetCharacterHero, bool>(UnassignLastSubclass)
                            .Method))
                .ReplaceCalls(unassignClassLevel, "CharacterLevelUpScreen.DoAbort.UnassignLastClassLevel",
                    new CodeInstruction(OpCodes.Call,
                        new Action<IHeroBuildingCommandService, RulesetCharacterHero>(UnassignLastClassLevel)
                            .Method));
        }
    }

    [HarmonyPatch(typeof(CharacterLevelUpScreen), nameof(CharacterLevelUpScreen.OnInitiateLevelUpInGameDone))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnInitiateLevelUpInGameDone_Patch
    {
        /// <summary>
        ///     Shows a Next Level editor only if its LevelUpCharacter command has really run.
        /// </summary>
        /// <remarks>
        ///     The acknowledgement normally arrives once the command has run on this computer, which creates the
        ///     hero's building data (RulesetCharacterHero.buildingData, cleared by CleanHeroBuildingData when the
        ///     previous level was finished). Leaving the room or losing the connection (InConnectionLossDrain) also
        ///     invokes it, whether or not the command has run. If the command has run, the game's method shows the
        ///     editor as it does for a first level-up's acknowledgement in that drain, and cancelling it there undoes
        ///     only the new level. If it hasn't, the editor would open on missing building data and throw, so with no
        ///     building data, an unloaded screen (no cached building service) or the game gone, the hidden editor stays hidden and the screen it was opened from is
        ///     brought back while a game still exists. The hero's leveling-up reservation, kept across both levels
        ///     (OnFinishCb skips RemoveHeroFromCurrentlyLevelingUp for Next Level), is lifted on this computer, as
        ///     no finish or cancel will lift it now. The level finished before is complete and stays. The first
        ///     level-up's acknowledgement (no pending Next Level) keeps the game's behaviour.
        /// </remarks>
        [UsedImplicitly]
        public static bool Prefix([NotNull] CharacterLevelUpScreen __instance)
        {
            // a start the freeze of a failed Update Hero refused at its execution (CharacterBuildingManagerPatcher.
            // LevelUpCharacter_Patch) is read once here, the result recorded for that start, never the freeze itself:
            // a freeze ordered after an accepted level-up doesn't strand its editor
            var refused = HeroUpdateOutcomes.ConsumeRefusedLevelUp(__instance.currentHero);

            if (PendingContinuation != __instance)
            {
                return !refused || KeepRefusedEditorClosed(__instance);
            }

            PendingContinuation = null;

            var hero = __instance.currentHero;

            if (Gui.Game && __instance.CharacterBuildingService != null && hero is { buildingData: not null })
            {
                return true;
            }

            Main.Info("Next Level: the level up command didn't run (room left or game gone); the editor stays closed");

            LiftLevelingUpReservation(hero);

            __instance.currentHero = null;

            if (Gui.Game && __instance.CharacterBuildingService != null)
            {
                __instance.RestoreOriginScreen();
            }

            return false;
        }

        //PATCH: the level up is no longer on its way (MULTIPLAYER). GuiPanel.Show makes the screen Visible before it
        //builds its stages, so from here its visibility alone keeps a host's settings change waiting. A finalizer
        //also runs when the prefix keeps the screen closed or the game's method throws
        [UsedImplicitly]
        public static void Finalizer()
        {
            MultiplayerSessionContext.LevelUpStarting = false;
        }
    }

    /// <summary>
    ///     A first level-up whose LevelUpCharacter the freeze refused: no level was started, so the editor stays
    ///     hidden and the screen it was opened from comes back usable. The rest screen's kept state, which
    ///     FunctorLevelUp sets before sending (IL_004B-004E) and only a return from the editor resets
    ///     (RestModal.OnBeginShow IL_014D-0172), is cleared so the rest screen shows afresh. Returns false.
    /// </summary>
    private static bool KeepRefusedEditorClosed(CharacterLevelUpScreen screen)
    {
        Main.Info($"[HeroUpdate] {screen.currentHero?.Name}: refused level-up, the editor stays closed");

        screen.currentHero = null;

        if (Gui.GuiService.GetScreen<RestModal>() is { } restModal && restModal)
        {
            restModal.KeepCurrentState = false;
        }

        if (Gui.Game && screen.CharacterBuildingService != null)
        {
            screen.RestoreOriginScreen();
        }

        return false;
    }

    [HarmonyPatch(typeof(NetworkingManager), nameof(NetworkingManager.ExecuteAllLocalActionReceivedCallbacks))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ExecuteAllLocalActionReceivedCallbacks_Patch
    {
        [UsedImplicitly]
        public static void Prefix()
        {
            InConnectionLossDrain = true;
        }

        // A finalizer, so the flag is cleared even when an acknowledgement throws
        [UsedImplicitly]
        public static void Finalizer()
        {
            InConnectionLossDrain = false;
        }
    }

    [HarmonyPatch(typeof(CharacterLevelUpScreen), nameof(CharacterLevelUpScreen.OnEndHide))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnEndHide_Patch
    {
        //PATCH: an Update Hero session's hide doesn't release building data it doesn't have, and puts the level up's
        //stages back afterwards (HeroUpdateSession)
        [UsedImplicitly]
        public static void Prefix([NotNull] CharacterLevelUpScreen __instance)
        {
            HeroUpdateSession.OnScreenHiding(__instance);
        }

        // a finalizer, so the level up's stages come back even if the hide throws
        [UsedImplicitly]
        public static void Finalizer([NotNull] CharacterLevelUpScreen __instance)
        {
            HeroUpdateSession.OnScreenHidden(__instance);
        }
    }

    [HarmonyPatch(typeof(CharacterLevelUpScreen), nameof(CharacterLevelUpScreen.NextButtonDescription))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class NextButtonDescription_Patch
    {
        [UsedImplicitly]
        public static void Postfix([NotNull] CharacterLevelUpScreen __instance, ref string __result)
        {
            //PATCH: an Update Hero session's Next tooltip speaks of updating the hero, not of a level up step.
            //CharacterEditionScreen.RefreshStageButtons builds both the mouse and the controller Next tooltips from
            //this text, adding the stage's failure reason to it when Next is disabled.
            if (HeroUpdateSession.Owns(__instance))
            {
                __result = Gui.Localize("ModUi/&HeroUpdateNextDescription");
            }
        }
    }

    [HarmonyPatch(typeof(CharacterLevelUpScreen), nameof(CharacterLevelUpScreen.InitiateLevelUpInGame))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class InitiateLevelUpInGame_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(
            [NotNull] CharacterLevelUpScreen __instance,
            RulesetCharacterHero hero,
            ref bool canUnlearn)
        {
            //PATCH: the level up screen is held by one user at a time; an open Update Hero session refuses a level up
            //and one still opening is given up (HeroUpdateSession.OnLevelUpStarting)
            if (!HeroUpdateSession.OnLevelUpStarting(__instance, hero))
            {
                return false;
            }

            //PATCH: TA made it so that if you level up more than 1 level without closing level up screen
            //(like when starting PoI with low level party) then you can't unlearn spells or invocations.
            //This change removes that limitation.
            if (Main.Settings.DisableStreamlinedMultiLevelUp)
            {
                canUnlearn = true;
            }

            //PATCH: in an online room the level up command runs a few ticks after it is sent, and only its
            //acknowledgement (OnInitiateLevelUpInGameDone) shows the screen. A host's settings change must not start
            //in between. Set before sending, as a local command service acknowledges inside this method
            if (MultiplayerSessionContext.IsOnlineRoom)
            {
                MultiplayerSessionContext.LevelUpStarting = true;
            }

            return true;
        }

        // A command that couldn't be sent has no acknowledgement to clear the mark
        [UsedImplicitly]
        public static void Finalizer(Exception __exception)
        {
            if (__exception != null)
            {
                MultiplayerSessionContext.LevelUpStarting = false;
            }
        }
    }
}
