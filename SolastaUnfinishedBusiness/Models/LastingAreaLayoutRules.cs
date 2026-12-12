namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     The decisions of the lasting area column's layout (CustomUI/LastingAreaStack) that need no game object: the
///     least height a scrolling column needs, and which stretch of the screen it takes when it can't stand beside
///     the game's tooltip panel. Kept apart so the headless checks (Tests/LastingAreaFilterChecks) can run them
///     without the game.
/// </summary>
internal static class LastingAreaLayoutRules
{
    /// <summary>Where the column goes when it can't stand beside the game's tooltip panel.</summary>
    internal enum DockSide
    {
        // the space between the panel's top and the column's ceiling
        Above,

        // the space between the screen's bottom margin and the panel's bottom
        Below,

        // neither: the column keeps the whole screen height and is drawn over the panel
        None
    }

    /// <summary>
    ///     The least height the panels get between the notes in a scrolling column: one bar's height, the height of
    ///     the shortest row the column draws, so a stretch the column is given always shows some of a panel. The
    ///     scrolling layout never gives the panels less, even on a screen too short for it.
    /// </summary>
    internal static float MinPanelStrip(float barHeight)
    {
        return barHeight;
    }

    /// <summary>
    ///     The least height of a scrolling column: the two rows the layout keeps for the "+N above" and "+N more"
    ///     notes (a bar and a gap each, kept whether or not a note shows), the hold bar's row when
    ///     <paramref name="holdRoom" /> holds it (zero while the bar is hidden), and the panels' minimum strip.
    /// </summary>
    internal static float MinScrollingHeight(float barHeight, float gap, float holdRoom)
    {
        return holdRoom + (2f * (barHeight + gap)) + MinPanelStrip(barHeight);
    }

    /// <summary>
    ///     Picks the stretch of the screen for a column that can't stand beside the game's tooltip panel on either
    ///     side of the pointer. In order:
    ///     <list type="number">
    ///         <item>the pointer's side, when the whole column (<paramref name="total" />) fits there;</item>
    ///         <item>the other side, when the whole column fits there;</item>
    ///         <item>
    ///             the taller of the two (above on a tie), when it holds <paramref name="minScrolling" />
    ///             (<see cref="MinScrollingHeight" />), so the column scrolls there;
    ///         </item>
    ///         <item>otherwise <see cref="DockSide.None" />.</item>
    ///     </list>
    ///     The result depends on the measured space only, never on which side was tried first.
    /// </summary>
    internal static DockSide BesideDock(
        float aboveRoom,
        float belowRoom,
        bool pointerAbove,
        float total,
        float minScrolling)
    {
        var pointerRoom = pointerAbove ? aboveRoom : belowRoom;
        var otherRoom = pointerAbove ? belowRoom : aboveRoom;

        if (pointerRoom >= total)
        {
            return pointerAbove ? DockSide.Above : DockSide.Below;
        }

        if (otherRoom >= total)
        {
            return pointerAbove ? DockSide.Below : DockSide.Above;
        }

        if (aboveRoom >= minScrolling || belowRoom >= minScrolling)
        {
            return aboveRoom >= belowRoom ? DockSide.Above : DockSide.Below;
        }

        return DockSide.None;
    }
}
