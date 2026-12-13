using System.Text;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     The rows of a hero's adventure statistics (hit accuracy, critical hits, damage dealt and the like) as text,
///     one row per line, each title in bold when asked for. Shared by the initiative bar's hero tooltip and the hero
///     card on the map.
/// </summary>
internal static class HeroStatsText
{
    internal static void AppendRows(StringBuilder sb, RulesetCharacterHero hero, bool boldTitles = true)
    {
        var open = boldTitles ? "<b>" : string.Empty;
        var close = boldTitles ? "</b>" : string.Empty;

        var totalAttacks = (float)hero.successfulAttacks + hero.failedAttacks;
        var hitAccuracy = totalAttacks > 0 ? hero.successfulAttacks / totalAttacks : 0;

        sb.AppendLine($"{open}{Gui.Localize("Modal/&StatHitAccuracyTitle")}{close} {hitAccuracy:P2}");
        sb.AppendLine($"{open}{Gui.Localize("Modal/&StatCriticalHitsTitle")}{close} {hero.criticalHits:N0}");
        sb.AppendLine($"{open}{Gui.Localize("Modal/&StatCriticalFailuresTitle")}{close} {hero.criticalFailures:N0}");
        sb.AppendLine($"{open}{Gui.Localize("Modal/&StatInflictedDamageTitle")}{close} {hero.inflictedDamage:N0}");
        sb.AppendLine($"{open}{Gui.Localize("Modal/&StatSlainEnemiesTitle")}{close} {hero.slainEnemies:N0}");
        sb.AppendLine($"{open}{Gui.Localize("Modal/&StatSustainedInjuriesTitle")}{close} {hero.sustainedInjuries:N0}");
        sb.AppendLine($"{open}{Gui.Localize("Modal/&StatRestoredHealthTitle")}{close} {hero.restoredHealth:N0}");
        sb.AppendLine(
            $"{open}{Gui.Localize("Modal/&StatUsedMagicAndPowersTitle")}{close} {hero.usedMagicAndPowers:N0}");
        sb.AppendLine($"{open}{Gui.Localize("Modal/&StatKnockOutsTitle")}{close} {hero.knockOuts:N0}");
        // the plain cell count, as on the game's end-of-adventure screen (HeroStatsColumn.Bind) and as this row's title says.
        sb.AppendLine($"{open}{Gui.Localize("Modal/&StatTravelledCellsTitle")}{close} {hero.travelledCells:N0}");
    }
}
