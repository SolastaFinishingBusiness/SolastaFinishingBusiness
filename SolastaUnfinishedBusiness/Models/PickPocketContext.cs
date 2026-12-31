using System.Collections.Generic;
using SolastaUnfinishedBusiness.Builders;
using static RuleDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.ItemDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.TreasureTableDefinitions;

namespace SolastaUnfinishedBusiness.Models;

internal static class PickPocketContext
{
    private static bool _initialized;

    // The loot is always built at startup, before the mod's scrolls join the treasure tables the pickpocket tables
    // copy (ScrollsData.LateLoad), and given or taken by SwitchPickPocketableLoot, so "Add pickpocketable loot" and
    // "Also add pickpocketable loot to many non-hostile NPCs" apply without a restart (issue #27).
    internal static void Load()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;

        var pickPocketableLootTrivial = LootPackDefinitionBuilder
            .Create("CE_PickpocketableLoot_Trivial")
            .SetGuiPresentationNoContent()
            .AddExplicitItem(_1D6_Silver_Coins)
            .AddExplicitItem(_1D6_Copper_Coins)
            .AddToDB();

        var pickPocketableLootA = LootPackDefinitionBuilder
            .Create("CE_PickpocketableLoot_A")
            .SetGuiPresentationNoContent()
            .SetItemOccurrencesList(new
                ItemOccurence
                {
                    itemMode = ItemOccurence.SelectionMode.TreasureTable,
                    treasureTableDefinition = RandomTreasureTableE2_Mundane_Ingredients,
                    diceNumber = 1,
                    diceType = DieType.D1,
                    additiveModifier = 0
                })
            .AddExplicitItem(_1D6_Silver_Coins)
            .AddExplicitItem(_1D6_Silver_Coins)
            .AddExplicitItem(_6D6_Copper_Coins)
            .AddToDB();

        var pickPocketableLootB = LootPackDefinitionBuilder
            .Create("CE_PickpocketableLoot_B")
            .SetGuiPresentationNoContent()
            .SetItemOccurrencesList(new
                ItemOccurence
                {
                    itemMode = ItemOccurence.SelectionMode.TreasureTable,
                    treasureTableDefinition = TreasureTableDefinitionBuilder
                        .Create(RandomTreasureTableE2_Mundane_Ingredients, "PickPocketTableB")
                        .SetGuiPresentationNoContent()
                        .AddTreasureOptions(RandomTreasureTableB_Consumables.TreasureOptions)
                        .AddTreasureOptions(RandomTreasureTableE_Ingredients.TreasureOptions)
                        .AddToDB(),
                    diceNumber = 1,
                    diceType = DieType.D1,
                    additiveModifier = 0
                })
            .AddExplicitItem(_1D6_Gold_Coins)
            .AddExplicitItem(_10D6_Copper_Coins)
            .AddToDB();

        var pickPocketableLootC = LootPackDefinitionBuilder
            .Create("CE_PickpocketableLoot_C")
            .SetGuiPresentationNoContent()
            .SetItemOccurrencesList(new
                ItemOccurence
                {
                    itemMode = ItemOccurence.SelectionMode.TreasureTable,
                    treasureTableDefinition = TreasureTableDefinitionBuilder
                        .Create(RandomTreasureTableE_Ingredients, "PickPocketTableC")
                        .SetGuiPresentationNoContent()
                        .AddTreasureOptions(RandomTreasureTableB_Consumables.TreasureOptions)
                        .AddTreasureOptions(RandomTreasureTableA_Gem.TreasureOptions)
                        .AddToDB(),
                    diceNumber = 1,
                    diceType = DieType.D1,
                    additiveModifier = 0
                })
            .AddExplicitItem(_5D6_Silver_Coins)
            .AddExplicitItem(_1D6_Gold_Coins)
            .AddToDB();

        var pickPocketableLootD = LootPackDefinitionBuilder
            .Create("CE_PickpocketableLoot_D")
            .SetGuiPresentationNoContent()
            .SetItemOccurrencesList(new
                ItemOccurence
                {
                    itemMode = ItemOccurence.SelectionMode.TreasureTable,
                    treasureTableDefinition = TreasureTableDefinitionBuilder
                        .Create(RandomTreasureTableE_Ingredients, "PickPocketTableD")
                        .SetGuiPresentationNoContent()
                        .AddTreasureOptions(RandomTreasureTableB_Consumables.TreasureOptions)
                        .AddTreasureOptions(RandomTreasureTableA_Gem.TreasureOptions)
                        .AddToDB(),
                    diceNumber = 1,
                    diceType = DieType.D1,
                    additiveModifier = 0
                })
            .AddExplicitItem(_5D6_Gold_Coins)
            .AddExplicitItem(_20D6_Silver_Coins)
            .AddToDB();

