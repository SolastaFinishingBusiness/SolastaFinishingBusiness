using System;
using System.Collections.Generic;

namespace SolastaUnfinishedBusiness.Models;

/// <summary>
///     Rebuilds the Ranger's favored enemy and favored terrain entries in a class's feature unlocks, so the class
///     grants exactly one of three schedules: the 2024 Favored Enemy feature set at level 1; the mod's choice pools
///     (the invocation pickers used when level-up features selection is on); or the game's own choice feature sets. The
///     pools and the game's sets follow the game's Ranger levels: favored enemy at 1, 6 and 14, favored terrain at 1,
///     6 and 10. Every entry of the five definitions is removed first, whichever schedule put it there, so repeated
///     calls and any mix of earlier entries end with one schedule and no duplicates; other entries are left as they
///     were. Generic over the unlock and definition types so it has no game types and can be checked headless.
/// </summary>
internal static class RangerFavoredChoiceSchedule
{
    internal static readonly int[] FavoredEnemyLevels = [1, 6, 14];
    internal static readonly int[] FavoredTerrainLevels = [1, 6, 10];

    /// <summary>
    ///     Rebuilds <paramref name="unlocks" /> in place. <paramref name="use2024" /> wins over
    ///     <paramref name="useLevelUpSelection" />: the 2024 feature set replaces both choices. Otherwise level-up
    ///     selection picks the mod's pools over the game's sets. New entries are appended; sorting is the caller's.
    /// </summary>
    internal static void Rebuild<TUnlock, TDefinition>(
        List<TUnlock> unlocks,
        TDefinition favoredEnemy2024,
        TDefinition favoredEnemyPool,
        TDefinition favoredTerrainPool,
        TDefinition favoredEnemyChoice,
        TDefinition favoredTerrainChoice,
        bool use2024,
        bool useLevelUpSelection,
        Func<TUnlock, TDefinition> definitionOf,
        Func<TDefinition, int, TUnlock> makeUnlock)
        where TDefinition : class
    {
        unlocks.RemoveAll(x =>
        {
            var definition = definitionOf(x);

            return ReferenceEquals(definition, favoredEnemy2024) ||
                   ReferenceEquals(definition, favoredEnemyPool) ||
                   ReferenceEquals(definition, favoredTerrainPool) ||
                   ReferenceEquals(definition, favoredEnemyChoice) ||
                   ReferenceEquals(definition, favoredTerrainChoice);
        });

        if (use2024)
        {
            unlocks.Add(makeUnlock(favoredEnemy2024, 1));

            return;
        }

        var enemy = useLevelUpSelection ? favoredEnemyPool : favoredEnemyChoice;
        var terrain = useLevelUpSelection ? favoredTerrainPool : favoredTerrainChoice;

        foreach (var level in FavoredTerrainLevels)
        {
            unlocks.Add(makeUnlock(terrain, level));
        }

        foreach (var level in FavoredEnemyLevels)
        {
            unlocks.Add(makeUnlock(enemy, level));
        }
    }
}
