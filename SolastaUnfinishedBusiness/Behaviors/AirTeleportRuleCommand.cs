namespace SolastaUnfinishedBusiness.Behaviors;

// Payload of the ordered air teleport command. Only these two names belong to the air teleport rule.
internal static class AirTeleportRuleCommand
{
    private const string On = "FbAirTeleportRule:1";
    private const string Off = "FbAirTeleportRule:0";

    internal static string Encode(bool enabled) => enabled ? On : Off;

    internal static bool TryDecode(string command, out bool enabled)
    {
        enabled = command == On;
        return enabled || command == Off;
    }
}
