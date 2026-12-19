namespace SolastaUnfinishedBusiness.Models;

/// <summary>
/// Decides the "Final damage output" line at the bottom of a combat log damage hover. Kept free of game types so the
/// headless checks can compile it.
/// </summary>
internal static class DamageHoverFinal
{
    /// <summary>
    /// The value the hover's "Nominal damage output" line shows. The game writes the roll's dice plus modifier when
    /// the line has roll info, and the logged damage itself when it has none; once the mod has rebuilt the line from
    /// the recorded starting value, that value is what is shown.
    /// </summary>
    internal static int ShownNominal(bool hasRollInfo, int rollTotal, int damage, bool rebuilt, int recordedNominal)
    {
        if (rebuilt)
        {
            return recordedNominal;
        }

        return hasRollInfo ? rollTotal : damage;
    }

    /// <summary>
    /// The final line is added only when the logged damage differs from the nominal value shown above it.
    /// </summary>
    internal static bool ShowFinal(int shownNominal, int damage)
    {
        return shownNominal != damage;
    }
}
