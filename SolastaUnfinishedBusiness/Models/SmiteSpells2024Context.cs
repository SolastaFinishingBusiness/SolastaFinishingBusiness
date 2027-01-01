using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.LanguageExtensions;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.Spells;
using SolastaUnfinishedBusiness.Subclasses;
using static ActionDefinitions;
using static RuleDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper;

namespace SolastaUnfinishedBusiness.Models;

public static class SmiteSpells2024Context
{
    private static readonly List<SpellDefinition> AlLSmiteSpells = [];

    internal static readonly List<SpellDefinition> SmiteSpells =
    [
        SpellDefinitions.BrandingSmite
    ];

    internal static readonly List<FeatureDefinitionAdditionalDamage> SmiteDamages =
    [
        FeatureDefinitionAdditionalDamages.AdditionalDamageBrandingSmite
    ];

    internal static readonly List<ConditionDefinition> SmiteConditions = [];

    internal static readonly ConditionDefinition ConditionMarkUsedFreeSmite = ConditionDefinitionBuilder
        .Create("ConditionMarkUsedFreeSmite")
        .SetGuiPresentationNoContent(true)
        .SetSilent(Silent.Always)
        .SetSpecialDuration(DurationType.UntilLongRest)
        .AddToDB();

    internal static void LateLoad()
    {
        AlLSmiteSpells.Add(Tabletop2024Context.DivineSmiteSpell);
        AlLSmiteSpells.Add(SpellDefinitions.BrandingSmite);
        AlLSmiteSpells.Add(SpellsContext.WrathfulSmite);
        AlLSmiteSpells.Add(SpellsContext.ThunderousSmite);
        AlLSmiteSpells.Add(SpellsContext.SearingSmite);
        AlLSmiteSpells.Add(SpellsContext.StaggeringSmite);
        AlLSmiteSpells.Add(SpellsContext.BanishingSmite);
        AlLSmiteSpells.Add(SpellsContext.BlindingSmite);

        SwitchSmiteSpells();
    }

    internal static void SwitchSmiteSpells()
    {
        ApplySmiteDefinitions();
        Global.RefreshControlledCharacter();
    }

    // Shared rule changes must not refresh a different selected character on each peer.
    internal static void ApplySmiteDefinitions()
    {
        if (Main.Settings.EnableSmiteSpells2024)
        {
            SmiteSpells.ForEach(SwitchSmiteSpellOn);
            SmiteDamages.ForEach(SwitchSmiteDamageOn);
            SmiteConditions.ForEach(SwitchSmiteConditionOn);

            SpellBuilders.PowerThunderousSmite.activationTime = ActivationTime.OnAttackHitAuto;
            SpellBuilders.AdditionalDamageWrathfulSmite.specificDamageType = DamageTypeNecrotic;
            SpellsContext.WrathfulSmite.schoolOfMagic = SchoolNecromancy;
            SpellsContext.WrathfulSmite.GuiPresentation.description = "Spell/&WrathfulSmiteDescription";
        }
        else
        {
            SmiteSpells.ForEach(SwitchSmiteSpellOff);
            SmiteDamages.ForEach(SwitchSmiteDamageOff);
            SmiteConditions.ForEach(SwitchSmiteConditionOff);

            SpellBuilders.PowerThunderousSmite.activationTime = ActivationTime.OnAttackHitMeleeAuto;
            SpellBuilders.AdditionalDamageWrathfulSmite.specificDamageType = DamageTypePsychic;
            SpellsContext.WrathfulSmite.schoolOfMagic = SchoolEvocation;
            // the 2014 spell deals psychic damage, as the switch above sets
            SpellsContext.WrathfulSmite.GuiPresentation.description = "Spell/&WrathfulSmite2014Description";
        }

        return;

        static void SwitchSmiteSpellOn(SpellDefinition spell)
        {
            spell.castingTime = ActivationTime.OnAttackHit;
            spell.requiresConcentration = false;
            spell.effectDescription.speedParameter = -1;
        }

        static void SwitchSmiteSpellOff(SpellDefinition spell)
        {
            spell.castingTime = ActivationTime.BonusAction;
            spell.requiresConcentration = true;
            spell.effectDescription.speedParameter = 4.5f;
        }

        static void SwitchSmiteDamageOn(FeatureDefinitionAdditionalDamage damage)
        {
            damage.requiredProperty = RestrictedContextRequiredProperty.None;

            damage.SetSubFeatureOfType<OathOfDemonHunter.ValidateSmiteDamageForDemonHunter>(null);
        }

        static void SwitchSmiteDamageOff(FeatureDefinitionAdditionalDamage damage)
        {
            damage.requiredProperty = RestrictedContextRequiredProperty.MeleeWeapon;

            // Add custom validator to allow Oath of Demon Hunter to use crossbows in non-2024 mode
            damage.SetSubFeatureOfType<OathOfDemonHunter.ValidateSmiteDamageForDemonHunter>(
                new OathOfDemonHunter.ValidateSmiteDamageForDemonHunter());
        }


        static void SwitchSmiteConditionOn(ConditionDefinition condition)
        {
            condition.silentWhenAdded = true;
            condition.silentWhenRemoved = true;
        }

        static void SwitchSmiteConditionOff(ConditionDefinition condition)
        {
            condition.silentWhenAdded = false;
            condition.silentWhenRemoved = false;
        }
    }

