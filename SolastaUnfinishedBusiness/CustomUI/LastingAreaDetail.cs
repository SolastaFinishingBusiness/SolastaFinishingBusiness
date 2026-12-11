using System;
using System.Collections.Generic;
using System.Text;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     How a condition counts for the creature that has it. The values mirror the game's
///     RuleDefinitions.ConditionType (Beneficial 0, Neutral 1, Detrimental 2), which the combat log reads to pick a
///     condition name's colour (GameConsole.ConditionAdded IL_009d-00c0).
/// </summary>
internal enum LastingAreaConditionTone
{
    Beneficial = 0,
    Neutral = 1,
    Detrimental = 2
}

/// <summary>
///     One explained condition of an area's detailed panel: its name, the colour its name is written in (null for
///     the normal text colour) and its description.
/// </summary>
internal readonly struct LastingAreaConditionBox(string name, string colour, string description)
{
    internal readonly string Name = name;
    internal readonly string Colour = colour;
    internal readonly string Description = description;
}

/// <summary>
///     The texts of one lasting area's detailed hover panel, already localized, one field for each place in the
///     panel: the subtitle under the area's name, the values under the panel's labels, and one box for each
///     condition the effect line names without saying what it does. A null field's place is left out of the panel.
///     Kept free of game and engine types so its text handling can run outside the game.
/// </summary>
internal sealed class LastingAreaDetail
{
    // separates the fields in the signature; never part of a shown text
    private const char FieldSeparator = '\u001F';

    /// <summary>The explained conditions, in the order the effect line names them, each once.</summary>
    internal readonly List<LastingAreaConditionBox> Boxes = [];

    /// <summary>Who the area acts on and whether that is harmful to the party, e.g. "All (harmful)".</summary>
    internal string Affects;

    /// <summary>The subtitle under the name, e.g. "Cast by Hero A"; null for an area without a caster.</summary>
    internal string CastBy;

    /// <summary>What the area does to a creature in it, as one sentence; null when it does nothing recurring.</summary>
    internal string Effect;

    /// <summary>The terrain the area makes, e.g. "difficult terrain"; null when it changes none.</summary>
    internal string Terrain;

    /// <summary>When the effect applies, e.g. "On entering, at start of turn"; null when it never applies again.</summary>
    internal string Trigger;

    /// <summary>
    ///     The tone a game condition type value stands for. A value the game doesn't define counts as neutral, as in
    ///     the combat log, where only the beneficial and detrimental types get a colour of their own.
    /// </summary>
    internal static LastingAreaConditionTone ToneOf(int conditionType)
    {
        return conditionType switch
        {
            (int)LastingAreaConditionTone.Beneficial => LastingAreaConditionTone.Beneficial,
            (int)LastingAreaConditionTone.Detrimental => LastingAreaConditionTone.Detrimental,
            _ => LastingAreaConditionTone.Neutral
        };
    }

    /// <summary>
    ///     The colour a condition name of this tone is written in: the given positive colour for a beneficial one,
    ///     the negative colour for a detrimental one, none (null: the normal text colour) for a neutral one.
    /// </summary>
    internal static string ColourOf(LastingAreaConditionTone tone, string positiveColour, string negativeColour)
    {
        return tone switch
        {
            LastingAreaConditionTone.Beneficial => positiveColour,
            LastingAreaConditionTone.Detrimental => negativeColour,
            _ => null
        };
    }

    /// <summary>The text wrapped in a rich text colour tag, or unchanged when there is no colour.</summary>
    internal static string Coloured(string text, string colour)
    {
        return string.IsNullOrEmpty(colour) || string.IsNullOrEmpty(text)
            ? text
            : "<color=" + colour + ">" + text + "</color>";
    }

    /// <summary>
    ///     Adds a box for a condition, unless its description is empty or the same condition is already listed (an
    ///     effect can add one condition through several forms). Line ends are normalized and the surrounding blanks
    ///     dropped, so the box starts and ends at its text. Returns whether a box was added.
    /// </summary>
    internal bool AddBox(string name, string colour, string description)
    {
        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(description))
        {
            return false;
        }

        var text = description.Replace("\r\n", "\n").Replace('\r', '\n').Trim();

        if (text.Length == 0)
        {
            return false;
        }

        foreach (var box in Boxes)
        {
            if (box.Name == name && box.Description == text)
            {
                return false;
            }
        }

        Boxes.Add(new LastingAreaConditionBox(name, colour, text));

        return true;
    }

    /// <summary>
    ///     A box's rich text: the condition's name as a bold heading, in its colour, then its description.
    ///     <paramref name="format" /> is the localized pattern with {0} for the name and {1} for the description
    ///     ("{0}: {1}"); whatever stands before {1}, apart from the blank right before it, belongs to the heading
    ///     and is bold with the name. A pattern without both markers falls back to "name: description".
    /// </summary>
    internal static string BoxText(string format, LastingAreaConditionBox box)
    {
        var name = Coloured(box.Name, box.Colour);
        var at = format?.IndexOf("{1}", StringComparison.Ordinal) ?? -1;
        var nameAt = format?.IndexOf("{0}", StringComparison.Ordinal) ?? -1;

        if (at < 0 || nameAt < 0 || nameAt > at)
        {
            return "<b>" + name + ":</b> " + box.Description;
        }

        var heading = format.Substring(0, at).TrimEnd();
        var between = format.Substring(heading.Length, at - heading.Length);
        var tail = format.Substring(at + 3);

        return "<b>" + heading.Replace("{0}", name) + "</b>" + between + box.Description + tail;
    }

    /// <summary>
    ///     One string that differs whenever any shown text or colour of the panel differs: the panels are filled
    ///     again only when it changes.
    /// </summary>
    internal string Signature()
    {
        var builder = new StringBuilder();

        builder.Append(CastBy).Append(FieldSeparator)
            .Append(Affects).Append(FieldSeparator)
            .Append(Terrain).Append(FieldSeparator)
            .Append(Trigger).Append(FieldSeparator)
            .Append(Effect);

        foreach (var box in Boxes)
        {
            builder.Append(FieldSeparator).Append(box.Name)
                .Append(FieldSeparator).Append(box.Colour)
                .Append(FieldSeparator).Append(box.Description);
        }

        return builder.ToString();
    }
}
