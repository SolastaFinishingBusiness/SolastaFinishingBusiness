using SolastaUnfinishedBusiness.Api.ModKit;
using SolastaUnfinishedBusiness.Models;

namespace SolastaUnfinishedBusiness.Displays;

internal static class RulesDisplay
{
    private static readonly string[] CriticalHitOptions = ["0", "1", "2", "3"];
    private static readonly string[] SenseNormalVisionOptions = ["12", "24", "48"];

    internal static void DisplayRules()
    {
        int intValue;

        UI.Label();
        UI.Label();

        var toggle = MenuDraft.Shared.EnableEpicPointsAndArray;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableEpicPointsAndArray"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableEpicPointsAndArray = toggle;
            MenuDraft.Run(() => RulesContext.SwitchEpicArray());
        }

        toggle = MenuDraft.Shared.EnableLevel20;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableLevel20"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableLevel20 = toggle;
        }

        toggle = MenuDraft.Shared.EnableMulticlass;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableMulticlass"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableMulticlass = toggle;
            MenuDraft.Shared.MaxAllowedClasses = MulticlassContext.DefaultClasses;
            MenuDraft.Shared.EnableMinInOutAttributes = true;
            MenuDraft.Shared.DisplayAllKnownSpellsDuringLevelUp = true;
            MenuDraft.Shared.DisplayPactSlotsOnSpellSelectionPanel = true;
            MenuDraft.Shared.AlwaysSpendPactSlotsFirst = true;
        }

        if (MenuDraft.Shared.EnableMulticlass)
        {
            UI.Label();

            intValue = MenuDraft.Shared.MaxAllowedClasses;
            if (UI.Slider(Gui.Localize("ModUi/&MaxAllowedClasses"), ref intValue,
                    MulticlassContext.MinClasses, MulticlassContext.MaxClasses, MulticlassContext.DefaultClasses,
                    "", UI.AutoWidth()))
            {
                //For some reason Math.Clamp is not available
                MenuDraft.Shared.MaxAllowedClasses = intValue switch
                {
                    < MulticlassContext.MinClasses => MulticlassContext.MinClasses,
                    > MulticlassContext.MaxClasses => MulticlassContext.MaxClasses,
                    _ => intValue
                };
            }

            UI.Label();

            toggle = MenuDraft.Shared.DisplayAllKnownSpellsDuringLevelUp;
            if (UI.Toggle(Gui.Localize("ModUi/&DisplayAllKnownSpellsDuringLevelUp"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.DisplayAllKnownSpellsDuringLevelUp = toggle;
            }

            toggle = MenuDraft.Shared.DisplayPactSlotsOnSpellSelectionPanel;
            if (UI.Toggle(Gui.Localize("ModUi/&DisplayPactSlotsOnSpellSelectionPanel"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.DisplayPactSlotsOnSpellSelectionPanel = toggle;
            }

            toggle = MenuDraft.Shared.EnableMinInOutAttributes;
            if (UI.Toggle(Gui.Localize("ModUi/&EnableMinInOutAttributes"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.EnableMinInOutAttributes = toggle;
            }

            toggle = MenuDraft.Shared.AlwaysSpendPactSlotsFirst;
            if (UI.Toggle(Gui.Localize("ModUi/&AlwaysSpendPactSlotsFirst"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.AlwaysSpendPactSlotsFirst = toggle;
            }

            if (!MenuDraft.Shared.AlwaysSpendPactSlotsFirst)
            {
                UI.Label();
                UI.Label(Gui.Localize("ModUi/&MulticlassKeyHelp"));    
            }
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnableActionSwitching;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableActionSwitching"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableActionSwitching = toggle;
        }

        toggle = MenuDraft.Shared.DontEndTurnAfterReady;
        if (UI.Toggle(Gui.Localize("ModUi/&DontEndTurnAfterReady"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.DontEndTurnAfterReady = toggle;
        }

        toggle = MenuDraft.Shared.EnableUnlimitedInventoryActions;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableUnlimitedInventoryActions"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableUnlimitedInventoryActions = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnableProneAction;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableProneAction"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableProneAction = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchProneAction());
        }

        toggle = MenuDraft.Shared.EnableGrappleAction;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableGrappleAction"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableGrappleAction = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchGrappleAction());
        }

        toggle = MenuDraft.Shared.EnableHelpAction;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableHelpAction"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableHelpAction = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchHelpPower());
        }

        toggle = MenuDraft.Shared.EnableRespecAction;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableRespecAction"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableRespecAction = toggle;
            MenuDraft.Run(() => ToolsContext.SwitchRespec());
        }

        toggle = MenuDraft.Shared.EnableLevelDownAction;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableLevelDownAction"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableLevelDownAction = toggle;
            MenuDraft.Run(() => LevelDownContext.SwitchLevelDown());
        }

        toggle = MenuDraft.Shared.EnableUnarmedMainAttackAction;
        if (UI.Toggle(Gui.Localize(Gui.Localize("ModUi/&EnableUnarmedMainAttackAction")), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableUnarmedMainAttackAction = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.UseOfficialAdvantageDisadvantageRules;
        if (UI.Toggle(Gui.Localize("ModUi/&UseOfficialAdvantageDisadvantageRules"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.UseOfficialAdvantageDisadvantageRules = toggle;
            MenuDraft.Shared.UseOfficialFlankingRulesAlsoForRanged = false;
        }

        toggle = MenuDraft.Shared.EnableSmiteSpells2024;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableSmiteSpells2024"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableSmiteSpells2024 = toggle;
            MenuDraft.Run(() => SmiteSpells2024Context.SwitchSmiteSpells());
        }

        if (MenuDraft.Shared.EnableSmiteSpells2024)
        {
            toggle = MenuDraft.Shared.AddPaladinSmiteToggle;
            if (UI.Toggle(" + " + Gui.Localize("ModUi/&AddPaladinSmiteToggle"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.AddPaladinSmiteToggle = toggle;
                MenuDraft.Run(() => Global.RefreshControlledCharacter());
            }
        }

        toggle = MenuDraft.Shared.UseAlternateSpellPointsSystem;
        if (UI.Toggle(Gui.Localize("ModUi/&UseAlternateSpellPointsSystem"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.UseAlternateSpellPointsSystem = toggle;
        }

        // the default applies whether it is on or off, so its explanation and the points table always show
        UI.Label(Gui.Localize("ModUi/&UseAlternateSpellPointsSystemDefaultHelp"));
        UI.Label(Gui.Localize("ModUi/&UseAlternateSpellPointsSystemHelp"));

#if FB_DEVELOPMENT
        // development builds only, single player: an exception is thrown right after the next casting system choice
        // applied when a rest completes, a test fixture for SpellPointsRestChoiceContext.OnRestCompleted; in memory
        // only, cleared once used or by the context's Reset
        toggle = SpellPointsRestChoiceContext.DevFailNextChoice;
        if (UI.Toggle("Dev: fail right after the next casting system choice applied at a rest (single player)",
                ref toggle, UI.AutoWidth()))
        {
            SpellPointsRestChoiceContext.DevFailNextChoice = toggle;
        }
#endif

        toggle = MenuDraft.Shared.UseWeaponMasterySystem;
        if (UI.Toggle(Gui.Localize("ModUi/&UseWeaponMasterySystem"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.UseWeaponMasterySystem = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchWeaponMastery());
        }

        if (MenuDraft.Shared.UseWeaponMasterySystem)
        {
            toggle = MenuDraft.Shared.UseWeaponMasteryMonkWayOfBlade;
            if (UI.Toggle(Gui.Localize("ModUi/&UseWeaponMasteryMonkWayOfBlade"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.UseWeaponMasteryMonkWayOfBlade = toggle;
                MenuDraft.Run(() => Tabletop2024Context.SwitchWayOfBladeWeaponMastery());
            }

            toggle = MenuDraft.Shared.UseWeaponMasterySystemAddWeaponTag;
            if (UI.Toggle(Gui.Localize("ModUi/&UseWeaponMasterySystemAddWeaponTag"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.UseWeaponMasterySystemAddWeaponTag = toggle;
            }

            toggle = MenuDraft.Shared.UseWeaponMasterySystemAddCleaveDamage;
            if (UI.Toggle(Gui.Localize("ModUi/&UseWeaponMasterySystemAddCleaveDamage"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.UseWeaponMasterySystemAddCleaveDamage = toggle;
            }

            toggle = MenuDraft.Shared.UseWeaponMasterySystemFlurryTriggersMastery;
            if (UI.Toggle(Gui.Localize("ModUi/&UseWeaponMasterySystemFlurryTriggersMastery"), ref toggle,
                    UI.AutoWidth()))
            {
                MenuDraft.Shared.UseWeaponMasterySystemFlurryTriggersMastery = toggle;
            }

            toggle = MenuDraft.Shared.UseWeaponMasterySystemNickExtraAttackTriggersMastery;
            if (UI.Toggle(Gui.Localize("ModUi/&UseWeaponMasterySystemNickExtraAttackTriggersMastery"), ref toggle,
                    UI.AutoWidth()))
            {
                MenuDraft.Shared.UseWeaponMasterySystemNickExtraAttackTriggersMastery = toggle;
            }

            toggle = MenuDraft.Shared.UseWeaponMasterySystemNickDualFlurry;
            if (UI.Toggle(Gui.Localize("ModUi/&UseWeaponMasterySystemNickDualFlurry"), ref toggle,
                    UI.AutoWidth()))
            {
                MenuDraft.Shared.UseWeaponMasterySystemNickDualFlurry = toggle;
            }

            toggle = MenuDraft.Shared.UseWeaponMasterySystemPushSave;
            if (UI.Toggle(Gui.Localize("ModUi/&UseWeaponMasterySystemPushSave"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.UseWeaponMasterySystemPushSave = toggle;
            }

            Tabletop2024Context.DisplayWeaponMasteryCustomization();
        }

        toggle = MenuDraft.Shared.UseOfficialFlankingRules;
        if (UI.Toggle(Gui.Localize("ModUi/&UseOfficialFlankingRules"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.UseOfficialFlankingRules = toggle;
        }

        if (MenuDraft.Shared.UseOfficialFlankingRules)
        {
            toggle = MenuDraft.Shared.UseMathFlankingRules;
            if (UI.Toggle(Gui.Localize("ModUi/&UseMathFlankingRules"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.UseMathFlankingRules = toggle;
            }

            if (MenuDraft.Shared.UseMathFlankingRules)
            {
                MenuDraft.Shared.UseOfficialFlankingRulesAlsoForReach = false;
                MenuDraft.Shared.UseOfficialFlankingRulesAlsoForRanged = false;
            }

            toggle = MenuDraft.Shared.UseOfficialFlankingRulesAlsoForReach;
            if (UI.Toggle(Gui.Localize("ModUi/&UseOfficialFlankingRulesAlsoForReach"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.UseOfficialFlankingRulesAlsoForReach = toggle;
            }

            if (MenuDraft.Shared.UseOfficialFlankingRulesAlsoForReach)
            {
                MenuDraft.Shared.UseMathFlankingRules = false;
            }

            toggle = MenuDraft.Shared.UseOfficialFlankingRulesAlsoForRanged;
            if (UI.Toggle(Gui.Localize("ModUi/&UseOfficialFlankingRulesAlsoForRanged"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.UseOfficialFlankingRulesAlsoForRanged = toggle;
            }

            if (MenuDraft.Shared.UseOfficialFlankingRulesAlsoForRanged)
            {
                MenuDraft.Shared.UseMathFlankingRules = false;
            }

            toggle = MenuDraft.Shared.UseOfficialFlankingRulesButAddAttackModifier;
            if (UI.Toggle(Gui.Localize("ModUi/&UseOfficialFlankingRulesButAddAttackModifier"), ref toggle,
                    UI.AutoWidth()))
            {
                MenuDraft.Shared.UseOfficialFlankingRulesButAddAttackModifier = toggle;
            }

            toggle = MenuDraft.Shared.UseOldOfficialFlankingRules;
            if (UI.Toggle(Gui.Localize("ModUi/&UseOldOfficialFlankingRules"), ref toggle,
                    UI.AutoWidth()))
            {
                MenuDraft.Shared.UseOldOfficialFlankingRules = toggle;
            }
        }

        toggle = MenuDraft.Shared.EnableInitiativeRollOnEveryRoundStart;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableInitiativeRollOnEveryRoundStart"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableInitiativeRollOnEveryRoundStart = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.BlindedConditionDontAllowAttackOfOpportunity;
        if (UI.Toggle(Gui.Localize("ModUi/&BlindedConditionDontAllowAttackOfOpportunity"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.BlindedConditionDontAllowAttackOfOpportunity = toggle;
        }

        // takes effect at the next cloud change; nothing to rebuild
        toggle = MenuDraft.Shared.RefreshLightingWhenObscurementChanges;
        if (UI.Toggle(Gui.Localize("ModUi/&RefreshLightingWhenObscurementChanges"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.RefreshLightingWhenObscurementChanges = toggle;
        }

        toggle = MenuDraft.Shared.UseOfficialLightingObscurementAndVisionRules;
        if (UI.Toggle(Gui.Localize("ModUi/&UseOfficialObscurementRules"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.UseOfficialLightingObscurementAndVisionRules = toggle;
            MenuDraft.Shared.OfficialObscurementRulesInvisibleCreaturesCanBeTarget = toggle;
            MenuDraft.Shared.OfficialObscurementRulesCancelAdvDisPairs = toggle;
            MenuDraft.Shared.OfficialObscurementRulesHeavilyObscuredAsProjectileBlocker = false;
            MenuDraft.Shared.OfficialObscurementRulesMagicalDarknessAsProjectileBlocker = false;
            MenuDraft.Shared.EnableChanceToPerceiveCloseRange = false;
            MenuDraft.Shared.OfficialObscurementRulesTweakMonsters = toggle;
            MenuDraft.Run(() => LightingAndObscurementContext.SwitchOfficialObscurementRules());
        }

        if (MenuDraft.Shared.UseOfficialLightingObscurementAndVisionRules)
        {
            UI.Label(Gui.Localize("ModUi/&UseOfficialObscurementRulesHelp"));

            toggle = MenuDraft.Shared.OfficialObscurementRulesInvisibleCreaturesCanBeTarget;
            if (UI.Toggle(Gui.Localize("ModUi/&OfficialObscurementRulesInvisibleCreaturesCanBeTarget"), ref toggle,
                    UI.AutoWidth()))
            {
                MenuDraft.Shared.OfficialObscurementRulesInvisibleCreaturesCanBeTarget = toggle;
            }

            toggle = MenuDraft.Shared.OfficialObscurementRulesCancelAdvDisPairs;
            if (UI.Toggle(Gui.Localize("ModUi/&OfficialObscurementRulesCancelAdvDisPairs"), ref toggle,
                    UI.AutoWidth()))
            {
                MenuDraft.Shared.OfficialObscurementRulesCancelAdvDisPairs = toggle;
            }

            toggle = MenuDraft.Shared.OfficialObscurementRulesHeavilyObscuredAsProjectileBlocker;
            if (UI.Toggle(Gui.Localize("ModUi/&OfficialObscurementRulesHeavilyObscuredAsProjectileBlocker"), ref toggle,
                    UI.AutoWidth()))
            {
                MenuDraft.Shared.OfficialObscurementRulesHeavilyObscuredAsProjectileBlocker = toggle;
                MenuDraft.Run(() => LightingAndObscurementContext.SwitchHeavilyObscuredOnObscurementRules());
            }

            toggle = MenuDraft.Shared.OfficialObscurementRulesMagicalDarknessAsProjectileBlocker;
            if (UI.Toggle(Gui.Localize("ModUi/&OfficialObscurementRulesMagicalDarknessAsProjectileBlocker"), ref toggle,
                    UI.AutoWidth()))
            {
                MenuDraft.Shared.OfficialObscurementRulesMagicalDarknessAsProjectileBlocker = toggle;
                MenuDraft.Run(() => LightingAndObscurementContext.SwitchMagicalDarknessOnObscurementRules());
            }

            toggle = MenuDraft.Shared.OfficialObscurementRulesTweakMonsters;
            if (UI.Toggle(Gui.Localize("ModUi/&OfficialObscurementRulesTweakMonsters"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.OfficialObscurementRulesTweakMonsters = toggle;
                MenuDraft.Run(() => LightingAndObscurementContext.SwitchMonstersOnObscurementRules());
            }

            toggle = MenuDraft.Shared.EnableChanceToPerceiveCloseRange;
            if (UI.Toggle(Gui.Localize("ModUI/&EnableChanceToPerceiveCloseRange"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.EnableChanceToPerceiveCloseRange = toggle;
            }

            if (MenuDraft.Shared.OfficialObscurementRulesTweakMonsters)
            {
                UI.Label(Gui.Localize("ModUi/&OfficialObscurementRulesTweakMonstersHelp"));
            }
        }

        UI.Label();

        toggle = MenuDraft.Shared.StealthDoesNotBreakWithSubtle;
        if (UI.Toggle(Gui.Localize("ModUi/&StealthDoesNotBreakWithSubtle"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.StealthDoesNotBreakWithSubtle = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.StealthBreaksWhenAttackHits;
        if (UI.Toggle(Gui.Localize("ModUi/&StealthBreaksWhenAttackHits"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.StealthBreaksWhenAttackHits = toggle;
        }

        toggle = MenuDraft.Shared.StealthBreaksWhenAttackMisses;
        if (UI.Toggle(Gui.Localize("ModUi/&StealthBreaksWhenAttackMisses"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.StealthBreaksWhenAttackMisses = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.StealthBreaksWhenCastingMaterial;
        if (UI.Toggle(Gui.Localize("ModUi/&StealthBreaksWhenCastingMaterial"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.StealthBreaksWhenCastingMaterial = toggle;
        }

        toggle = MenuDraft.Shared.StealthBreaksWhenCastingVerbose;
        if (UI.Toggle(Gui.Localize("ModUi/&StealthBreaksWhenCastingVerbose"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.StealthBreaksWhenCastingVerbose = toggle;
        }

        toggle = MenuDraft.Shared.StealthBreaksWhenCastingSomatic;
        if (UI.Toggle(Gui.Localize("ModUi/&StealthBreaksWhenCastingSomatic"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.StealthBreaksWhenCastingSomatic = toggle;
        }

        toggle = MenuDraft.Shared.StealthBreaksWhenMoving;
        if (UI.Toggle(Gui.Localize("ModUi/&StealthBreaksWhenMoving"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.StealthBreaksWhenMoving = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.StealthRollForBreak;
        if (UI.Toggle(Gui.Localize("ModUi/&StealthRollForBreak"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.StealthRollForBreak = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.AccountForAllDiceOnSavageAttack;
        if (UI.Toggle(Gui.Localize("ModUi/&AccountForAllDiceOnSavageAttack"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AccountForAllDiceOnSavageAttack = toggle;
        }

        toggle = MenuDraft.Shared.AddDexModifierToEnemiesInitiativeRoll;
        if (UI.Toggle(Gui.Localize("ModUi/&AddDexModifierToEnemiesInitiativeRoll"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AddDexModifierToEnemiesInitiativeRoll = toggle;
            MenuDraft.Shared.EnemiesAlwaysRollInitiative = toggle;
        }

        if (MenuDraft.Shared.AddDexModifierToEnemiesInitiativeRoll)
        {
            toggle = MenuDraft.Shared.EnemiesAlwaysRollInitiative;
            if (UI.Toggle(Gui.Localize("ModUi/&EnemiesAlwaysRollInitiative"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.EnemiesAlwaysRollInitiative = toggle;
            }
        }

        UI.Label();

        toggle = MenuDraft.Shared.AllowFlightSuspend;
        if (UI.Toggle(Gui.Localize("ModUi/&AllowFlightSuspend"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AllowFlightSuspend = toggle;
        }

        if (MenuDraft.Shared.AllowFlightSuspend)
        {
            toggle = MenuDraft.Shared.FlightSuspendWingedBoots;
            if (UI.Toggle(Gui.Localize("ModUi/&FlightSuspendWingedBoots"), ref toggle, UI.AutoWidth()))
            {
                MenuDraft.Shared.FlightSuspendWingedBoots = toggle;
            }
        }

        toggle = MenuDraft.Shared.EnablePullPushOnVerticalDirection;
        if (UI.Toggle(Gui.Localize("ModUi/&EnablePullPushOnVerticalDirection"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnablePullPushOnVerticalDirection = toggle;
            if (!toggle)
            {
                MenuDraft.Shared.ModifyGravitySlam = false;
                MenuDraft.Run(() => Tabletop2014Context.SwitchGravitySlam());
            }
        }

        // Only matters with vertical pushes on, so it is shown under that option while it is on. Read each time a
        // push is worked out (MotionContext), so it needs no restart and no switch function.
        if (MenuDraft.Shared.EnablePullPushOnVerticalDirection)
        {
            using (UI.HorizontalScope())
            {
                // indents the option under the one it belongs to
                UI.Space(20f);

                toggle = MenuDraft.Shared.PushSlidesAlongCeiling;
                if (UI.Toggle(Gui.Localize("ModUi/&PushSlidesAlongCeiling"), ref toggle, UI.AutoWidth()))
                {
                    MenuDraft.Shared.PushSlidesAlongCeiling = toggle;
                }
            }
        }

        // one push or pull for each hit of a cast, e.g. Repelling Blast per Eldritch Blast beam (issue #33). Read when
        // a push starts (ForcedMovementContext.PushStarting), so it needs no restart and no switch function.
        toggle = MenuDraft.Shared.PushOrPullOncePerHit;
        if (UI.Toggle(Gui.Localize("ModUi/&PushOrPullOncePerHit"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.PushOrPullOncePerHit = toggle;
        }

        // spectral weapons through walls (issue #163): applies at once, to the weapons already on the map too
        toggle = MenuDraft.Shared.SpectralWeaponsMoveThroughWalls;
        if (UI.Toggle(Gui.Localize("ModUi/&SpectralWeaponsMoveThroughWalls"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.SpectralWeaponsMoveThroughWalls = toggle;
            MenuDraft.Run(() => SpectralWeaponContext.SyncSetting());
        }

        // read while damage is applied (ConcentrationDamageContext): no restart, no switch function
        toggle = MenuDraft.Shared.CombineConcentrationChecks;
        if (UI.Toggle(Gui.Localize("ModUi/&CombineConcentrationChecks"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.CombineConcentrationChecks = toggle;
        }

        // read while damage is applied (ConcentrationDamageContext): no restart, no switch function
        toggle = MenuDraft.Shared.NoConcentrationChecksFromWildShapeDamage;
        if (UI.Toggle(Gui.Localize("ModUi/&NoConcentrationChecksFromWildShapeDamage"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.NoConcentrationChecksFromWildShapeDamage = toggle;
        }

        // read while damage is applied (ConcentrationDamageContext): no restart, no switch function
        toggle = MenuDraft.Shared.NoConcentrationChecksFromTemporaryHitPoints;
        if (UI.Toggle(Gui.Localize("ModUi/&NoConcentrationChecksFromTemporaryHitPoints"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.NoConcentrationChecksFromTemporaryHitPoints = toggle;
        }

        // read when a concentration save is rolled: no restart, no switch function
        toggle = MenuDraft.Shared.CapConcentrationSaveDc30;
        if (UI.Toggle(Gui.Localize("ModUi/&CapConcentrationSaveDc30"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.CapConcentrationSaveDc30 = toggle;
        }

        // a creature moved over a drop by an action's pushes and pulls falls after that action's last move (issues
        // #37 and #39). Read as actions start and moves are queued (ForcedMovementFallContext): no restart, no switch
        // function. Turning it off lets holds already made run to their end.
        toggle = MenuDraft.Shared.DeferFallDuringEldritchBlastMoves;
        if (UI.Toggle(Gui.Localize("ModUi/&DeferFallDuringEldritchBlastMoves"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.DeferFallDuringEldritchBlastMoves = toggle;
        }
        // Misty Step and Dimension Door may pick cells in the air (issue #159). Read live by the aiming cursors and
        // by the cast (AirTeleportContext): no restart, no switch function.
        toggle = MenuDraft.Shared.AllowMistyStepAndDimensionDoorIntoAir;
        if (UI.Toggle(Gui.Localize("ModUi/&AllowMistyStepAndDimensionDoorIntoAir"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.AllowMistyStepAndDimensionDoorIntoAir = toggle;
        }

#if FB_DEVELOPMENT
        // development builds only: when Dimension Door left two creatures on one cell, the cell the second one is
        // moved to is one it falls from, if there is one, so that a fall starts inside that move (a test fixture)
        toggle = AirTeleportContext.DevSeparationIgnoresFooting;
        if (UI.Toggle("Dev: part creatures left on one cell by Dimension Door onto a cell with no footing",
                ref toggle, UI.AutoWidth()))
        {
            AirTeleportContext.DevSeparationIgnoresFooting = toggle;
        }
#endif

        toggle = MenuDraft.Shared.FullyControlConjurations;
        if (UI.Toggle(Gui.Localize("ModUi/&FullyControlConjurations"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.FullyControlConjurations = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchFullyControlConjurations());
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnableHigherGroundRules;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableHigherGroundRules"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableHigherGroundRules = toggle;
        }

        toggle = MenuDraft.Shared.EnableSurprisedToEnforceDisadvantage;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableSurprisedToEnforceDisadvantage"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableSurprisedToEnforceDisadvantage = toggle;
            MenuDraft.Run(() => Tabletop2024Context.SwitchSurprisedEnforceDisadvantage());
        }

        toggle = MenuDraft.Shared.EnableTeleportToRemoveRestrained;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableTeleportToRemoveRestrained"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableTeleportToRemoveRestrained = toggle;
        }

        UI.Label();

        toggle = MenuDraft.Shared.EnableCharactersOnFireToEmitLight;
        if (UI.Toggle(Gui.Localize("ModUi/&EnableCharactersOnFireToEmitLight"), ref toggle, UI.AutoWidth()))
        {
            MenuDraft.Shared.EnableCharactersOnFireToEmitLight = toggle;
        }

        toggle = MenuDraft.Shared.ColdResistanceAlsoGrantsImmunityToChilledCondition;
        if (UI.Toggle(Gui.Localize("ModUi/&ColdResistanceAlsoGrantsImmunityToChilledCondition"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.ColdResistanceAlsoGrantsImmunityToChilledCondition = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchColdResistanceAndImmunityAlsoGrantsWeatherImmunity());
        }

        toggle = MenuDraft.Shared.ColdImmunityAlsoGrantsImmunityToChilledAndFrozenCondition;
        if (UI.Toggle(Gui.Localize("ModUi/&ColdImmunityAlsoGrantsImmunityToChilledAndFrozenCondition"), ref toggle,
                UI.AutoWidth()))
        {
            MenuDraft.Shared.ColdImmunityAlsoGrantsImmunityToChilledAndFrozenCondition = toggle;
            MenuDraft.Run(() => Tabletop2014Context.SwitchColdResistanceAndImmunityAlsoGrantsWeatherImmunity());
        }

        UI.Label();

        intValue = MenuDraft.Shared.SenseNormalVisionRangeMultiplier;

        using (UI.HorizontalScope())
        {
            UI.Label(Gui.Localize("ModUi/&SenseNormalVisionRangeMultiplier"), UI.Width(275f));

            if (UI.SelectionGrid(ref intValue, SenseNormalVisionOptions, SenseNormalVisionOptions.Length, 3,
                    UI.Width(165f)))
            {
                MenuDraft.Shared.SenseNormalVisionRangeMultiplier = intValue;
            }
        }

        UI.Label();
        UI.Label(Gui.Localize("ModUi/&Critical"));
        UI.Label();

        UI.Label(Gui.Localize("ModUi/&CriticalOption0"));
        UI.Label(Gui.Localize("ModUi/&CriticalOption1"));
        UI.Label(Gui.Localize("ModUi/&CriticalOption2"));
        UI.Label(Gui.Localize("ModUi/&CriticalOption3"));
        UI.Label();

        using (UI.HorizontalScope())
        {
            UI.Label(Gui.Localize("Caption/&TargetFilteringAllyCreature"), UI.Width(100f));

            intValue = MenuDraft.Shared.CriticalHitModeAllies;
            if (UI.SelectionGrid(ref intValue, CriticalHitOptions, CriticalHitOptions.Length, 4, UI.Width(220f)))
            {
                MenuDraft.Shared.CriticalHitModeAllies = intValue;
            }
        }

        using (UI.HorizontalScope())
        {
            UI.Label(Gui.Localize("Caption/&TargetFilteringEnemyCreature"), UI.Width(100f));

            intValue = MenuDraft.Shared.CriticalHitModeEnemies;
            if (UI.SelectionGrid(ref intValue, CriticalHitOptions, CriticalHitOptions.Length, 4, UI.Width(220f)))
            {
                MenuDraft.Shared.CriticalHitModeEnemies = intValue;
            }
        }

        using (UI.HorizontalScope())
        {
            UI.Label(Gui.Localize("Action/&NeutralCreatureTitle"), UI.Width(100f));

            intValue = MenuDraft.Shared.CriticalHitModeNeutral;
            if (UI.SelectionGrid(ref intValue, CriticalHitOptions, CriticalHitOptions.Length, 4, UI.Width(220f)))
            {
                MenuDraft.Shared.CriticalHitModeNeutral = intValue;
            }
        }

        UI.Label();
    }
}
