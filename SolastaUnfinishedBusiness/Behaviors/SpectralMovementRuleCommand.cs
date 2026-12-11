namespace SolastaUnfinishedBusiness.Behaviors;

// Payload of the ordered spectral movement command. Only these two names belong to the spectral movement rule.
internal static class SpectralMovementRuleCommand
{
    private const string On = "FbSpectralMovementRule:1";
    private const string Off = "FbSpectralMovementRule:0";

    internal static string Encode(bool enabled) => enabled ? On : Off;

    internal static bool TryDecode(string command, out bool enabled)
    {
        enabled = command == On;
        return enabled || command == Off;
    }
}
