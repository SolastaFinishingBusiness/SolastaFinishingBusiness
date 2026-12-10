using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using HarmonyLib;
using SolastaUnfinishedBusiness.Models;
using static RuleDefinitions;

internal static class Checks
{
    private static int count;
    private static void Check(bool value, string name)
    {
        if (!value) throw new InvalidOperationException(name);
        Console.WriteLine("PASS " + name);
        count++;
    }

    private static T Bare<T>() => (T)FormatterServices.GetUninitializedObject(typeof(T));

    private static BinarySerializer SerializerFor(Stream stream, Serializer.SerializationMode mode, bool persistent) =>
        new BinarySerializer(stream, mode, new BinarySerializer.Settings(), persistent);

    private static RulesetEffectSpell Fixture(bool scroll, int attack)
    {
        var effect = new RulesetEffectSpell { slotLevel = 5 };
        effect.Attributes[scroll ? DeviceSpellSnapshot.ScrollDc : DeviceSpellSnapshot.DeviceDc] = DeviceSpellSnapshot.Scalar(17);
        effect.Attributes[DeviceSpellSnapshot.Attack] = DeviceSpellSnapshot.Scalar(attack);
        return effect;
    }

    // Switching registries between writing and reading lets each peer resolve the GUID
    // independently, including the case where the receiver no longer has the item.
    private static RulesetEffectSpell Transfer(RulesetEffectSpell sender, bool persistent, Action beforeRead = null)
    {
        var stream = new MemoryStream();
        var writer = SerializerFor(stream, Serializer.SerializationMode.Write, persistent);
        writer.SerializeElement("Effect", sender);
        writer.SerializeElement("Next", 73);
        beforeRead?.Invoke();
        stream.Position = 0;
        var reader = SerializerFor(stream, Serializer.SerializationMode.Read, persistent);
        var result = reader.SerializeElement("Effect", (RulesetEffectSpell)null);
        Check(reader.SerializeElement("Next", 0) == 73 && stream.Position == stream.Length, "adjacent element and stream boundary");
        return result;
    }

    private static void RoundTrips()
    {
        foreach (var persistent in new[] { true, false })
        foreach (var scroll in new[] { true, false })
        foreach (var bonus in new[] { -3, 0, 6 })
        {
            var sender = Fixture(scroll, bonus);
            sender.originItem = Bare<RulesetItemDevice>();
            sender.originItem.guid = 121;
            var result = Transfer(sender, persistent);
            Check(result.OriginItem == null && result.originItemGuid == (persistent ? 0UL : 121UL),
                "origin is absent on a distinct receiver");
            var stored = result.Attributes[DeviceSpellSnapshot.Attack];
            Check(stored.CurrentValue == bonus, "vanilla current value before refresh");
            stored.Refresh();
            Check(stored.AttributeDefinition == null && stored.CurrentValue == bonus, "vanilla read and refresh");
            result = Transfer(result, persistent);
            Check(DeviceSpellSnapshot.TryRead(result, out var kind, out var dc, out var attack) &&
                kind == scroll && dc == 17 && attack == bonus, "kind and signed pair survive vanilla re-save");
        }
    }