    internal static IEnumerator OnAttackHitConfirmed(GameLocationBattleManager battleManager,
        GameLocationCharacter attacker,
        GameLocationCharacter defender,
        RulesetAttackMode attackMode,
        bool criticalHit,
        bool rangedAttack)
    {
        if (attackMode == null) { yield break; }

        var weapon = attackMode.SourceDefinition as ItemDefinition;

        //Only attacks with melee weapons or unarmed are supported (can be thrown melee weapon)
        if (rangedAttack
            && weapon != null
            && weapon.WeaponDescription?.WeaponTypeDefinition?.WeaponProximity != AttackProximity.Melee)
        {
            //Demon Hunter can use Smite spells on crossbows
            if (!OathOfDemonHunter.IsEnergyCrossbowBoltActive(attacker.RulesetCharacter,
                    attackMode.sourceObject as RulesetItem,
                    attackMode))
            {
                yield break;
            }
        }

        var attackerCharacter = attacker.RulesetCharacter;

        //Not a crit and smite toggle is enabled but turned off - skip
        if (!criticalHit && Main.Settings.AddPaladinSmiteToggle &&
            !attackerCharacter.IsToggleEnabled((Id)ExtraActionId.PaladinSmiteToggle))
        {
            yield break;
        }

        //Cannot cast or is silenced - skip
        if (!attacker.RulesetCharacter.IsComponentVerbalValid(Tabletop2024Context.DivineSmiteSpell, out _)
            || !attacker.RulesetCharacter.CanCastSpells())
        {
            yield break;
        }

        //Can we cast BA smite spell? (doesn't check if we have spell prepared - GetSmiteOptions is used for that)
        if (GetSmiteStatus(attacker) != ActionStatus.Available)
        {
            yield break;
        }

        //Can't smite if you are spending BA on this attack (slight conflict with `Nick` mastery)
        if (attackMode.actionType == ActionType.Bonus)
        {
            yield break;
        }

        var ruleService = ServiceRepository.GetService<IRulesetImplementationService>();
        var actionService = ServiceRepository.GetService<IGameLocationActionService>();

        //Wrong service, can't properly add custom reactions - should never trigger
        if (actionService is not GameLocationActionManager actionManager) { yield break; }

        var hasFreeUseDivineSmite = attackerCharacter.HasAnyFeature(Tabletop2024Context.DivineSmite2024AutoSpell);
        var freeUseDivineSmiteAvailable = !attackerCharacter.HasAnyConditionOfType(ConditionMarkUsedFreeSmite.Name);
        var smites = GetSmiteOptions(attackerCharacter, false,
            hasFreeUseDivineSmite && freeUseDivineSmiteAvailable);

        var availableSmites = smites.Where(x => x.Available).ToList();
        //No smites
        if (availableSmites.Count == 0) { yield break; }

        SpellDefinition smite;
        RulesetSpellRepertoire repertoire;

        CharacterActionParams reactionParams;
        int pendingRequests;
        //Need to choose smite
        if (availableSmites.Count > 1)
        {
            pendingRequests = actionManager.PendingReactionRequestGroups.Count;
            reactionParams = new CharacterActionParams(attacker, (Id)ExtraActionId.DoNothingFree)
            {
                IsReactionEffect = true
            };

            var selectRequest = new ReactionRequestSelectSmiteSpell(smites, reactionParams, attacker, defender);
            actionManager.AddInterruptRequest(selectRequest);

            yield return battleManager.WaitForReactions(attacker, actionManager, pendingRequests);

            //didn't confirm spell selection
            if (!reactionParams.ReactionValidated) { yield break; }

            var option = selectRequest.SelectedSubOption;
            smite = smites[option].Spell;
            repertoire = smites[option].Repertoire;

            // The hero's slots or the free use can change while the choice is open: the free use is read again for
            // the slot prompt that follows, the chosen smite is asked again, and no slot prompt is opened when it
            // can no longer be paid for.
            freeUseDivineSmiteAvailable = !attackerCharacter.HasAnyConditionOfType(ConditionMarkUsedFreeSmite.Name);

            if (!CanCastSmite(attackerCharacter, repertoire, smite,
                    hasFreeUseDivineSmite && freeUseDivineSmiteAvailable))
            {
                yield break;
            }
        }
        else
        {
            smite = availableSmites[0].Spell;
            repertoire = availableSmites[0].Repertoire;
        }

        pendingRequests = actionManager.PendingReactionRequestGroups.Count;

        reactionParams = battleManager.PrepareReactionParams(attacker, attacker, Id.CastBonus);
        reactionParams.IntParameter = 0;
        reactionParams.SpellRepertoire = repertoire;
        reactionParams.RulesetEffect =
            ruleService.InstantiateEffectSpell(attackerCharacter, repertoire, smite, 0, false);
        reactionParams.IsReactionEffect = true;

        hasFreeUseDivineSmite = hasFreeUseDivineSmite && smite == Tabletop2024Context.DivineSmiteSpell;
        var slotRequest = new ReactionRequestSelectSmiteSlot(reactionParams, hasFreeUseDivineSmite,
            freeUseDivineSmiteAvailable);
        actionManager.AddInterruptRequest(slotRequest);

        yield return battleManager.WaitForReactions(attacker, actionManager, pendingRequests);

        // Only the free Divine Smite row uses up the free use. That row is option 0 only when the prompt has it
        // (ReactionRequestSelectSmiteSlot puts it first for Divine Smite with the free use feature); without it,
        // option 0 is the first paid slot level, which must leave the free use alone.
        if (!reactionParams.ReactionValidated || !hasFreeUseDivineSmite || slotRequest.SelectedSubOption > 0)
        {
            yield break;
        }

        attackerCharacter.InflictCondition(ConditionMarkUsedFreeSmite.Name, DurationType.UntilLongRest, 0,
            TurnOccurenceType.EndOfTurn, AttributeDefinitions.TagEffect, attackerCharacter.Guid,
            attackerCharacter.CurrentFaction.Name, 1, attackerCharacter.Name, 0, 0, 0);
    }

