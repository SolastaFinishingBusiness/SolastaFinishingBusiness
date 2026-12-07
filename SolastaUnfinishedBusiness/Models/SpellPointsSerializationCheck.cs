#if FB_DEVELOPMENT
using System;
using System.Collections.Generic;
using System.IO;
using SolastaUnfinishedBusiness.Patches;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionPowers;

namespace SolastaUnfinishedBusiness.Models;

// Development builds only: checks that the mod's own hero elements survive being written and read back, both as the
// network sends a hero (elements read by position) and as a save holds it (elements found by name). It runs the same
// element sequence a hero's SerializeElements postfix runs (level history, mode and markers version, Patient Defense
// marker, choice) from one hero made for the check to another, followed by a sentinel element, and compares:
// - the spell points choice and mode read back;
// - the Patient Defense marker, through its effect on the reading hero's Monk grants (on disk a hero with the
//   aliased grant writes it as true; the network always writes false);
// - the sentinel's value, which only comes back if every element before it was read at its own position.
// The heroes are plain objects that are never registered with the game. Results go to the log as [SpellPointsCheck]
// lines.
internal static class SpellPointsSerializationCheck
{
    // a RoundTrip result that marks a case as not run, with the reason after it
    private const string NotRun = "not run: ";

    private const string SentinelElement = "FbSpellPointsCheckSentinel";
    private const int SentinelValue = 0x5EED;

    internal static void Run()
    {
        var passed = 0;
        var failed = 0;
        var notRun = 0;

        foreach (var network in new[] { true, false })
        {
            foreach (var withMarker in new[] { false, true })
            {
                foreach (var choice in new[]
                         {
                             SpellPointsRules.Choice.Waiting, SpellPointsRules.Choice.Slots,
                             SpellPointsRules.Choice.Points
                         })
                {
                    foreach (var points in new[] { false, true })
                    {
                        // a hero casts with points only when it chose them
                        if (points && choice != SpellPointsRules.Choice.Points)
                        {
                            continue;
                        }

                        var result = RoundTrip(network, withMarker, choice, points);
                        var name = $"{(network ? "network" : "disk")}, " +
                                   $"{(withMarker ? "aliased Patient Defense" : "no Patient Defense")}, " +
                                   $"choice {choice}, points {points}";

                        if (result == null)
                        {
                            passed++;
                            Main.Info($"[SpellPointsCheck] passed: {name}");
                        }
                        else if (result.StartsWith(NotRun, StringComparison.Ordinal))
                        {
                            notRun++;
                            Main.Info($"[SpellPointsCheck] {result}: {name}");
                        }
                        else
                        {
                            failed++;
                            Main.Error($"[SpellPointsCheck] FAILED: {name}: {result}");
                        }
                    }
                }
            }
        }

        Main.Info($"[SpellPointsCheck] {passed} passed, {failed} failed, {notRun} not run");
    }

    // null when the hero read back matches the one written, otherwise what differed
    private static string RoundTrip(bool network, bool withMarker, SpellPointsRules.Choice choice, bool points)
    {
        try
        {
            var source = new RulesetCharacterHero();

            SpellPointsContext.SetModeForCheck(source, choice, points);

            if (withMarker)
            {
                // the aliased grant the marker stands for
                source.ActiveFeatures[PatientDefenseSaveContext.Tag] = [FixesContext.FeatureSetMonkPatientDefense];
            }

            // The marker is written as true only on disk. A disk case with the aliased grant must write it as true; if
            // the grant can't be aliased with the current settings (the 2024 Monk Focus option changes the grant), the
            // case can't show a true marker coming back and is reported as not run rather than passed.
            var expectMarker = !network && withMarker;

            if (expectMarker && !PatientDefenseSaveContext.CanAlias(source.ActiveFeatures))
            {
                return NotRun + "the Patient Defense grant can't be aliased with the current settings";
            }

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

            // a true marker turns the reading hero's stock grant into the aliased one
            var target = new RulesetCharacterHero();
            var grants = new List<FeatureDefinition> { PowerMonkPatientDefense };

            target.ActiveFeatures[PatientDefenseSaveContext.Tag] = grants;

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

            var readMarker = grants.Contains(FixesContext.FeatureSetMonkPatientDefense);

            if (readMarker != expectMarker)
            {
                return $"the Patient Defense marker read back as {readMarker}, written as {expectMarker}";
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
