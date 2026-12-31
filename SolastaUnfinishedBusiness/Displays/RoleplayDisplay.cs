using SolastaUnfinishedBusiness.Api.ModKit;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Displays;
internal static class RoleplayDisplay
{
    internal static void DisplayRoleplaySettings()
    {
        bool toggle = false;
        UI.Label();
        UI.Label(Gui.Localize("ModUI/&RoleplaySettingsDescription"));
        UI.Label();
        toggle = MenuDraft.Shared.EnableCriticalHitsMissesAt10;
        if (UI.Toggle(Gui.Localize("ModUI/&EnableCriticalHitsMissesAt10"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableCriticalHitsMissesAt10 = toggle;
        }

        toggle = MenuDraft.Shared.ModifyJumpRulesForArmorAndEncumberance;
        if (UI.Toggle(Gui.Localize("ModUI/&ModifyJumpRulesForArmorAndEncumberance"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.ModifyJumpRulesForArmorAndEncumberance = toggle;
        }

        toggle = MenuDraft.Shared.EnableDamageOnFailedJumpCheck;
        if (UI.Toggle(Gui.Localize("ModUI/&EnableDamageOnFailedJumpCheck"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableDamageOnFailedJumpCheck = toggle;
        }

        toggle = MenuDraft.Shared.ModifyThrowingRulesForStrength;
        if (UI.Toggle(Gui.Localize("ModUI/&ModifyThrowingRulesForStrength"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.ModifyThrowingRulesForStrength = toggle;
        }

        toggle = MenuDraft.Shared.StealthBreaksWhenMoving;
        if (UI.Toggle(Gui.Localize("ModUi/&StealthBreaksWhenMoving"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.StealthBreaksWhenMoving = toggle;
        }

        toggle = MenuDraft.Shared.StealthRollForBreak;
        if (UI.Toggle(Gui.Localize("ModUi/&StealthRollForBreak"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.StealthRollForBreak = toggle;
        }

        toggle = MenuDraft.Shared.EnableChanceToPerceiveCloseRange;
        if (UI.Toggle(Gui.Localize("ModUI/&EnableChanceToPerceiveCloseRange"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableChanceToPerceiveCloseRange = toggle;
        }
    }
}