    private static readonly HashSet<SpellDefinition> SpellsToBrowse = [];

    private static List<SmiteOption> GetSmiteOptions(RulesetCharacter character, bool divineSmiteOnly,
        bool canFreeUseDivineSmite)
    {
        List<SmiteOption> options = [];

        foreach (var repertoire in character.SpellRepertoires)
        {
            SpellsToBrowse.Clear();

            if (repertoire.SpellCastingFeature == null)
            {
                SpellsToBrowse.AddRange(repertoire.KnownSpells);
            }
            else if (repertoire.SpellCastingFeature.SpellReadyness == SpellReadyness.Prepared)
            {
                SpellsToBrowse.AddRange(repertoire.PreparedSpells);
            }
            else if (repertoire.SpellCastingFeature.SpellReadyness == SpellReadyness.AllKnown)
            {
                SpellsToBrowse.AddRange(repertoire.KnownSpells);
                SpellsToBrowse.AddRange(repertoire.AutoPreparedSpells);
            }

            SpellsToBrowse.AddRange(repertoire.ExtraSpellsByTag.SelectMany(x => x.Value));

            //Find smite spells
            foreach (var spell in SpellsToBrowse)
            {
                if (spell.ActivationTime == ActivationTime.OnAttackHit
                    && (!divineSmiteOnly || spell == Tabletop2024Context.DivineSmiteSpell))
                {
                    options.Add(new SmiteOption(spell, repertoire,
                        CanCastSmite(character, repertoire, spell, canFreeUseDivineSmite)));
                }
            }
        }

        // The choice travels to the other computers as a place in this list, so its order can't follow the language.
        options.Sort((a, b) => a.Spell.spellLevel == b.Spell.spellLevel
            ? Sorting.CompareSharedOrder(a.Spell, b.Spell)
            : a.Spell.spellLevel.CompareTo(b.Spell.spellLevel));

        return options;
    }

