using SolastaUnfinishedBusiness.Api;
using SolastaUnfinishedBusiness.CustomUI;
using TA;
using UnityEngine;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     Misty Step and Dimension Door into the air (issue #159). Gameplay &gt; Rules,
///     <see cref="Settings.AllowMistyStepAndDimensionDoorIntoAir" />, on by default. Each multiplayer cast uses the host rule
///     in force when the action starts.
///     <para>
///         What the game does. Its position cursor only accepts a teleport destination on real ground: the mod's
///         list of valid cells keeps cells with a floor, and a click needs a cell of that list. The teleport itself
///         has no such rule: GameLocationPositioningManager.TeleportCharacter places the creature on any cell, and
///         the move's end (FinalizeNewPosition) runs the footing check, which starts a fall for a creature that
///         can't stay there.
///     </para>
///     <para>
///         What this changes. For the spells Misty Step and Dimension Door (however they are cast: a slot, a
///         scroll, a feat's free cast) the cursor also accepts cells in the air, reached with the game's height
///         targeting (planar mode and the camera's elevation). Ground cells keep the rule they had. Other
///         teleports and the AI are untouched.
///     </para>
///     <para>
///         Bottomless drops are allowed: no landing is looked for and no cell is refused for what lies below it.
///         The game's own fall decides what happens, including its kill of a creature that leaves the map.
///     </para>
/// </summary>
internal static partial class AirTeleportContext
{
    // "[AirTeleport]" lines per launch
    private const int MaxLines = 60;

    private static int _lines;

    // the last cell whose refusal was logged, so a cell hovered for many frames is logged once
    private static int3 _lastLoggedCell = new(int.MinValue, int.MinValue, int.MinValue);

    // The aiming cursors and the tooltip line read the rule in force in the room (the host's ordered value online,
    // this computer's setting otherwise), so a player can only aim at an air cell when a cast started now would
    // accept it.
    private static bool IsOn => MultiplayerSessionContext.AirTeleportRule;

    /// <summary>
    ///     Whether this effect is one of the two spells, with the setting on. Scroll and feat casts make the same
    ///     kind of effect from the same spell definitions, so they count. Powers that only look like these spells
    ///     (their particles, their names) are other definitions and don't.
    /// </summary>
    internal static bool Applies(RulesetEffect effect)
    {
        return IsOn && IsOneOfTheSpells(effect);
    }

    // Whether the effect is a cast of Misty Step or Dimension Door, whatever the setting says.
    private static bool IsOneOfTheSpells(RulesetEffect effect)
    {
        return effect is RulesetEffectSpell { SpellDefinition: { } spell } &&
               (spell == DatabaseHelper.SpellDefinitions.MistyStep ||
                spell == DatabaseHelper.SpellDefinitions.DimensionDoor);
    }

    /// <summary>
    ///     The TARGET line of a spell tooltip. The game builds it from the effect's target type
    ///     (GuiEffectDefinition.Target, Gui.FormatEffectTarget with the term Rules/&amp;EffectTarget{type}Title), so
    ///     Misty Step and Dimension Door read "Ground" though air cells are accepted while the setting is on. With
    ///     the setting on, that word in the line of either spell is replaced by "Ground or air"; any marks the game
    ///     adds around it are kept. Read on every tooltip bind, so a change of the setting shows at the next hover.
    /// </summary>
    internal static string TooltipTarget(GuiEffectDefinition gui, string target)
    {
        if (!IsOn || gui is not GuiSpellDefinition { SpellDefinition: { } spell } ||
            (spell != DatabaseHelper.SpellDefinitions.MistyStep &&
             spell != DatabaseHelper.SpellDefinitions.DimensionDoor) ||
            string.IsNullOrEmpty(target))
        {
            return target;
        }

        var ground = Gui.Localize("Rules/&EffectTargetPositionTitle");

        return string.IsNullOrEmpty(ground) || !target.Contains(ground)
            ? target
            : target.Replace(ground, Gui.Localize("UI/&AirTeleportTargetGroundOrAir"));
    }

    /// <summary>Whether the position cursor is aiming one of the two spells' teleport.</summary>
    internal static bool Applies(CursorLocationSelectPosition cursor)
    {
        return cursor is { isTeleportingSpell: true, ActionParams: { ActingCharacter: not null } actionParams } &&
               Applies(actionParams.RulesetEffect);
    }

    /// <summary>
    ///     Whether a cell is "in the air" for this creature: it has no real ground to stand on there. This is the
    ///     floor test the cursor's list of ground destinations uses (real ground only), so every cell is either a
    ///     ground destination or an air one, never both.
    /// </summary>
    internal static bool IsAirCell(
        IGameLocationPositioningService positioningService, GameLocationCharacter character, int3 cell)
    {
        return !positioningService.CanCharacterStayAtPosition_Floor(
            character, cell, onlyCheckCellsWithRealGround: true);
    }

    /// <summary>
    ///     The one rule for a destination of these two spells, used by the hover and by the click so that they
    ///     always agree. Everything is read from the game's current state for the one cell asked about: nothing is
    ///     remembered between calls, so a light going out, the caster being blinded or a creature stepping into the
    ///     cell changes the answer at once.
    ///     <list type="number">
    ///         <item>Within the spell's range, by the game's 3D distance from the cell the cursor started on.</item>
    ///         <item>
    ///             Seen or explored as the game asks per spell: Misty Step needs the cell perceived with line of
    ///             sight; Dimension Door needs the cell itself explored (GridAccessor.Visited, the test the game's
    ///             own hover makes when no visibility is required) and perceived without line of sight. Air cells
    ///             get no exception.
    ///         </item>
    ///         <item>
    ///             A ground cell: the rules ground destinations already had (room to stand, on real ground, and
    ///             the placement test of the game's own hover for a teleport).
    ///         </item>
    ///         <item>
    ///             An air cell: the game's placement test in teleport mode, which checks that the cell exists, that
    ///             the creature's whole size box fits (so low ceilings count), that no creature is in the way, and
    ///             the map's flying height limit.
    ///         </item>
    ///     </list>
    /// </summary>
    /// <param name="cursor">The position cursor aiming the spell.</param>
    /// <param name="cell">The cell asked about.</param>
    /// <param name="isAir">Whether the cell is an air cell for the caster (meaningful when the result is true).</param>
    internal static bool IsValidDestination(CursorLocationSelectPosition cursor, int3 cell, out bool isAir)
    {
        isAir = false;

        var caster = cursor.ActionParams.ActingCharacter;
        var positioningService = ServiceRepository.GetService<IGameLocationPositioningService>();
        var visibilityService = ServiceRepository.GetService<IGameLocationVisibilityService>();

        if (positioningService == null || visibilityService == null)
        {
            return false;
        }

        // the game's own distance (CursorLocationSelectPosition.RefreshHover)
        if (int3.Distance(cursor.centerPosition, cell) > cursor.maxDistance)
        {
            return false;
        }

        isAir = IsAirCell(positioningService, caster, cell);

        // refusals are only noted for air cells aimed at with the height targeting on: the new cases
        var note = isAir && cursor.PlanarTargettingMode;

        if (cursor.requiresVisibilityForPosition)
        {
            if (!visibilityService.MyIsCellPerceivedByCharacter(cell, caster, requireLineOfSight: true))
            {
                return Refused(note, cell, "not perceived with line of sight");
            }
        }
        else
        {
            if (!GridAccessor.Default.Visited(cell))
            {
                return Refused(note, cell, "cell not explored");
            }

            if (!visibilityService.MyIsCellPerceivedByCharacter(cell, caster, requireLineOfSight: false))
            {
                return Refused(note, cell, "not perceived");
            }
        }

        if (!isAir)
        {
            // The ground rule, as the cursor's list of valid cells applies it, and the placement test the game's
            // own hover makes for a teleport. Both were needed for a ground cell before air cells were allowed
            // (the game's hover set the valid flag, the list was asked on top), and they don't refuse the same
            // cells: see PassesGameHoverPlacement.
            return positioningService.CanPlaceCharacter(caster, cell, CellHelpers.PlacementMode.Station) &&
                   PassesGameHoverPlacement(cursor, positioningService, caster, cell);
        }

        return positioningService.CanPlaceCharacter(caster, cell, CellHelpers.PlacementMode.Teleport) ||
               Refused(note, cell, "placement refused (invalid cell, size box, occupant or flying height)");
    }

    // The placement test of the game's hover for a teleport destination, made the way the game makes it
    // (CursorLocationSelectPosition.RefreshHover): for the location's dummy character, given the caster's size
    // from its size definition for the length of the test, in teleport mode, with the cursor's marked cells.
    //
    // It refuses cells the standing-still test for the caster accepts. In teleport mode the map's flying height
    // limit applies to every creature (GameLocationPositioningManager.CanPlaceCharacterImpl asks
    // IsValidFlyAltitude when the creature can fly or the mode is Teleport), where the standing-still test only
    // applies it to a flier: a platform above that limit can't be teleported to in the game, flier or not. And
    // the dummy stands nowhere, so every creature in the cells counts, the caster where it stands now included.
    private static bool PassesGameHoverPlacement(
        CursorLocationSelectPosition cursor,
        IGameLocationPositioningService positioningService,
        GameLocationCharacter caster,
        int3 cell)
    {
        if (ServiceRepository.GetService<IGameLocationCharacterService>()?.DummyCharacter
                is not { RulesetCharacter: { } dummyRuleset } dummy ||
            caster.RulesetCharacter is not { SizeDefinition: { } sizeDefinition })
        {
            return false;
        }

        var size = new RulesetActor.SizeParameters
        {
            minExtent = sizeDefinition.MinExtent, maxExtent = sizeDefinition.MaxExtent
        };
        var dummySize = dummyRuleset.SizeParams;

        dummyRuleset.SizeParams = size;

        try
        {
            return positioningService.CanPlaceCharacter_SpecificPerf(
                dummy, size, cell, CellHelpers.PlacementMode.Teleport, cursor.markedPositions);
        }
        finally
        {
            // the dummy is shared by every cursor: it gets its own size back, as the game's hover gives it
            dummyRuleset.SizeParams = dummySize;
        }
    }

    // Always false. Notes why an air cell was refused, once per cell, for the first cells of a launch: on some maps
    // air cells may lack the flags the tests above rely on, and the log then says which test turned them down.
    private static bool Refused(bool note, int3 cell, string reason)
    {
        if (!note || _lines >= MaxLines || cell == _lastLoggedCell)
        {
            return false;
        }

        _lastLoggedCell = cell;
        Log($"air cell ({cell.x},{cell.y},{cell.z}) refused: {reason}");

        return false;
    }

    /// <summary>
    ///     Decides the hover again for the two spells, after the game's own RefreshHover: the same gates the game
    ///     applies first (not over the interface, a valid sector, no creature under the pointer), then
    ///     <see cref="IsValidDestination" />. Sets what the game's method sets for a valid cell (its valid flag, the
    ///     destination pointer, the marker under the cell) or clears it, so the game's click, which needs the valid
    ///     flag, follows this decision. Also shows or hides the drop line under the cell.
    /// </summary>
    /// <param name="cursor">The position cursor.</param>
    /// <param name="pointerBefore">
    ///     The pointer shape requested before the game's RefreshHover ran, put back when this turns down a cell the
    ///     game's method accepted.
    /// </param>
    internal static void RefreshHover(CursorLocationSelectPosition cursor, CursorDefinitions.CursorType pointerBefore)
    {
        var cell = cursor.HoveredLocation;
        var isAir = false;
        var valid = !cursor.HoveredGUI &&
                    cursor.HoveredLocationSectorID.IsValid &&
                    cursor.SelectionService.HoveredCharacters.Count == 0 &&
                    IsValidDestination(cursor, cell, out isAir);

        var marker = cursor.surfacePositionHelper;

        if (!valid)
        {
            if (cursor.hasValidPosition)
            {
                cursor.SetMousePointerBitmap(pointerBefore);
            }

            cursor.hasValidPosition = false;

            if (marker && marker.activeSelf)
            {
                marker.SetActive(false);
            }

            AirTeleportDropLine.Hide();

            return;
        }

        var positioningService = ServiceRepository.GetService<IGameLocationPositioningService>();
        var markerPosition = positioningService.GetWorldPositionFromGridPosition(cell) - new Vector3(0f, 0.4f, 0f);

        cursor.SetMousePointerBitmap(CursorDefinitions.CursorType.Destination);

        if (marker)
        {
            if (!marker.activeSelf)
            {
                marker.SetActive(true);
            }

            marker.transform.position = markerPosition;
        }

        cursor.hasValidPosition = true;

        // Under an air cell the caster would fall from, show where the fall goes and how far it is.
        if (isAir)
        {
            AirTeleportDropLine.Show(cursor.ActionParams.ActingCharacter, cell, marker ? marker.layer : 0);
        }
        else
        {
            AirTeleportDropLine.Hide();
        }
    }

    // logging only: never changes what happens in the game
    private static void Log(string message)
    {
        if (_lines >= MaxLines)
        {
            return;
        }

        _lines++;
        Main.Info(_lines == MaxLines
            ? $"[AirTeleport] {message} ({MaxLines} lines this launch; no more)"
            : $"[AirTeleport] {message}");
    }
}
