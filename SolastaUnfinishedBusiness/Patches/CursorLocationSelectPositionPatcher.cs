using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection.Emit;
using HarmonyLib;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.GameExtensions;
using SolastaUnfinishedBusiness.Api.Helpers;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Interfaces;
using SolastaUnfinishedBusiness.Models;
using TA;
using static RuleDefinitions;

namespace SolastaUnfinishedBusiness.Patches;

[UsedImplicitly]
public static class CursorLocationSelectPositionPatcher
{
    //PATCH: a place chosen for a prompt is sent as its answer, not executed by the cursor (MapPositionContext)
    [HarmonyPatch(typeof(CursorLocationSelectPosition), nameof(CursorLocationSelectPosition.ProcessAction))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class ProcessAction_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(CursorLocationSelectPosition __instance)
        {
            return !MapPositionContext.TryConfirm(
                __instance, __instance.HoveredLocation, false);
        }
    }

    [HarmonyPatch(typeof(CursorLocationSelectPosition), nameof(CursorLocationSelectPosition.Activate))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Activate_Patch
    {
        private static int ComputeAdditionalSummonsBySlotDelta(
            EffectAdvancement __instance,
            int effectAdvancement,
            // ReSharper disable once SuggestBaseTypeForParameter
            CursorLocationSelectPosition cursorLocationSelectPosition)
        {
            var result = __instance.ComputeAdditionalSummonsBySlotDelta(effectAdvancement);

            if (__instance is
                    not
                    {
                        EffectIncrementMethod: EffectIncrementMethod.PerAdditionalSlotLevel,
                        additionalSummonsPerIncrement: > 0
                    } ||
                cursorLocationSelectPosition.ActionParams.activeEffect is not RulesetEffectSpell rulesetEffectSpell)
            {
                return result;
            }

            var effectLevel = rulesetEffectSpell.EffectLevel;
            var slotLevel = rulesetEffectSpell.SlotLevel;
            var additionalSummons = __instance.ComputeAdditionalSummonsBySlotDelta(effectLevel - slotLevel);

            result += additionalSummons;

            return result;
        }

        [UsedImplicitly]
        public static bool Prefix(CursorLocationSelectPosition __instance, params object[] parameters)
        {
            // Cursor

            __instance.inputService.InputControlSchemeChanged -= __instance.HandleInputControlSchemeChangedForActivate;
            __instance.inputService.InputControlSchemeChanged += __instance.HandleInputControlSchemeChangedForActivate;
            __instance.gameObject.SetActive(true);
            __instance.cursorService.SetCursorTexture(CursorDefinitions.CursorType.Default);

            if (!Gui.GamepadActive || __instance.BoundCommands)
            {
                __instance.RegisterCommands();
                __instance.BoundCommands = true;
            }

            // CursorLocation

            __instance.actionParams = parameters.Length == 0 || parameters[0] is not CharacterActionParams
                ? null
                : parameters[0] as CharacterActionParams;
            __instance.BattleService = ServiceRepository.GetService<IGameLocationBattleService>();
            __instance.Battle = __instance.BattleService.Battle;
            __instance.planarTargettingMode = false;
            __instance.planarTargettingHeight = 0;

            var worldLocationPingService = ServiceRepository.GetService<IWorldLocationPingService>();

            if (worldLocationPingService != null)
            {
                worldLocationPingService.OnContextualPingRequested += __instance.OnContextualPingRequested;
            }

            // CursorSelectPosition

            if (__instance.ActionParams == null)
            {
                Trace.LogError(
                    "Cursor Activate method called with invalid actionParams : " + __instance.GetType().Name);
            }
            else
            {
                __instance.ActionParams.Positions.Clear();
                __instance.captionTitle = string.Empty;
                __instance.selectedPositions.Clear();
                __instance.summonedMonster = null;
                __instance.summonedProxy = null;
                __instance.isTeleportingSpell = false;
                __instance.markedPositions.Clear();
                __instance.effectDescription = __instance.ActionParams.RulesetEffect.EffectDescription;

                foreach (var effectForm in __instance.effectDescription.EffectForms)
                {
                    if (effectForm.FormType == EffectForm.EffectFormType.Summon &&
                        effectForm.SummonForm.SummonType == SummonForm.Type.Creature)
                    {
                        __instance.summonedMonster = DatabaseRepository.GetDatabase<MonsterDefinition>()
                            .GetElement(effectForm.SummonForm.MonsterDefinitionName);
                        break;
                    }

                    if (effectForm.FormType == EffectForm.EffectFormType.Summon &&
                        effectForm.SummonForm.SummonType == SummonForm.Type.EffectProxy)
                    {
                        __instance.summonedProxy = DatabaseRepository.GetDatabase<EffectProxyDefinition>()
                            .GetElement(effectForm.SummonForm.EffectProxyDefinitionName);
                        break;
                    }

                    if (effectForm.FormType == EffectForm.EffectFormType.Motion &&
                        effectForm.MotionForm.Type == MotionForm.MotionType.TeleportToDestination &&
                        __instance.ActionParams?.ActingCharacter?.RulesetCharacter != null)
                    {
                        __instance.isTeleportingSpell = true;
                    }
                }

                __instance.captionTitle = __instance.ActionParams switch
                {
                    { RulesetEffect: RulesetEffectSpell spell } => spell.SpellDefinition.GuiPresentation.Title,
                    { RulesetEffect: RulesetEffectPower power } => power.PowerDefinition.GuiPresentation.Title,
                    _ => __instance.captionTitle
                };

                __instance.maxDistance = __instance.effectDescription.RangeParameter;

                // Where the chosen ally can be sent. This range belongs to this cursor: written into the effect's description
                // it would change, on the aiming computer only, what with no modifier is the definition shared by every use.
                var afterCharacter = __instance.ActionParams.activeEffect switch
                {
                    RulesetEffectPower rulesetEffectPower => rulesetEffectPower.PowerDefinition
                        .GetFirstSubFeatureOfType<ISelectPositionAfterCharacter>(),
                    RulesetEffectSpell rulesetEffectSpell => rulesetEffectSpell.SpellDefinition
                        .GetFirstSubFeatureOfType<ISelectPositionAfterCharacter>(),
                    _ => null
                };

                if (afterCharacter != null)
                {
                    __instance.maxDistance = afterCharacter.PositionRange;
                }

                __instance.maxPositions = __instance.effectDescription.TargetParameter;

                if (__instance.ActionParams is { ActingCharacter: not null })
                {
                    __instance.centerPosition = __instance.ActionParams.ActingCharacter.LocationPosition;
                }

                __instance.requiresVisibilityForPosition = __instance.effectDescription.RequiresVisibilityForPosition;
                __instance.inviteOptionalAlly = __instance.effectDescription.InviteOptionalAlly;

                if (__instance.ActionParams is { RulesetEffect: RulesetEffectSpell rulesetEffect } &&
                    ActionDefinitions.IsSpellAction(__instance.ActionParams.ActionDefinition.Id))
                {
                    if (__instance.effectDescription.HasAdditionalSlotAdvancement)
                    {
                        // BEGIN PATCH
                        //BUGFIX: fix vanilla not considering war lists when casting spells with position target
                        __instance.maxPositions +=
                            ComputeAdditionalSummonsBySlotDelta(
                                __instance.effectDescription.EffectAdvancement,
                                rulesetEffect.SlotLevel - rulesetEffect.SpellDefinition.SpellLevel,
                                __instance);
                        // END PATCH
                    }
                    else if (__instance.effectDescription.HasCasterLevelAdvancement && __instance.maxPositions > 0)
                    {
                        __instance.maxPositions +=
                            __instance.effectDescription.EffectAdvancement.ComputeAdditionalSummonsBySlotDelta(
                                rulesetEffect.SpellRepertoire.SpellCastingLevel);
                    }
                }

                __instance.remainingPositions = __instance.maxPositions;
                __instance.RefreshCaption();
                __instance.RefreshSelectedPositions();
                __instance.validPositionsCache.Clear();
                __instance.validCellsComputationCoroutine.Reset();

                // BEGIN PATCH
                //PATCH: supports IFilterTargetingPosition
                var triggerDefaultCompute = true;

                var filterTargetingPosition = __instance.ActionParams.RulesetEffect?.SourceDefinition
                    .GetFirstSubFeatureOfType<IFilterTargetingPosition>();

                if (filterTargetingPosition != null)
                {
                    triggerDefaultCompute = false;

                    __instance.validCellsComputationCoroutine.Start(
                        filterTargetingPosition.ComputeValidPositions(__instance));
                }

                if (triggerDefaultCompute)
                {
                    if (__instance.effectDescription.HasFormOfType(EffectForm.EffectFormType.Motion) &&
                        __instance.effectDescription.RangeType == RangeType.Distance &&
                        __instance.effectDescription.GetFirstFormOfType(EffectForm.EffectFormType.Motion).MotionForm
                            .Type ==
                        MotionForm.MotionType.TeleportToDestination)
                    {
                        __instance.validCellsComputationCoroutine.Start(__instance.MyComputeValidPositions());
                    }
                }

                // ORIGINAL CODE
                // if (__instance.effectDescription.HasFormOfType(EffectForm.EffectFormType.Motion) &&
                //     __instance.effectDescription.RangeType == RangeType.Distance &&
                //     __instance.effectDescription.GetFirstFormOfType(EffectForm.EffectFormType.Motion).MotionForm
                //         .Type ==
                //     MotionForm.MotionType.TeleportToDestination)
                // {
                //     __instance.validCellsComputationCoroutine.Start(__instance.ComputeValidPositions());
                // }
                // END PATCH

                var feedbackCommandService = ServiceRepository.GetService<IFeedbackCommandService>();

                if (feedbackCommandService == null)
                {
                    return false;
                }

                feedbackCommandService.ChangeAllyTurnContext(
                    __instance.ActionParams.activeEffect is RulesetEffectSpell or RulesetEffectPower
                        ? BattleDefinitions.AllyTurnContext.PlaningMagicEffect
                        : BattleDefinitions.AllyTurnContext.ChoosingPosition);
            }

            return false;
        }
    }


    [HarmonyPatch(typeof(CursorLocationSelectPosition), nameof(CursorLocationSelectPosition.RefreshHover))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RefreshHover_Patch
    {
        [UsedImplicitly]
        public static IEnumerable<CodeInstruction> Transpiler([NotNull] IEnumerable<CodeInstruction> instructions)
        {
            var oldMethod = typeof(IGameLocationVisibilityService)
                .GetMethod(nameof(IGameLocationVisibilityService
                    .IsCellPerceivedByCharacter));

            var newMethod = new Func<
                IGameLocationVisibilityService,
                int3,
                GameLocationCharacter,
                CursorLocationSelectPosition,
                bool
            >(CustomIsPerceived).Method;

            return instructions.ReplaceCall(oldMethod, 1, "CursorLocationSelectPosition.RefreshHover",
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Call, newMethod));
        }

        private static bool CustomIsPerceived(IGameLocationVisibilityService service, int3 cell,
            GameLocationCharacter character, CursorLocationSelectPosition cursor)
        {
            //two-fold effect - use custom position validation
            // + do not validate cell again, if we have cached valid positions
            return cursor.validPositionsCache.Empty()
                ? service.MyIsCellPerceivedByCharacter(cell, character, requireLineOfSight: true)
                : cursor.validPositionsCache.Contains(cell);
        }

        //PATCH: Misty Step and Dimension Door into the air (issue #159, AirTeleportContext, a setting). For these
        // two spells the hover is decided again after the game's method, from the game's current state for the
        // hovered cell alone: ground cells by the rule they had, air cells by the game's teleport placement test.
        // The prefix only notes the pointer shape requested so far, which is what stays when the game's method
        // finds no valid cell, so that it can be put back if a cell the game accepted is turned down.
        [UsedImplicitly]
        public static void Prefix(CursorLocationSelectPosition __instance, out CursorDefinitions.CursorType __state)
        {
            __state = __instance.newCursorType;
        }

        [UsedImplicitly]
        public static void Postfix(CursorLocationSelectPosition __instance, CursorDefinitions.CursorType __state)
        {
            if (AirTeleportContext.Applies(__instance))
            {
                AirTeleportContext.RefreshHover(__instance, __state);
            }
            else
            {
                // The drop line is only hidden by the mod's own hover and when the cursor closes. If the setting
                // is switched off while a line is showing, neither runs for this cursor any more (the game's
                // hover above has already set its own marker and valid flag for this frame), so the line and its
                // label are hidden here. Does nothing when no line is showing.
                AirTeleportDropLine.Hide();
            }
        }

    }

    //PATCH: Misty Step and Dimension Door into the air (issue #159). The drop line under a hovered air cell is the
    // mod's own object, so it is hidden here when the cursor closes; the game hides its own marker with the cursor.
    [HarmonyPatch(typeof(CursorLocationSelectPosition), nameof(CursorLocationSelectPosition.Deactivate))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class Deactivate_Patch
    {
        [UsedImplicitly]
        public static void Prefix()
        {
            AirTeleportDropLine.Hide();
        }
    }

    //PATCH: supports `IFilterTargetingPosition`
    [HarmonyPatch(typeof(CursorLocationSelectPosition), nameof(CursorLocationSelectPosition.OnClickMainPointer))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class OnClickMainPointer_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(
            CursorLocationSelectPosition __instance,
            out CursorDefinitions.CursorActionResult actionResult)
        {
            actionResult = CursorDefinitions.CursorActionResult.None;

            return PassesModRule(__instance);
        }

        /// <summary>
        ///     Whether a main click now would take the hovered cell: the rule of this prefix, and the valid flag the
        ///     game's own click needs, which its hover set this frame. The lasting area panels use it to tell a
        ///     destination that can be chosen from one that can't. For Misty Step and Dimension Door into the air the
        ///     hover's own flag is the answer (AirTeleportContext.RefreshHover set it from the same rule this frame);
        ///     the rule isn't asked again, as its visibility query can add to the caster's senses each time.
        /// </summary>
        internal static bool AcceptsHoveredCell(CursorLocationSelectPosition cursor)
        {
            if (!cursor.hasValidPosition || cursor.ActionParams == null)
            {
                return false;
            }

            return AirTeleportContext.Applies(cursor) || PassesModRule(cursor);
        }

        private static bool PassesModRule(CursorLocationSelectPosition __instance)
        {
            var sourceDefinition = __instance.ActionParams.RulesetEffect?.SourceDefinition;

            //PATCH: Misty Step and Dimension Door into the air (issue #159). The click asks the same rule as the
            // hover, again and from the current state, whatever the list of valid cells holds (it only has ground
            // cells, and is empty while it is being worked out). The game's method then still needs its own valid
            // flag, which the hover set in this same frame.
            if (AirTeleportContext.Applies(__instance))
            {
                return AirTeleportContext.IsValidDestination(__instance, __instance.HoveredLocation, out _);
            }

            var shouldForcePosition =
                sourceDefinition && sourceDefinition.HasSubFeatureOfType<IFilterTargetingPosition>();

            return (!shouldForcePosition && __instance.validPositionsCache.Count == 0) ||
                   __instance.validPositionsCache.Contains(__instance.HoveredLocation);
        }
    }

    //PATCH: supports `ISelectPositionAfterCharacter`
    [HarmonyPatch(typeof(CursorLocationSelectPosition), nameof(CursorLocationSelectPosition.RefreshCaption))]
    [SuppressMessage("Minor Code Smell", "S101:Types should be named in PascalCase", Justification = "Patch")]
    [UsedImplicitly]
    public static class RefreshCaption_Patch
    {
        [UsedImplicitly]
        public static bool Prefix(CursorLocationSelectPosition __instance)
        {
            if (CursorLocation.CaptionLineChanged == null)
            {
                return false;
            }

            var captionCounter = string.Empty;
            var captionContent = __instance.maxPositions == 1
                ? Gui.Localize("Caption/&SelectPositionSingleCaption")
                : Gui.Format("Caption/&SelectPositionMultipleCaption", __instance.remainingPositions.ToString());

            if (__instance.maxPositions > 1)
            {
                captionCounter = Gui.FormatCurrentOverMax(__instance.maxPositions - __instance.remainingPositions,
                    __instance.maxPositions);
            }

            var canProceed = __instance.maxPositions < 0 ||
                             (__instance.maxPositions > 1 && __instance.remainingPositions < __instance.maxPositions);

            // BEGIN PATCH
            var modifier = __instance.ActionParams.activeEffect switch
            {
                RulesetEffectPower rulesetEffectPower => rulesetEffectPower.PowerDefinition
                    .GetFirstSubFeatureOfType<ISelectPositionAfterCharacter>(),
                RulesetEffectSpell rulesetEffectSpell => rulesetEffectSpell.SpellDefinition
                    .GetFirstSubFeatureOfType<ISelectPositionAfterCharacter>(),
                _ => null
            };

            if (modifier != null)
            {
                canProceed = canProceed || !modifier.EnforcePositionSelection(__instance);
            }
            // END PATCH

            CursorLocation.CaptionLineChanged(__instance.captionTitle, captionContent, captionCounter, string.Empty,
                string.Empty, string.Empty, canProceed, true);

            return false;
        }
    }
}