    // Whether "spell" in "repertoire" can be cast as a smite now: its components are valid, and either the free
    // Divine Smite use pays for it or the list has a slot it may use (SmiteSlotPays at some level). Asked of the
    // spell list the smite is in, whatever pays for that list: its own slots (a racial or feat list, a list that
    // gives no spell points, pact slots), or the spell points pool, whose lists mark a level as used while the pool
    // can't pay for it (SpellPointsContext.RebuildMarkers). The slot prompt that follows reads the same rule.
    private static bool CanCastSmite(
        RulesetCharacter character, RulesetSpellRepertoire repertoire, SpellDefinition spell,
        bool canFreeUseDivineSmite)
    {
        if (!character.AreSpellComponentsValid(spell))
        {
            return false;
        }

        if (canFreeUseDivineSmite && spell == Tabletop2024Context.DivineSmiteSpell)
        {
            return true;
        }

        var spellLevel = spell.SpellLevel;

        // up to the list's highest, then a level above it holding a Sorcerer's made slot (SmiteSlotPays)
        var lastLevel = Math.Max(SmiteMaxSlotLevel(repertoire, spellLevel), SharedSpellsContext.MaxMadeSlotLevel);

        for (var slotLevel = spellLevel; slotLevel <= lastLevel; slotLevel++)
        {
            if (SmiteSlotPays(repertoire, spellLevel, slotLevel))
            {
                return true;
            }
        }

        return false;
    }

    // The highest slot level a smite of "spellLevel" in "repertoire" can be cast with: the list's highest, or the
    // spell's own level for a list that can't upcast (ReactionChoiceContext.IsFixedLevel; the game's own reaction
    // prompts offer no higher level for it, ReactionRequestCastSpell.BuildSlotSubOptions IL_0044-0049).
    internal static int SmiteMaxSlotLevel(RulesetSpellRepertoire repertoire, int spellLevel)
    {
        return ReactionChoiceContext.IsFixedLevel(repertoire)
            ? spellLevel
            : repertoire.MaxSpellLevelOfSpellCastingLevel;
    }

    // Whether a slot of "slotLevel" pays for a smite of "spellLevel" from "repertoire": not below the spell's level,
    // not above the list's highest it may use (SmiteMaxSlotLevel) unless a Sorcerer's made slot is there
    // (SharedSpellsContext.HasMadeSlotAt; never for a list that can't upcast), and a slot of that level left. The
    // offer (CanCastSmite), the prompt's rows and its confirmation (ReactionRequestSelectSmiteSlot) all use this
    // rule.
    internal static bool SmiteSlotPays(RulesetSpellRepertoire repertoire, int spellLevel, int slotLevel)
    {
        if (repertoire == null || slotLevel < spellLevel)
        {
            return false;
        }

        if (slotLevel > SmiteMaxSlotLevel(repertoire, spellLevel))
        {
            return !ReactionChoiceContext.IsFixedLevel(repertoire) &&
                   SharedSpellsContext.HasMadeSlotAt(repertoire.GetCaster()?.GetOriginalHero(), repertoire, slotLevel);
        }

        repertoire.GetSlotsNumber(slotLevel, out var remaining, out _);

        return remaining > 0;
    }

