using System.Linq;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.Behaviors;

namespace SolastaUnfinishedBusiness.Api.GameExtensions;

public static class RulesetSpellRepertoireExtensions
{
    public static RulesetCharacter GetCaster(this RulesetSpellRepertoire repertoire)
    {
        return EffectHelpers.GetCharacterByGuid(repertoire?.CharacterInventory?.BearerGuid ?? 0)
               ?? Global.InspectedHero;
    }

    // Whether the list has the spell ready to cast, by the rule the game follows when it gathers what a list can
    // cast (RulesetCharacter.EnumerateUsableSpells IL_0087-01a7, SpellRepertoireLine.Bind): a known cantrip; a
    // prepared spell of a list that prepares; a known or always prepared spell of a list that casts all it knows;
    // any extra spell. A spell a Wizard has scribed but not prepared is known and not ready.
    public static bool HasSpellReady(this RulesetSpellRepertoire repertoire, SpellDefinition spell)
    {
        if (spell.SpellLevel == 0 && repertoire.KnownCantrips.Contains(spell))
        {
            return true;
        }

        var feature = repertoire.SpellCastingFeature;
        var ready = !feature
            ? repertoire.KnownSpells.Contains(spell)
            : feature.SpellReadyness switch
            {
                RuleDefinitions.SpellReadyness.Prepared => repertoire.PreparedSpells.Contains(spell),
                RuleDefinitions.SpellReadyness.AllKnown => repertoire.KnownSpells.Contains(spell) ||
                                                          repertoire.AutoPreparedSpells.Contains(spell),
                _ => false
            };

        return ready || repertoire.ExtraSpellsByTag.Values.Any(x => x.Contains(spell));
    }

    [CanBeNull]
    public static CharacterClassDefinition GetCastingClass(this RulesetSpellRepertoire repertoire)
    {
        return repertoire.SpellCastingFeature.GetFirstSubFeatureOfType<ClassHolder>()?.Class
               ?? repertoire.SpellCastingClass;
    }

    public static bool AtLeastOneSpellSlotAvailable(this RulesetSpellRepertoire repertoire)
    {
        for (var spellLevel = 1;
             spellLevel <= repertoire.MaxSpellLevelOfSpellCastingLevel;
             spellLevel++)
        {
            repertoire.GetSlotsNumber(spellLevel, out var remaining, out _);

            if (remaining <= 0)
            {
                continue;
            }

            return true;
        }

        return false;
    }
}
