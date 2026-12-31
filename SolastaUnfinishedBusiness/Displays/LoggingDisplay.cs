using SolastaUnfinishedBusiness.Api.ModKit;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Displays;

// The Logging tab, which gates the mod's additional logging. These switches only decide what gets recorded, never what
// happens in the game, so computers with different choices still play the same. As with every setting, a client in a
// multiplayer room uses the host's choices while there.
internal static class LoggingDisplay
{
    internal static void DisplayLogging()
    {
        UI.Label();
        UI.Label(Gui.Localize("ModUi/&LoggingHelp"));
        // the host decides the clients' logging, so they are warned
        UI.Label(Gui.Localize("ModUi/&LoggingHostWarning"));
        UI.Label();

        var toggle = MenuDraft.Shared.EnableAdditionalLogging;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableAdditionalLogging"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableAdditionalLogging = toggle;
        }

        if (!MenuDraft.Shared.EnableAdditionalLogging)
        {
            return;
        }

        UI.Label();

        toggle = MenuDraft.Shared.LogObjectIdRecords;
        if (UI.Toggle(Gui.Localize("ModUi/&LogObjectIdRecords"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.LogObjectIdRecords = toggle;
        }

        toggle = MenuDraft.Shared.LogStaleEffectChecks;
        if (UI.Toggle(Gui.Localize("ModUi/&LogStaleEffectChecks"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.LogStaleEffectChecks = toggle;
        }

        toggle = MenuDraft.Shared.LogPerception;
        if (UI.Toggle(Gui.Localize("ModUi/&LogPerception"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.LogPerception = toggle;
        }

        // what AI characters do with cells in a multiplayer battle, for comparing logs (AiMoveLogContext)
        toggle = MenuDraft.Shared.LogAiMoves;
        if (UI.Toggle(Gui.Localize("ModUi/&LogAiMoves"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.LogAiMoves = toggle;
        }

        // the travel encounter popup and what ends a game while it's up (issue 11, EncounterPopupContext)
        toggle = MenuDraft.Shared.LogEncounterPopup;
        if (UI.Toggle(Gui.Localize("ModUi/&LogEncounterPopup"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.LogEncounterPopup = toggle;
        }

        // the cells a push or pull goes through and what the areas there did (issue #29, ForcedMovementContext)
        toggle = MenuDraft.Shared.LogForcedMovement;
        if (UI.Toggle(Gui.Localize("ModUi/&LogForcedMovement"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.LogForcedMovement = toggle;
        }

        // each application of a once-per-turn area effect in battle, allowed or suppressed (issue #154,
        // AreaTurnLimitContext)
        toggle = MenuDraft.Shared.LogAreaTurnLimit;
        if (UI.Toggle(Gui.Localize("ModUi/&LogAreaTurnLimit"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.LogAreaTurnLimit = toggle;
        }

        // each lasting area shade granted, released or migrated, to compare the shades between players
        // (LastingAreaShades)
        toggle = MenuDraft.Shared.LogAreaShades;
        if (UI.Toggle(Gui.Localize("ModUi/&LogAreaShades"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.LogAreaShades = toggle;
        }

#if FB_DEVELOPMENT
        // development builds only: makes the next item command throw after it queued a bag, to check that a failed
        // command leaves nothing open (InventorySlotsContext.DevThrowInNextItemCommand); it switches itself off
        UI.Label();
        UI.Toggle(Gui.Localize("ModUi/&DevThrowInNextItemCommand"),
            ref Models.InventorySlotsContext.DevThrowInNextItemCommand, UI.AutoWidth());

        // development builds only: the next hand-over of an item to another hero is refused as if they couldn't carry
        // it (ItemHandOverContext.DevRefuseNextHandOver); it switches itself off
        UI.Label();
        UI.Toggle(Gui.Localize("ModUi/&DevRefuseNextHandOver"),
            ref Models.ItemHandOverContext.DevRefuseNextHandOver, UI.AutoWidth());

        // development builds only: simulated rests (the rest screen's recovery list) change the hero again as the
        // unpatched game does (RestPreviewContext.DevUnguardedPreviews); stays on until switched off
        UI.Label();
        UI.Toggle(Gui.Localize("ModUi/&DevUnguardedRestPreviews"),
            ref Models.RestPreviewContext.DevUnguardedPreviews, UI.AutoWidth());
#endif
    }
}