    private static ActionStatus GetSmiteStatus(GameLocationCharacter caster)
  {
    var actionId = Id.CastBonus;
    var scope = ActionScope.Battle;
      
    var actionDefinition =
      ServiceRepository.GetService<IGameLocationActionService>().AllActionDefinitions[actionId];
    var actionType = actionDefinition.ActionType;
    
    
    var actionTypeStatus = caster.GetActionTypeStatus(actionDefinition.ActionType, scope);
    if (actionTypeStatus == ActionStatus.Unavailable
        || actionDefinition.ActionScope != ActionScope.All && actionDefinition.ActionScope != scope)
    {
        return ActionStatus.Unavailable;
    }

    if (actionDefinition.UsesPerTurn > 0 
        && caster.UsedSpecialFeatures.TryGetValue(actionDefinition.Name, out var value) 
        && value >= actionDefinition.UsesPerTurn)
    {
        return ActionStatus.Unavailable;
    }
    

    if (!caster.RulesetCharacter.CanCastSpells())
    {
        return ActionStatus.Unavailable;
    }

    var index = caster.currentActionRankByType[actionType];
    if (actionDefinition.RequiresAuthorization)
    {
      if (index >= caster.actionPerformancesByType[actionType].Count
          || !caster.actionPerformancesByType[actionType][index].AuthorizedActions.Contains(actionId))
      {
          return ActionStatus.Unavailable;
      }
    }
    else if (index >= caster.actionPerformancesByType[actionType].Count)
    {
        return ActionStatus.Unavailable;
    }


    if (index >= caster.actionPerformancesByType[actionType].Count)
    {
        Trace.LogAssertion("Not enough ranks for action type" + actionType);
        return ActionStatus.Unavailable;
    }

    if (!caster.actionPerformancesByType[actionType][index].CanPerformAction(actionId))
    {
        return ActionStatus.Unavailable;
    }

    return actionTypeStatus switch
    {
        ActionStatus.CannotPerform when !caster.IsSpecialAction(actionId) => ActionStatus.CannotPerform,
        ActionStatus.Spent when !caster.IsSpecialAction(actionId) => ActionStatus.Spent,
        _ => caster.CanOnlyUseCantrips ? ActionStatus.Unavailable : ActionStatus.Available
    };
  }

    internal static bool HasSmites(this RulesetCharacter character)
    {
        if (character is not RulesetCharacterHero hero) { return false; }

        if (!Main.Settings.AddPaladinSmiteToggle) { return false; }

        if (hero.ClassesHistory.Contains(CharacterClassDefinitions.Paladin)) { return true; }

        if (!Main.Settings.EnableSmiteSpells2024) { return false; }

        return hero.SpellRepertoires.Any(repertoire =>
            AlLSmiteSpells.Any(spell => repertoire.HasKnowledgeOfSpell(spell) && repertoire.IsSpellReady(spell)));
    }
}

internal readonly struct SmiteOption(SpellDefinition spell, RulesetSpellRepertoire repertoire, bool available)
{
    public SpellDefinition Spell { get; } = spell;
    public RulesetSpellRepertoire Repertoire { get; } = repertoire;
    public bool Available { get; } = available;
}

internal class ReactionRequestSelectSmiteSpell : ReactionRequest
{
    internal const string Name = "SmiteSpellSelect";

    internal readonly List<SmiteOption> Smites;
    private readonly GuiCharacter _attacker;
    private readonly GuiCharacter _defender;
    private int _selectedOption;

    public ReactionRequestSelectSmiteSpell(List<SmiteOption> smites, CharacterActionParams reactionParams,
        GameLocationCharacter attacker, GameLocationCharacter defender) : base(Name, reactionParams)
    {
        Smites = smites;
        _attacker = new GuiCharacter(attacker);
        _defender = new GuiCharacter(defender);
        BuildSuboptions();
    }

