using System.Linq;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.CustomUI;

// Asks the player who controls a hero using spell points to confirm a slot recovery (Arcane Recovery and the
// like). The game's own recovery window picks slots; with spell points there is nothing to pick, only the points
// the recovery gives.
internal static class SpellPointsRecoveryPrompt
{
    // "powerName" is the recovery power that was used, "slotsCapital" and "maxSlotLevel" its limits.
    internal static void Show(
        RulesetCharacterHero hero, string powerName, RulesetSpellRepertoire repertoire, int slotsCapital,
        int maxSlotLevel)
    {
        var grantLevel = SpellPointsContext.GetRecoveryGrantLevel(repertoire, slotsCapital, maxSlotLevel);
        var grant = SpellPointsContext.GetRecoveryGrant(repertoire, grantLevel);
        var usablePower = hero.UsablePowers.FirstOrDefault(x => x.PowerDefinition.Name == powerName);
        var commandService = ServiceRepository.GetService<IMagicCommandService>();

        Gui.GuiService.ShowMessage(
            MessageModal.Severity.Informative1,
            usablePower?.PowerDefinition.GuiPresentation.Title ?? "Screen/&SpellPointsRecoveredTitle",
            // shows the points the pool will gain, which is less than the recovery's worth near the maximum
            Gui.Localize("Screen/&SpellPointsRecoveredTitle") + ": " +
            Gui.Format("Screen/&SpellAlternatePointsCostTooltip", grant.ToString()),
            "Message/&MessageOkTitle",
            "Message/&MessageCancelTitle",
            // The level to pay for travels with the command, which every computer runs.
            () => commandService.RecoverSpellSlots(hero, repertoire, SpellPointsContext.EncodeRecovery(grantLevel)),
            // Declining gives the power's use back, as cancelling the game's recovery window does.
            () =>
            {
                if (usablePower != null)
                {
                    commandService.RepayPowerUse(hero, usablePower.PowerDefinition.Name);
                }
            });
    }
}
