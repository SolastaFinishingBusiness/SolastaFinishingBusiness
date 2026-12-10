namespace SolastaUnfinishedBusiness.Models;

/// <summary>Stores cast-time device spell rolls in the effect's vanilla-serialized attribute dictionary.</summary>
internal static class DeviceSpellSnapshot
{
    private const string Prefix = "FB.DeviceSpell.";
    internal const string ScrollDc = Prefix + "v1.ScrollDC";
    internal const string DeviceDc = Prefix + "v1.DeviceDC";
    internal const string Attack = Prefix + "v1.Attack";

    internal static void Capture(RulesetEffectSpell effect, RulesetCharacter caster)
    {
        // Without the full device description the live roll getters cannot resolve a cast-time pair.
        var tags = effect.OriginItem?.ItemDefinition?.UsableDeviceDescription?.UsableDeviceTags;
        if (tags == null)
        {
            return;
        }

        // The constructor stores only the caster GUID. A preview can precede entity registration.
        // Seed the same cache the Caster getter normally fills so both live getters see their creator.
        effect.caster = caster;
        var scroll = tags.Contains("Scroll");
        // Both getters must run all their live patches before either can recognize a complete snapshot.
        var dc = Scalar(effect.SaveDC);
        var attack = Scalar(effect.MagicAttackBonus);
        effect.Attributes[scroll ? ScrollDc : DeviceDc] = dc;
        effect.Attributes[Attack] = attack;
    }

    // A vanilla attribute with no database reference stores a signed integer. Equal bounds keep
    // CurrentValue identical to BaseValue on refresh. Mark it current: the vanilla stale-value
    // diagnostic tries to obtain the attribute name from its definition.
    internal static RulesetAttribute Scalar(int value) => new()
    {
        baseValue = value,
        minValue = value,
        maxValue = value,
        maxEditableValue = value,
        currentValue = value,
        upToDate = true
    };

    internal static bool TryRead(RulesetEffectSpell effect, out bool scroll, out int dc, out int attack)
    {
        dc = attack = 0;
        var attributes = effect.Attributes;
        scroll = attributes.TryGetValue(ScrollDc, out var scrollDc);
        var device = attributes.TryGetValue(DeviceDc, out var deviceDc);
        // A missing repertoire alone is common to several constructors. Require a complete pair,
        // exactly one known origin kind and no competing live spell source.
        var selected = scroll ? scrollDc : deviceDc;
        if (scroll == device || selected == null || !attributes.TryGetValue(Attack, out var bonus) || bonus == null ||
            effect.spellRepertoire != null || effect.rulesetInvocation != null || effect.invocationDefinition != null)
        {
            return false;
        }

        // Other effect attributes can coexist, but a partially upgraded record must never be
        // interpreted as v1 if it also contains a field from an unsupported device snapshot.
        if (attributes.Count > 2)
        {
            var kind = scroll ? ScrollDc : DeviceDc;
            foreach (var key in attributes.Keys)
            {
                if (key != kind && key != Attack && key.StartsWith(Prefix, System.StringComparison.Ordinal))
                {
                    return false;
                }
            }
        }

        dc = selected.BaseValue;
        attack = bonus.BaseValue;
        return true;
    }

    internal static bool HasDeviceOrigin(RulesetEffectSpell effect) =>
        effect.OriginItem != null || TryRead(effect, out _, out _, out _);
}