    private void BuildSuboptions()
    {
        SubOptionsAvailability.Clear();

        reactionParams.SpellRepertoire = new RulesetSpellRepertoire();

        for (var index = 0; index < Smites.Count; index++)
        {
            var smite = Smites[index];
            SubOptionsAvailability.Add(index, smite.Available);
        }

        foreach (var pair in SubOptionsAvailability.Where(pair => pair.Value))
        {
            SelectSubOption(pair.Key);
            break;
        }
    }

    public override void SelectSubOption(int option)
    {
        ReactionParams.RulesetEffect?.Terminate(false);
        _selectedOption = option;
    }

    public override int SelectedSubOption => _selectedOption;

    public override string SuboptionTag => "DivineSmiteSelect";

    public override string FormatTitle()
    {
        return Gui.Localize("Reaction/&SpendSpellSlotDivineSmiteReactTitle");
    }

    public override string FormatDescription()
    {
        return Gui.Format("Reaction/&ReactionDivineSmite2024SelectDescription", _attacker.Name, _defender.Name);
    }

    public override string FormatReactTitle()
    {
        return Gui.Localize("Feedback/&AdditionalDamageDivineSmiteFormat");
    }

    public override string FormatReactDescription()
    {
        return Gui.Localize("Reaction/&ReactionDivineSmite2024SelectReactDescription");
    }
}

internal class ReactionRequestSelectSmiteSlot : ReactionRequestCastSpell
{
    private readonly bool _hasFreeUse;
    private readonly bool _freeUseAvailable;
    public const string Name = "SmiteSlotSelect";
    private readonly string _spellName;
    private int _spellLevel;
    private int _selectedOption = -1;

    public ReactionRequestSelectSmiteSlot(CharacterActionParams actionParams, bool hasFreeUse, bool freeUseAvailable)
        : base(Name, actionParams)
    {
        _hasFreeUse = hasFreeUse;
        _freeUseAvailable = freeUseAvailable;
        var spellEffect = (ReactionParams.RulesetEffect as RulesetEffectSpell)!;
        _spellName = spellEffect.SpellDefinition.GuiPresentation.Title;

        BuildSlotSubOptions();
    }

    private new void BuildSlotSubOptions()
    {
        _selectedOption = -1;
        SubOptionsAvailability.Clear();
        if (reactionParams.RulesetEffect is not RulesetEffectSpell spellEffect) { return; }

        var spellRepertoire = spellEffect.SpellRepertoire;
        var spell = spellEffect.SpellDefinition;
        _spellLevel = spell.SpellLevel;
        // a list that can't upcast lists the spell's own level only
        var maxSpellLevel = SmiteSpells2024Context.SmiteMaxSlotLevel(spellRepertoire, _spellLevel);

        var preSelected = -1;
        var index = 0;
        if (_hasFreeUse)
        {
            index++;
            SubOptionsAvailability.Add(0, _freeUseAvailable);
            if (_freeUseAvailable) { preSelected = 0; }
        }

        for (var slotLevel = _spellLevel; slotLevel <= maxSpellLevel; ++slotLevel, ++index)
        {
            var hasSlots = SmiteSpells2024Context.SmiteSlotPays(spellRepertoire, _spellLevel, slotLevel);
            SubOptionsAvailability.Add(slotLevel, hasSlots);
            if (preSelected < 0 && hasSlots) { preSelected = index; }
        }

        // a level above the list's highest only where a Sorcerer's made slot is (the rows can then skip levels, so
        // SelectSubOption reads the level from the row keys)
        for (var slotLevel = Math.Max(_spellLevel, maxSpellLevel + 1);
             slotLevel <= SharedSpellsContext.MaxMadeSlotLevel;
             ++slotLevel)
        {
            if (!SmiteSpells2024Context.SmiteSlotPays(spellRepertoire, _spellLevel, slotLevel))
            {
                continue;
            }

            SubOptionsAvailability.Add(slotLevel, true);
            if (preSelected < 0) { preSelected = index; }
            ++index;
        }

        // the pact slot level's row spends a pact slot first (PactChoiceContext.PactFirstAt): it is there and
        // available while a pact slot pays, also where the list's slots don't reach
        reactionParams.IntParameter2 = 0;

        var hero = Character.RulesetCharacter.GetOriginalHero();
        var pactLevel = SharedSpellsContext.GetWarlockSpellLevel(hero);

        if (PactChoiceContext.PactFirstAt(hero, spellRepertoire, spell, pactLevel))
        {
            PactChoiceContext.EnsurePactLevelRow(SubOptionsAvailability, pactLevel, ref preSelected);
            if (preSelected < 0) { preSelected = SubOptionsAvailability.Keys.ToList().IndexOf(pactLevel); }
        }

        if (preSelected >= 0) { SelectSubOption(preSelected); }
    }

