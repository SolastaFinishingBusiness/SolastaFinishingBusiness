using System;
using System.IO;

// This process uses only public vanilla APIs. Read the attribute by its wire name and re-save
// the effect as-is, as an older peer or a game with Finishing Business disabled would do.
internal static class VanillaReader
{
    internal static int Run()
    {
        var input = new MemoryStream(Convert.FromBase64String(Console.ReadLine()));
        var reader = new BinarySerializer(input, Serializer.SerializationMode.Read, new BinarySerializer.Settings(), true);
        var effect = reader.SerializeElement("Effect", (RulesetEffectSpell)null);
        var attack = effect.Attributes["FB.DeviceSpell.v1.Attack"];
        if (attack.CurrentValue != -3 || effect.Attributes["FB.DeviceSpell.v1.ScrollDC"].BaseValue != 17)
            throw new InvalidDataException("Vanilla read changed the device spell snapshot.");
        attack.Refresh();
        if (attack.CurrentValue != -3) throw new InvalidDataException("Vanilla refresh changed the attack bonus.");
        var output = new MemoryStream();
        var writer = new BinarySerializer(output, Serializer.SerializationMode.Write, new BinarySerializer.Settings(), true);
        writer.SerializeElement("Effect", effect);
        Console.WriteLine(Convert.ToBase64String(output.ToArray()));
        return 0;
    }
}
