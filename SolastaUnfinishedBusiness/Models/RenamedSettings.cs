using System;
using System.Collections.Generic;
using System.Xml;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     Boolean settings whose XML element was renamed. A settings file written before the rename holds the old element,
///     which XmlSerializer ignores, so the setting would fall back to its default; this reads the old element's value
///     so it can be kept under the new name. Only plain XML is read here, so it runs without the game.
/// </summary>
internal static class RenamedSettings
{
    /// <summary>Old element name, then the Settings property that replaces it.</summary>
    internal static readonly (string OldName, string NewName)[] Renames =
    [
        ("ShowLastingAreaFill", "ScaleLastingAreaVisuals")
    ];

    /// <summary>
    ///     The values to set: one per rename whose old element is in the file with a boolean value while the new
    ///     element is not. A file that already has the new element keeps it (the old one is then left over from an
    ///     edit by hand, and the new name is the one the mod wrote last). A value that isn't a boolean is skipped.
    /// </summary>
    internal static List<(string Name, bool Value)> Find(XmlDocument document)
    {
        var found = new List<(string Name, bool Value)>();
        var root = document?.DocumentElement;

        if (root == null)
        {
            return found;
        }

        foreach (var (oldName, newName) in Renames)
        {
            var element = root[oldName];

            if (element == null || root[newName] != null)
            {
                continue;
            }

            try
            {
                found.Add((newName, XmlConvert.ToBoolean(element.InnerText.Trim())));
            }
            catch (FormatException)
            {
                // not a boolean: the setting keeps whatever the loaded file or its default gave it
            }
        }

        return found;
    }
}