    public override void SelectSubOption(int option)
    {
        if (reactionParams.RulesetEffect is not RulesetEffectSpell spellEffect) { return; }

        _selectedOption = option;

        // the row keys are the slot levels in order (0 for the free row), with gaps where a made slot stands alone
        // above the list's highest level; the same keys on every computer, so a replayed index gives the same level
        var levels = SubOptionsAvailability.Keys.ToArray();

        if (option < 0 || option >= levels.Length)
        {
            return;
        }

        // whether a pact slot pays is decided when the answer is handled (PactChoiceContext.MarkAnswer)
        spellEffect.SlotLevel = levels[option];
        reactionParams.IntParameter2 = 0;
    }

    public override int SelectedSubOption => _selectedOption;
    public override string SuboptionTag => "DivineSmite";

    // Whether the free Divine Smite can be taken now: the prompt offers it and the use isn't spent. Read again
    // each time, so a use spent while the prompt is open counts.
    private bool FreeUseAvailableNow =>
        _hasFreeUse &&
        !Character.RulesetCharacter.HasAnyConditionOfType(SmiteSpells2024Context.ConditionMarkUsedFreeSmite.Name);

    // Whether the request's spell list pays for the smite with a slot of "slotLevel", by the rule BuildSlotSubOptions
    // lists the rows with (SmiteSpells2024Context.SmiteSlotPays).
    private bool HasSlotAt(RulesetSpellRepertoire spellRepertoire, int slotLevel)
    {
        return SmiteSpells2024Context.SmiteSlotPays(spellRepertoire, _spellLevel, slotLevel);
    }

    // Whether the choice the request holds can be paid for: the free row (slot level 0, only when the prompt has
    // it) while the free use is unspent, or a paid level with a slot left (ReactionChoiceContext, which checks the
    // confirmation on every computer).
    internal bool IsCurrentChoiceLegal()
    {
        if (reactionParams.RulesetEffect is not RulesetEffectSpell spellEffect)
        {
            return true;
        }

        var slotLevel = spellEffect.SlotLevel;

        if (_hasFreeUse && slotLevel == 0)
        {
            return FreeUseAvailableNow;
        }

        if (reactionParams.IntParameter2 == PactChoiceContext.PactCastMark)
        {
            return SharedSpellsContext.HasPactSlotLeft(Character.RulesetCharacter.GetOriginalHero());
        }

        return HasSlotAt(spellEffect.SpellRepertoire, slotLevel);
    }

    // Whether any row of the prompt can be paid for: the free use, or one of the paid levels it lists.
    internal bool HasLegalChoice()
    {
        if (FreeUseAvailableNow)
        {
            return true;
        }

        var spellRepertoire = (reactionParams.RulesetEffect as RulesetEffectSpell)?.SpellRepertoire;

        var hero = Character.RulesetCharacter.GetOriginalHero();
        var spell = (reactionParams.RulesetEffect as RulesetEffectSpell)?.SpellDefinition;

        return SubOptionsAvailability.Keys.Any(slotLevel =>
            slotLevel > 0 &&
            (HasSlotAt(spellRepertoire, slotLevel) ||
             PactChoiceContext.PactFirstAt(hero, spellRepertoire, spell, slotLevel)));
    }

    public override string FormatTitle()
    {
        return Gui.Localize(_spellName);
    }

    public override string FormatDescription()
    {
        return "";
    }

    public override string FormatReactTitle()
    {
        return Gui.Localize("Feedback/&AdditionalDamageDivineSmiteFormat");
    }

    public override string FormatReactDescription()
    {
        return Gui.Format("Reaction/&ReactionDivineSmite2024SlotReactDescription", _spellName);
    }
}