    // The child uses the shipped Assembly-CSharp.dll with original visibility, no Harmony and
    // no mod loaded. Feed its re-save back to the mod reader as a second independent round trip.
    private static void VanillaProcess()
    {
        var input = new MemoryStream();
        SerializerFor(input, Serializer.SerializationMode.Write, true).SerializeElement("Effect", Fixture(true, -3));
        var info = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "--vanilla")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        using var child = Process.Start(info);
        child.StandardInput.WriteLine(Convert.ToBase64String(input.ToArray()));
        child.StandardInput.Close();
        var result = child.StandardOutput.ReadToEnd();
        child.WaitForExit();
        Check(child.ExitCode == 0, "shipped vanilla assembly read, refresh and re-save");
        var stream = new MemoryStream(Convert.FromBase64String(result));
        var restored = SerializerFor(stream, Serializer.SerializationMode.Read, true)
            .SerializeElement("Effect", (RulesetEffectSpell)null);
        Check(DeviceSpellSnapshot.TryRead(restored, out var scroll, out var dc, out var attack) &&
            scroll && dc == 17 && attack == -3, "restored pair from unmodified reader");
    }
    private static void Markers()
    {
        var effect = new RulesetEffectSpell();
        bool Valid() => DeviceSpellSnapshot.TryRead(effect, out _, out _, out _);
        Check(!Valid(), "orphan");
        effect.Attributes["FB.DeviceSpell.v2.ScrollDC"] = DeviceSpellSnapshot.Scalar(17);
        effect.Attributes[DeviceSpellSnapshot.Attack] = DeviceSpellSnapshot.Scalar(0);
        Check(!Valid(), "unknown version");
        effect.Attributes.Clear();
        effect.Attributes[DeviceSpellSnapshot.DeviceDc] = DeviceSpellSnapshot.Scalar(17);
        Check(!Valid(), "incomplete pair");
        effect.Attributes[DeviceSpellSnapshot.Attack] = null;
        Check(!Valid(), "null attack");
        effect.Attributes[DeviceSpellSnapshot.Attack] = DeviceSpellSnapshot.Scalar(0);
        effect.Attributes[DeviceSpellSnapshot.ScrollDc] = DeviceSpellSnapshot.Scalar(10);
        Check(!Valid(), "conflicting kinds");
        effect.Attributes.Remove(DeviceSpellSnapshot.ScrollDc);
        effect.Attributes["FB.DeviceSpell.v2.Attack"] = DeviceSpellSnapshot.Scalar(0);
        Check(!Valid(), "mixed versions");
        effect.Attributes.Remove("FB.DeviceSpell.v2.Attack");
        effect.Attributes["Unrelated"] = DeviceSpellSnapshot.Scalar(1);
        Check(Valid(), "unrelated attributes coexist");
        effect.spellRepertoire = Bare<RulesetSpellRepertoire>();
        Check(!Valid(), "real repertoire");
        effect.spellRepertoire = null;
        effect.rulesetInvocation = Bare<RulesetInvocation>();
        Check(!Valid(), "real invocation");
    }

    private sealed class Hero : RulesetCharacterHero
    {
        internal FeatureDefinitionMagicAffinity Affinity;
        public override void EnumerateFeaturesToBrowse<T>(List<FeatureDefinition> featuresToBrowse,
            Dictionary<FeatureDefinition, FeatureOrigin> featuresOrigin)
        {
            featuresToBrowse.Clear();
            featuresToBrowse.Add(Affinity);
        }
    }

    // Install only the production patches exercised here. The headless process has no game UI,
    // database, mod startup, or other patches that could supply the expected rolls or advancement.
    private static void Advancement(string mod)
    {
        var assembly = Assembly.LoadFrom(mod);
        var harmony = new Harmony("fb.tests.devicespell");
        foreach (var patch in new[] { "DeviceEffectLevelPatch", "ComputeTargetParameter_Patch",
                     "SaveDC_Getter_Patch", "MagicAttackBonus_Getter_Patch", "MagicAttackTrends_Getter_Patch", "RulesetEffectSpell_Constructor4_Patch", "DeviceFormAbilityPatch", "ScrollSourceAbilityPatch" })
        {
            harmony.CreateClassProcessor(assembly.GetType(
                "SolastaUnfinishedBusiness.Patches.RulesetEffectSpellPatcher+" + patch, true)).Patch();
        }

        var spell = Bare<SpellDefinition>();
        spell.cachedName = "WarListFixture";
        spell.spellLevel = 3;
        spell.effectDescription = new EffectDescription
        {
            targetType = TargetType.Individuals, targetParameter = 1,
            effectAdvancement = new EffectAdvancement { effectIncrementMethod = EffectIncrementMethod.PerAdditionalSlotLevel,
                incrementMultiplier = 1, additionalTargetsPerIncrement = 1 }
        };
        var hero = Bare<Hero>();
        hero.Affinity = Bare<FeatureDefinitionMagicAffinity>();
        hero.Affinity.usesWarList = true;
        hero.Affinity.warListSlotBonus = 2;
        hero.Affinity.warListSpells = new List<string> { spell.cachedName };

        var device = Transfer(Fixture(true, -3), false);
        device.caster = hero;
        device.spellDefinition = spell;
        Check(device.SaveDC == 17 && device.MagicAttackBonus == -3, "patched roll getters on receiver");
        Check(device.EffectLevel == 5 && device.ComputeTargetParameter() == 3, "restored device uses only extra charges");
        device.Attributes.Clear();
        device.originItem = Bare<RulesetItemDevice>();
        Check(device.EffectLevel == 5 && device.ComputeTargetParameter() == 3, "live device agrees");
        device.originItem = null;
        device.spellRepertoire = Bare<RulesetSpellRepertoire>();
        Check(device.EffectLevel == 7 && device.ComputeTargetParameter() == 5, "repertoire retains war-list delta");
    }

    private static void Casts()
    {
        var hero = Bare<Hero>();
        hero.attributes = new Dictionary<string, RulesetAttribute>
        {
            ["Intelligence"] = DeviceSpellSnapshot.Scalar(8),
            ["Wisdom"] = DeviceSpellSnapshot.Scalar(18)
        };
        hero.spellRepertoires = new List<RulesetSpellRepertoire>();
        var spell = Bare<SpellDefinition>();
        spell.cachedName = "RepeatedSpell";
        spell.spellLevel = 2;
        spell.effectDescription = new EffectDescription();
        var item = Bare<RulesetItemDevice>();
        item.itemDefinition = Bare<ItemDefinition>();
        // The game's device breakdown names its entry after the item definition.
        item.itemDefinition.cachedName = "DeviceFixture";
        item.itemDefinition.usableDeviceDescription = new UsableDeviceDescription
        {
            usableDeviceTags = new List<string> { "Scroll" }, saveDC = 14, magicAttackBonus = 3
        };
        RulesetEffectSpell Cast() => new RulesetEffectSpell(hero, item, spell, 1);
        var definition = item.itemDefinition;
        var description = definition.usableDeviceDescription;
        var tags = description.usableDeviceTags;
        description.usableDeviceTags = null;
        Check(Cast().Attributes.Count == 0, "missing device tags skip capture");
        definition.usableDeviceDescription = null;
        Check(Cast().Attributes.Count == 0, "missing device description skips capture");
        item.itemDefinition = null;
        Check(Cast().Attributes.Count == 0, "missing item definition skips capture");
        item.itemDefinition = definition;
        definition.usableDeviceDescription = description;
        description.usableDeviceTags = tags;
        var orphan = Cast();
        Check(orphan.SaveDC == 10 && orphan.MagicAttackBonus == 0, "no matching repertoire");

        var list = Bare<SpellListDefinition>();
        list.spellsByLevel = new List<SpellListDefinition.SpellsByLevelDuplet>();
        RulesetSpellRepertoire Repertoire(string ability, int dc, int attack)
        {
            var r = Bare<RulesetSpellRepertoire>();
            r.spellCastingClass = Bare<CharacterClassDefinition>();
            r.spellCastingFeature = Bare<FeatureDefinitionCastSpell>();
            r.spellCastingFeature.spellListDefinition = list;
            r.spellCastingFeature.spellcastingAbility = ability;
            r.saveDC = dc;
            r.spellAttackBonus = attack;
            r.formAbilityBonus = dc - 13;
            r.autoPreparedSpells = new List<SpellDefinition> { spell };
            return r;
        }

        var first = Repertoire("Intelligence", 17, -2);
        hero.spellRepertoires.Add(first);
        hero.spellRepertoires.Add(Repertoire("Wisdom", 19, 7));
        var scroll = Cast();
        Check(scroll.SaveDC == 17 && scroll.MagicAttackBonus == -2, "auto-prepared first multiclass match on unregistered caster");
        first.saveDC = 12;
        first.spellAttackBonus = 1;
        var later = Cast();
        Check(later.SaveDC == 12 && later.MagicAttackBonus == 1 && scroll.SaveDC == 17 && scroll.MagicAttackBonus == -2,
            "equipment changes affect only subsequent casts");

        list.spellsByLevel.Add(new SpellListDefinition.SpellsByLevelDuplet { spells = new List<SpellDefinition> { spell } });
        Check(scroll.ComputeSourceAbilityBonus(hero) == 4 && scroll.GetFormAbilityBonus(hero) == 4, "live scroll roll inputs");
        scroll.originItem = null;
        Check(scroll.ComputeSourceAbilityBonus(hero) == 4 && scroll.GetFormAbilityBonus(hero) == 4, "lost scroll roll inputs");
        // Vanilla returns no breakdown without an item or repertoire; the stored bonus becomes one spell entry.
        Check(scroll.MagicAttackTrends is { Count: 1 } lost && lost[0].value == -2 &&
              lost[0].sourceType == FeatureSourceType.Spell && ReferenceEquals(lost[0].source, spell),
            "lost scroll breakdown equals stored bonus");

        item.itemDefinition.usableDeviceDescription.usableDeviceTags.Clear();
        var wand = Cast();
        var database = new Database<SpellDefinition>();
        database.valuesTable.Add(spell.cachedName, spell);
        DatabaseRepository.databases.Add(typeof(SpellDefinition), database);
        try
        {
            var restored = Transfer(Cast(), true);
            Check(restored.SpellDefinition == spell && restored.OriginItem == null &&
                restored.SaveDC == 14 && restored.MagicAttackBonus == 3, "persistent transfer of a fresh device cast");

            // Use distinct device objects with the same GUID and different bonuses, so reading
            // the receiver's live device instead of the captured pair would fail the roll check.
            var receiverItem = Bare<RulesetItemDevice>();
            item.guid = receiverItem.guid = 121;
            receiverItem.itemDefinition = Bare<ItemDefinition>();
            receiverItem.itemDefinition.usableDeviceDescription = new UsableDeviceDescription
            {
                usableDeviceTags = new List<string>(), saveDC = 20, magicAttackBonus = 9
            };
            var entities = Bare<RulesetEntityManager>();
            entities.rulesetEntities = new Dictionary<ulong, RulesetEntity> { [item.guid] = item };
            ServiceRepository.AddService<IRulesetEntityService>(entities);
            try
            {
                var received = Transfer(Cast(), false, () => entities.rulesetEntities[item.guid] = receiverItem);
                Check(ReferenceEquals(received.OriginItem, receiverItem) && received.SpellDefinition == spell &&
                    received.SaveDC == 14 && received.MagicAttackBonus == 3, "resolved peer item retains sender rolls");
            }
            finally
            {
                ServiceRepository.RemoveService<IRulesetEntityService>();
            }
        }
        finally
        {
            DatabaseRepository.databases.Remove(typeof(SpellDefinition));
        }
        Check(wand.SaveDC == 14 && wand.MagicAttackBonus == 3, "fixed device spell");
        // A live breakdown that still adds up to the stored bonus is kept as the game built it.
        Check(wand.MagicAttackTrends is { Count: 1 } live && live[0].value == 3 &&
              live[0].sourceType == FeatureSourceType.Equipment, "matching live device breakdown kept");
        item.itemDefinition.usableDeviceDescription.saveDC = -1;
        item.itemDefinition.usableDeviceDescription.magicAttackBonus = -1;
        spell.effectDescription.difficultyClassComputation = EffectDifficultyClassComputation.FixedValue;
        spell.effectDescription.fixedSavingThrowDifficultyClass = 16;
        var dynamicWand = Cast();
        Check(dynamicWand.SaveDC == 16 && dynamicWand.MagicAttackBonus == first.spellAttackBonus,
            "cast captures both dynamic-device postfix results");
        // The item now carries a dynamic bonus, so its live breakdown no longer adds up to the stored 3.
        Check(wand.MagicAttackTrends is { Count: 1 } changed && changed[0].value == 3 &&
              changed[0].sourceType == FeatureSourceType.Spell, "changed live breakdown replaced by stored bonus");
        wand.originItem = null;
        Check(wand.ComputeSourceAbilityBonus(hero) == -1 && wand.GetFormAbilityBonus(hero) == 4,
            "non-scroll source keeps Intelligence while form uses character repertoire");
    }
    // Named envelopes write a minimal vanilla Game/Campaign/Party/CharactersList/.../SpellsCastByMe
    // path. Its leaf is the actual effect serializer, so every new attribute byte reaches the classifier.
    private sealed class Envelope : ISerializable
    {
        internal Action<IElementsSerializer> Write;
        public void SerializeAttributes(IAttributesSerializer s, IVersionProvider v) { }
        public void SerializeElements(IElementsSerializer s, IVersionProvider v) => Write(s);
    }

    private static Envelope Node(Action<IElementsSerializer> write) => new Envelope { Write = write };

    private static void Classification()
    {
        var type = typeof(SaveDependencyClassifier);
        const BindingFlags fields = BindingFlags.Static | BindingFlags.NonPublic;
        type.GetField("_ready", fields).SetValue(null, true);
        var added = type.GetField("Added", fields).GetValue(null);
        added.GetType().GetMethod("Add", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(added, new object[] { "CampaignDefinition", "ModOnlyCampaign" });

        foreach (var marked in new[] { false, true })
        foreach (var dependent in new[] { false, true })
        {
            var effect = marked ? Fixture(true, -3) : new RulesetEffectSpell();
            var actor = Node(s => s.SerializeElement("SpellsCastByMe", new List<RulesetEffectSpell> { effect }));
            var character = Node(s => s.SerializeElement("RulesetCharacter", actor));
            var party = Node(s => s.SerializeElement("CharactersList", new List<Envelope> { character }));
            var campaign = Node(s => s.SerializeElement("Party", party));
            var stream = new MemoryStream();
            var writer = SerializerFor(stream, Serializer.SerializationMode.Write, true);
            writer.SerializeElement("Game", Node(s => s.SerializeElement("Campaign", campaign)));
            writer.SerializeElement("Session", Node(s => s.SerializeElement("CampaignDefinitionName",
                dependent ? "ModOnlyCampaign" : "")));
            Check(SaveDependencyClassifier.Classify(stream) ==
                (dependent ? SaveDependency.Required : SaveDependency.NoKnownDependency), "classifier marked=" + marked + " dependent=" + dependent);
        }
    }

    internal static int Run(string mod)
    {
        RoundTrips();
        VanillaProcess();
        Markers();
        Classification();
        Advancement(mod);
        Casts();
        Console.WriteLine(count + " checks passed");
        return 0;
    }
}
