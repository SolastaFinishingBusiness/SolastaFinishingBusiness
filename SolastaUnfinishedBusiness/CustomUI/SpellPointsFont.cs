using JetBrains.Annotations;
using TMPro;
using UnityEngine;

namespace SolastaUnfinishedBusiness.CustomUI;

// Draws spell point counts and costs, which the mod writes into labels the game made for other numbers (slot counts,
// a power's uses or cost, the number of attacks), in one face: the plain face of the spell list's small titles. The
// game reuses these labels, so each keeps a record of its own face and gets it back when it shows something else.
internal static class SpellPointsFont
{
    private const string SourceName = "SpellSlotsTitle";

    private static TMP_Text _source;

    // Set once the lookup has found nothing, so later refreshes don't load the prefab again for every label.
    private static bool _sourceMissing;

    // The title of a spell list's slot box ("SpellSlotsTitle" in SpellRepertoireLine's slot box), whose face the
    // points box's caption and count use too (SharedSlotsStrip.DrawBar).
    [CanBeNull]
    private static TMP_Text Source
    {
        get
        {
            // NOTE: don't use ?. or ?? on Unity objects, which bypass the Unity object lifetime check
            if (_source)
            {
                return _source;
            }

            if (_sourceMissing)
            {
                return null;
            }

            // A missing prefab or part leaves the labels in their own face instead of failing the screen's refresh.
            var prefab = Resources.Load<GameObject>(SharedSlotsStrip.LinePrefabPath);
            var line = prefab ? prefab.GetComponent<SpellRepertoireLine>() : null;
            var group = line ? line.uniqueLevelSlotsGroup : null;
            var title = group ? group.transform.Find(SourceName) : null;

            _source = title ? title.GetComponentInChildren<TMP_Text>(true) : null;
            _sourceMissing = !_source;

            return _source;
        }
    }

    // Gives the label the points face. Only the font and its material change: the label keeps its own size, colour,
    // case and alignment, which fit the place the game made it for. The material goes with the font, as it is drawn
    // from that font's atlas.
    internal static void Apply([CanBeNull] GuiLabel label)
    {
        var source = Source;
        var text = TextOf(label);

        if (!source || !text ||
            (text.font == source.font && text.fontSharedMaterial == source.fontSharedMaterial))
        {
            return;
        }

        var own = text.GetComponent<OwnFace>();

        if (!own)
        {
            own = text.gameObject.AddComponent<OwnFace>();
            own.Font = text.font;
            own.Material = text.fontSharedMaterial;
        }

        text.font = source.font;
        text.fontSharedMaterial = source.fontSharedMaterial;
    }

    // Gives a label that had the points face its own face back. A label that never had it is left as it is.
    internal static void Restore([CanBeNull] GuiLabel label)
    {
        var text = TextOf(label);

        if (!text)
        {
            return;
        }

        var own = text.GetComponent<OwnFace>();

        if (!own || (text.font == own.Font && text.fontSharedMaterial == own.Material))
        {
            return;
        }

        text.font = own.Font;
        text.fontSharedMaterial = own.Material;
    }

    [CanBeNull]
    private static TMP_Text TextOf([CanBeNull] GuiLabel label)
    {
        return label ? label.GetComponent<TMP_Text>() : null;
    }

    // The face a label had before it first showed points.
    internal sealed class OwnFace : MonoBehaviour
    {
        internal TMP_FontAsset Font;
        internal Material Material;
    }
}