        var pickPocketableLootE = LootPackDefinitionBuilder
            .Create("CE_PickpocketableLoot_E")
            .SetGuiPresentationNoContent()
            .SetItemOccurrencesList(new
                ItemOccurence
                {
                    itemMode = ItemOccurence.SelectionMode.TreasureTable,
                    treasureTableDefinition = TreasureTableDefinitionBuilder
                        .Create(RandomTreasureTableA_Gem, "PickPocketTableE")
                        .SetGuiPresentationNoContent()
                        .AddTreasureOptions(RandomTreasureTableB_Consumables.TreasureOptions)
                        .AddTreasureOptions(DLC3_RandomTreasureTableJ_IngredientsEnchanted.TreasureOptions)
                        .AddToDB(),
                    diceNumber = 1,
                    diceType = DieType.D1,
                    additiveModifier = 0
                })
            .AddExplicitItem(_5D6_Gold_Coins)
            .AddExplicitItem(_20D6_Silver_Coins)
            .AddToDB();

        var pickPocketableLootUndead = LootPackDefinitionBuilder
            .Create("CE_PickpocketableLoot_Undead")
            .SetGuiPresentationNoContent()
            .SetItemOccurrencesList(new
                ItemOccurence
                {
                    itemMode = ItemOccurence.SelectionMode.TreasureTable,
                    treasureTableDefinition = TreasureTableDefinitionBuilder
                        .Create("PickPocketTableUndead")
                        .SetGuiPresentationNoContent()
                        .AddTreasureOptions(new
                            List<TreasureOption>
                            {
                                RandomTreasureTableE_Ingredients.TreasureOptions[3],
                                RandomTreasureTableE_Ingredients.TreasureOptions[9],
                                RandomTreasureTableE_Ingredients.TreasureOptions[16]
                            })
                        .AddToDB(),
                    diceNumber = 1,
                    diceType = DieType.D1,
                    additiveModifier = 0
                })
            .AddExplicitItem(_1D6_Copper_Coins)
            .AddToDB();

        foreach (var monster in DatabaseRepository.GetDatabase<MonsterDefinition>())
        {
            switch (monster.CharacterFamily)
            {
                case "Humanoid" when monster.DefaultFaction == "HostileMonsters":
                    HostileLoot.Add((monster, monster.StealableLootDefinition, HumanoidLoot(monster)));
                    break;
                case "Humanoid" when !monster.StealableLootDefinition:
                    NonHostileLoot.Add((monster, HumanoidLoot(monster)));
                    break;
                case "Undead" when monster.DefaultFaction.Contains("HostileMonsters"):
                    HostileLoot.Add((monster, monster.StealableLootDefinition, pickPocketableLootUndead));
                    break;
                case "Undead" when !monster.StealableLootDefinition && !monster.Name.Contains("Ghost") &&
                                   !monster.Name.Contains("Spectral") && !monster.Name.Contains("Servant"):
                    NonHostileLoot.Add((monster, pickPocketableLootUndead));
                    break;
            }
        }

        SwitchPickPocketableLoot();

        return;

        LootPackDefinition HumanoidLoot(MonsterDefinition monster)
        {
            LootPackDefinition loot = null;

            if (monster.ChallengeRating < 1.0)
            {
                loot = pickPocketableLootTrivial;
            }

            if (monster.ChallengeRating > 0.9 &&
                monster.ChallengeRating < 2.0)
            {
                loot = pickPocketableLootA;
            }

            if (monster.ChallengeRating > 1.9 &&
                monster.ChallengeRating < 3.0)
            {
                loot = pickPocketableLootB;
            }

            if (monster.ChallengeRating > 2.9 &&
                monster.ChallengeRating < 5.0)
            {
                loot = pickPocketableLootC;
            }

            if (monster.ChallengeRating > 4.9 &&
                monster.ChallengeRating < 7.0)
            {
                loot = pickPocketableLootD;
            }

            if (monster.ChallengeRating > 6.9)
            {
                loot = pickPocketableLootE;
            }

            return loot;
        }
    }

    // The hostile humanoids and undead, with their own stealable loot and the loot "Add pickpocketable loot" gives them,
    // and the non-hostile ones with no stealable loot of their own, with the loot "Also add pickpocketable loot to many
    // non-hostile NPCs" gives them. The game rolls a creature's stealable items once, when it is placed on a map or
    // loaded, and saves them (RulesetCharacterMonster.InitializeStealableItemsIFN), so a change applies to creatures
    // placed afterwards, and creatures already given items keep them, as after a restart.
    private static readonly List<(MonsterDefinition Monster, LootPackDefinition Own, LootPackDefinition Loot)>
        HostileLoot = [];

    private static readonly List<(MonsterDefinition Monster, LootPackDefinition Loot)> NonHostileLoot = [];

    internal static void SwitchPickPocketableLoot()
    {
        var addLoot = Main.Settings.AddPickPocketableLoot;

        foreach (var (monster, own, loot) in HostileLoot)
        {
            monster.stealableLootDefinition = addLoot ? loot : own;
        }

        foreach (var (monster, loot) in NonHostileLoot)
        {
            monster.stealableLootDefinition = addLoot && Main.Settings.PickPocketNonHostiles ? loot : null;
        }
    }
}
