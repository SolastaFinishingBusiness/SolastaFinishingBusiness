using System.Text;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     The rows of a hero's adventure statistics (hit accuracy, critical hits, damage dealt and the like) as rich
///     text, one row per line with its title in bold. Shared by the initiative bar's hero tooltip and the hero card
///     on the map.
/// </summary>
internal static class HeroStatsText
{
    internal static void AppendRows(StringBuilder sb, RulesetCharacterHero hero)
    {
        var totalAttacks = (float)hero.successfulAttacks + hero.failedAttacks;
        var hitAccuracy = totalAttacks > 0 ? hero.successfulAttacks / totalAttacks : 0;

        sb.AppendLine($"<b>{Gui.Localize("Modal/&StatHitAccuracyTitle")}</b> {hitAccuracy:P2}");
        sb.AppendLine($"<b>{Gui.Localize("Modal/&StatCriticalHitsTitle")}</b> {hero.criticalHits:N0}");
        sb.AppendLine($"<b>{Gui.Localize("Modal/&StatCriticalFailuresTitle")}</b> {hero.criticalFailures:N0}");
        sb.AppendLine($"<b>{Gui.Localize("Modal/&StatInflictedDamageTitle")}</b> {hero.inflictedDamage:N0}");
        sb.AppendLine($"<b>{Gui.Localize("Modal/&StatSlainEnemiesTitle")}</b> {hero.slainEnemies:N0}");
        sb.AppendLine($"<b>{Gui.Localize("Modal/&StatSustainedInjuriesTitle")}</b> {hero.sustainedInjuries:N0}");
        sb.AppendLine($"<b>{Gui.Localize("Modal/&StatRestoredHealthTitle")}</b> {hero.restoredHealth:N0}");
        sb.AppendLine($"<b>{Gui.Localize("Modal/&StatUsedMagicAndPowersTitle")}</b> {hero.usedMagicAndPowers:N0}");
        sb.AppendLine($"<b>{Gui.Localize("Modal/&StatKnockOutsTitle")}</b> {hero.knockOuts:N0}");
        // the plain cell count, as on the game's end-of-adventure screen (HeroStatsColumn.Bind) and as this row's title says.
        sb.AppendLine($"<b>{Gui.Localize("Modal/&StatTravelledCellsTitle")}</b> {hero.travelledCells:N0}");
    }
}
