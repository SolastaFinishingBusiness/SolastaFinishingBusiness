namespace SolastaUnfinishedBusiness.Behaviors;

// Payload of the ordered ceiling-slide command. Only these two names belong to the push solver.
internal static class CeilingSlideCommand
{
    private const string On = "FbCeilingSlide:1";
    private const string Off = "FbCeilingSlide:0";

    internal static string Encode(bool slide) => slide ? On : Off;

    internal static bool TryDecode(string command, out bool slide)
    {
        slide = command == On;
        return slide || command == Off;
    }
}
