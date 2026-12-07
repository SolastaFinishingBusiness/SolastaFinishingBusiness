#if FB_DEVELOPMENT
using System;
using System.IO;
using SolastaUnfinishedBusiness.Patches;

namespace SolastaUnfinishedBusiness.Models;

// Development builds only: checks that a hero's spell points choice and mode survive the mod's own hero elements
// being written and read back, both as the network sends a hero (elements read by position) and as a save holds it
// (elements found by name). It runs the same element sequence a hero's SerializeElements postfix runs (level
// history, mode and markers version, Patient Defense marker, choice) on two heroes made for the check, followed by
// a sentinel element: reading the sentinel back with its value shows that every element before it was read at the
// right position. Results go to the log as [SpellPointsCheck] lines.
internal static class SpellPointsSerializationCheck
{
    private const string SentinelElement = "FbSpellPointsCheckSentinel";
    private const int SentinelValue = 0x5EED;

    internal static void Run()
    {
        // heroes made here take object ids, which every computer of a multiplayer game must allocate alike
        if (Global.IsMultiplayer)
        {
            Main.Info("[SpellPointsCheck] not run in a multiplayer game");

            return;
        }

        var passed = 0;
        var failed = 0;

        foreach (var network in new[] { true, false })
        {
            foreach (var choice in new[]
                     {
                         SpellPointsRules.Choice.Waiting, SpellPointsRules.Choice.Slots, SpellPointsRules.Choice.Points
                     })
            {
                foreach (var points in new[] { false, true })
                {
                    // a hero casts with points only when it chose them
                    if (points && choice != SpellPointsRules.Choice.Points)
                    {
                        continue;
                    }

                    var result = RoundTrip(network, choice, points);
                    var name = $"{(network ? "network" : "disk")}, choice {choice}, points {points}";

                    if (result == null)
                    {
                        passed++;
                        Main.Info($"[SpellPointsCheck] passed: {name}");
                    }
                    else
                    {
                        failed++;
                        Main.Error($"[SpellPointsCheck] FAILED: {name}: {result}");
                    }
                }
            }
        }

        Main.Info($"[SpellPointsCheck] {passed} passed, {failed} failed");
    }

    // null when the hero read back matches the one written, otherwise what differed
    private static string RoundTrip(bool network, SpellPointsRules.Choice choice, bool points)
    {
        try
        {
            var source = new RulesetCharacterHero();

            SpellPointsContext.SetModeForCheck(source, choice, points);

            byte[] bytes;

            using (var stream = new MemoryStream())
            {
                using (var writer = new BinarySerializer(stream, Serializer.SerializationMode.Write,
                           new BinarySerializer.Settings(false), !network))
                {
                    RulesetCharacterHeroPatcher.SerializeElements_Patch.Postfix(source, writer);
                    writer.SerializeElement(SentinelElement, SentinelValue);
                }

                bytes = stream.ToArray();
            }

            var target = new RulesetCharacterHero();
            int sentinel;

            using (var stream = new MemoryStream(bytes))
            {
                using var reader = new BinarySerializer(stream, Serializer.SerializationMode.Read,
                    new BinarySerializer.Settings(false), !network);

                RulesetCharacterHeroPatcher.SerializeElements_Patch.Postfix(target, reader);
                sentinel = reader.SerializeElement(SentinelElement, 0);
            }

            if (sentinel != SentinelValue)
            {
                return $"the sentinel read back as {sentinel}: an element was read at the wrong position";
            }

            var readChoice = SpellPointsContext.GetChoice(target);

            if (readChoice != choice)
            {
                return $"the choice read back as {readChoice}";
            }

            return target.IsSpellPointsEnabled() != points
                ? $"the mode read back as points {target.IsSpellPointsEnabled()}"
                : null;
        }
        catch (Exception ex)
        {
            return $"{ex.GetType().Name}: {ex.Message}";
        }
    }
}
#endif
