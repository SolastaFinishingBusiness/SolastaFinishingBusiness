using System.Collections.Generic;
using System.Linq;
using JetBrains.Annotations;
using SolastaUnfinishedBusiness.Api.LanguageExtensions;
using SolastaUnfinishedBusiness.Builders;
using SolastaUnfinishedBusiness.CustomUI;
using SolastaUnfinishedBusiness.Properties;
using UnityEngine.AddressableAssets;
using static RuleDefinitions;
using static EquipmentDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.CharacterClassDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FactionStatusDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.FeatureDefinitionCharacterPresentations;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.ItemDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.MerchantDefinitions;
using static SolastaUnfinishedBusiness.Api.DatabaseHelper.WeaponTypeDefinitions;

namespace SolastaUnfinishedBusiness.Models;

internal static class ItemCraftingMerchantContext
{
    internal static void Load()
    {
        CraftingContext.Load();
        PickPocketContext.Load();
        SwitchCustomIcons();
        SwitchAttuneArcaneShieldstaff();
        SwitchSetBeltOfDwarvenKindBeardChances();
        LoadClothingGorimStock();
        LoadInstrumentsGorimStock();
        SwitchFociItems();
        SwitchFociItemsDungeonMaker();
        SwitchRestockAntiquarian();
        SwitchRestockArcaneum();
        SwitchRestockCircleOfDanantar();
        SwitchRestockTowerOfKnowledge();
        SwitchStackableArtItems();
        SwitchStackableAxesAndDaggers();
        SwitchVersatileInventorySlots();
        LoadDontDisplayHelmets();
    }

    private static void LoadDontDisplayHelmets()
    {
        if (!SettingsContext.GuiModManagerInstance.HideHelmets)
        {
            return;
        }

        foreach (var armor in DatabaseRepository.GetDatabase<ItemDefinition>()
                     .Where(x => x.IsArmor))
        {
            if (armor.ItemPresentation.maleBodyPartBehaviours.Length == GraphicsCharacterDefinitions.BodyPartCount)
            {
                armor.ItemPresentation.maleBodyPartBehaviours[0] = GraphicsCharacterDefinitions.BodyPartBehaviour.Shape;
                armor.ItemPresentation.maleBodyPartBehaviours[1] = GraphicsCharacterDefinitions.BodyPartBehaviour.Shape;
            }

            // ReSharper disable once InvertIf
            if (armor.ItemPresentation.femaleBodyPartBehaviours.Length == GraphicsCharacterDefinitions.BodyPartCount)
            {
                armor.ItemPresentation.femaleBodyPartBehaviours[0] =
                    GraphicsCharacterDefinitions.BodyPartBehaviour.Shape;
                armor.ItemPresentation.femaleBodyPartBehaviours[1] =
                    GraphicsCharacterDefinitions.BodyPartBehaviour.Shape;
            }
        }
    }

    // The official items' own icons, kept the first time the switch sees each item (at startup, before it changes
    // any), so turning "Add custom icons to official game items" off puts them back without a restart (issue #27).
    private static readonly Dictionary<ItemDefinition, AssetReferenceSprite> OfficialIcons = [];

    internal static void SwitchCustomIcons()
    {
        SwitchCustomIcon(Bolt_Alchemy_Corrosive, "AcidBolt", Resources.AcidBolt, 120, 125);
        SwitchCustomIcon(Bolt_Alchemy_Flaming, "FlamingBolt", Resources.FlamingBolt, 120, 125);
        SwitchCustomIcon(Bolt_Alchemy_Flash, "RadiantBolt", Resources.RadiantBolt, 120, 125);
        SwitchCustomIcon(ArtisanToolSmithTools, "ArtisanToolSmithTools", Resources.ArtisanToolSmithTools, 118, 120);
        SwitchCustomIcon(HerbalismKit, "RecipeRadiantBolt", Resources.HerbalismKit, 120, 121);
    }

    private static void SwitchCustomIcon(ItemDefinition item, string name, byte[] bitmap, int sizeX, int sizeY)
    {
        if (!OfficialIcons.ContainsKey(item))
        {
            OfficialIcons.Add(item, item.GuiPresentation.spriteReference);
        }

        item.GuiPresentation.spriteReference = Main.Settings.AddCustomIconsToOfficialItems
            ? Sprites.GetSprite(name, bitmap, sizeX, sizeY)
            : OfficialIcons[item];
    }

    // The noble outfits renamed by colour while "Stock Gorim's store with all non-magical clothing" is on, with the
    // title each has while it is off.
    private static readonly List<(ItemDefinition Item, string Title, string ColourTitle)> NobleClothesTitles = [];

    // The lines are built whether the setting is on or not, and ShopStockContext lists them while it is on, so turning
    // it on or off needs no restart (issue #27).
    private static void LoadClothingGorimStock()
    {
        foreach (var item in DatabaseRepository.GetDatabase<ItemDefinition>().Where(
                     x => x.ArmorDescription?.ArmorType == "ClothesType" && !x.Magical &&
                          !x.SlotsWhereActive.Contains("TabardSlot") && x != ClothesCommon_Tattoo &&
                          x != ClothesWizard_B))
        {
            var stockClothing = new StockUnitDescription
            {
                itemDefinition = item,
                initialAmount = 2,
                initialized = true,
                factionStatus = Indifference.Name,
                maxAmount = 4,
                minAmount = 2,
                stackCount = 1,
                reassortAmount = 1,
                reassortRateValue = 1,
                reassortRateType = DurationType.Day
            };

            ShopStockContext.AddLine(Store_Merchant_Gorim_Ironsoot_Cyflen_GeneralStore, stockClothing,
                () => Main.Settings.StockGorimStoreWithAllNonMagicalClothing);
        }

        //rename valley noble's clothes by color to avoid confusion
        AddNobleClothesTitle(ClothesNoble_Valley_Silver, "Item/&Armor_Noble_ClothesTitle_Silver");
        AddNobleClothesTitle(ClothesNoble_Valley_Red, "Item/&Armor_Noble_ClothesTitle_Red");
        AddNobleClothesTitle(ClothesNoble_Valley_Purple, "Item/&Armor_Noble_ClothesTitle_Purple");
        AddNobleClothesTitle(ClothesNoble_Valley_Pink, "Item/&Armor_Noble_ClothesTitle_Pink");
        AddNobleClothesTitle(ClothesNoble_Valley_Orange, "Item/&Armor_Noble_ClothesTitle_Orange");
        AddNobleClothesTitle(ClothesNoble_Valley_Green, "Item/&Armor_Noble_ClothesTitle_Green");
        AddNobleClothesTitle(ClothesNoble_Valley_Cherry, "Item/&Armor_Noble_ClothesTitle_Cherry");
        AddNobleClothesTitle(ClothesNoble_Valley, "Item/&Armor_Noble_ClothesTitle_Valley");

        SwitchNobleClothesTitles();
    }

    private static void AddNobleClothesTitle(ItemDefinition item, string colourTitle)
    {
        NobleClothesTitles.Add((item, item.GuiPresentation.title, colourTitle));
    }

    internal static void SwitchNobleClothesTitles()
    {
        foreach (var (item, title, colourTitle) in NobleClothesTitles)
        {
            item.GuiPresentation.title = Main.Settings.StockGorimStoreWithAllNonMagicalClothing ? colourTitle : title;
        }
    }

    // built and listed as the clothing above
    private static void LoadInstrumentsGorimStock()
    {
        foreach (var item in DatabaseRepository.GetDatabase<ItemDefinition>().Where(
                     x => x.IsMusicalInstrument && !x.Magical))
        {
            var stockInstruments = new StockUnitDescription
            {
                itemDefinition = item,
                initialAmount = 2,
                initialized = true,
                factionStatus = Indifference.Name,
                maxAmount = 4,
                minAmount = 2,
                stackCount = 1,
                reassortAmount = 1,
                reassortRateValue = 1,
                reassortRateType = DurationType.Day
            };

            ShopStockContext.AddLine(Store_Merchant_Gorim_Ironsoot_Cyflen_GeneralStore, stockInstruments,
                () => Main.Settings.StockGorimStoreWithAllNonMagicalInstruments);
        }
    }

    internal static void SwitchSetBeltOfDwarvenKindBeardChances()
    {
        CharacterPresentationBeltOfDwarvenKind.occurencePercentage =
            Main.Settings.SetBeltOfDwarvenKindBeardChances;
        CharacterPresentationBeltOfDwarvenKind.GuiPresentation.description = Gui.Format(
            "Feature/&AlwaysBeardDescription",
            Main.Settings.SetBeltOfDwarvenKindBeardChances.ToString());
    }

    internal static void SwitchFociItems()
    {
        // ShopStockContext lists the foci on Hugo's definition while the setting is on (each line once, however often
        // this runs), and brings the stock of a Hugo already met in line with it
        foreach (var stockFocus in FocusDefinitionBuilder.StockFocus)
        {
            ShopStockContext.AddLine(Store_Merchant_Hugo_Requer_Cyflen_Potions, stockFocus,
                () => Main.Settings.StockHugoStoreWithAdditionalFoci);
        }

        ShopStockContext.Sync();

        FocusDefinitionBuilder.ArcaneStaff.GuiPresentation.hidden = !Main.Settings.StockHugoStoreWithAdditionalFoci;
        FocusDefinitionBuilder.DruidicAmulet.GuiPresentation.hidden = !Main.Settings
            .StockHugoStoreWithAdditionalFoci;
        FocusDefinitionBuilder.LivewoodClub.GuiPresentation.hidden = !Main.Settings
            .StockHugoStoreWithAdditionalFoci;
        FocusDefinitionBuilder.LivewoodStaff.GuiPresentation.hidden = !Main.Settings
            .StockHugoStoreWithAdditionalFoci;
    }

    internal static void SwitchFociItemsDungeonMaker()
    {
        FocusDefinitionBuilder.ArcaneStaff.inDungeonEditor = Main.Settings.EnableAdditionalFociInDungeonMaker;
        FocusDefinitionBuilder.DruidicAmulet.inDungeonEditor = Main.Settings.EnableAdditionalFociInDungeonMaker;
        FocusDefinitionBuilder.LivewoodClub.inDungeonEditor = Main.Settings.EnableAdditionalFociInDungeonMaker;
        FocusDefinitionBuilder.LivewoodStaff.inDungeonEditor = Main.Settings.EnableAdditionalFociInDungeonMaker;
    }

    internal static void SwitchAttuneArcaneShieldstaff()
    {
        if (Main.Settings.AllowAnyClassToUseArcaneShieldstaff)
        {
            ArcaneShieldstaff.RequiredAttunementClasses.Clear();
        }
        else
        {
            ArcaneShieldstaff.RequiredAttunementClasses.SetRange(Wizard, Cleric, Paladin, Ranger, Sorcerer, Warlock);
        }
    }

    internal static void SwitchRestockAntiquarian()
    {
        if (!Main.Settings.RestockAntiquarians)
        {
            return;
        }

        foreach (var stock in Store_Merchant_Antiquarians_Halman_Summer.StockUnitDescriptions.Where(
                     x => !x.ItemDefinition.Name.Contains("Manual") && !x.ItemDefinition.Name.Contains("Tome")))
        {
            stock.reassortAmount = 1;
            stock.reassortRateValue = 7;
        }
    }

    internal static void SwitchRestockArcaneum()
    {
        if (!Main.Settings.RestockArcaneum)
        {
            return;
        }

        foreach (var stock in Store_Merchant_Arcaneum_Heddlon_Surespell.StockUnitDescriptions)
        {
            stock.reassortAmount = 1;
        }
    }

    internal static void SwitchRestockCircleOfDanantar()
    {
        if (!Main.Settings.RestockCircleOfDanantar)
        {
            return;
        }

        foreach (var stock in Store_Merchant_CircleOfDanantar_Joriel_Foxeye.StockUnitDescriptions)
        {
            stock.reassortAmount = 1;
        }
    }

    internal static void SwitchRestockTowerOfKnowledge()
    {
        if (!Main.Settings.RestockTowerOfKnowledge)
        {
            return;
        }

        foreach (var stock in Store_Merchant_TowerOfKnowledge_Maddy_Greenisle.StockUnitDescriptions)
        {
            stock.reassortAmount = 1;
        }
    }

    internal static void SwitchStackableArtItems()
    {
        foreach (var art in DatabaseRepository.GetDatabase<ItemDefinition>()
                     .Where(x => x.Name.Contains("Art_Item")))
        {
            art.canBeStacked = Main.Settings.EnableStackableArtItems;
        }
    }

    internal static void SwitchStackableAxesAndDaggers()
    {
        foreach (var weapon in DatabaseRepository.GetDatabase<ItemDefinition>()
                     .Where(x =>
                         x.IsWeapon &&
                         (x.WeaponDescription.WeaponTypeDefinition == DaggerType ||
                          x.WeaponDescription.WeaponTypeDefinition == HandaxeType)))
        {
            weapon.canBeStacked = Main.Settings.EnableStackableAxesAndDaggers;
            weapon.stackSize = 5;
            weapon.defaultStackCount = -1;
        }
    }

    internal static void SwitchVersatileInventorySlots()
    {
        foreach (var item in DatabaseRepository.GetDatabase<ItemDefinition>()
                     .Where(a => a.UsableDeviceDescription is { UsableDeviceTags: not null } &&
                                 (a.UsableDeviceDescription.UsableDeviceTags.Contains("Potion") ||
                                  a.UsableDeviceDescription.UsableDeviceTags.Contains("Scroll"))))
        {
            if (Main.Settings.EnableVersatileAmmunitionSlots && Main.Settings.EnableVersatileOffHandSlot)
            {
                item.SlotTypes.SetRange("UtilitySlot",
                    "ContainerSlot",
                    "AmmunitionSlot",
                    "OffHandSlot");
                item.SlotsWhereActive.SetRange("UtilitySlot",
                    "AmmunitionSlot",
                    "OffHandSlot");
            }

            if (Main.Settings.EnableVersatileAmmunitionSlots && !Main.Settings.EnableVersatileOffHandSlot)
            {
                item.SlotTypes.SetRange("UtilitySlot",
                    "ContainerSlot",
                    "AmmunitionSlot");
                item.SlotsWhereActive.SetRange("UtilitySlot",
                    "AmmunitionSlot");
            }

            if (!Main.Settings.EnableVersatileAmmunitionSlots && Main.Settings.EnableVersatileOffHandSlot)
            {
                item.SlotTypes.SetRange("UtilitySlot",
                    "ContainerSlot",
                    "OffHandSlot");
                item.SlotsWhereActive.SetRange("UtilitySlot",
                    "OffHandSlot");
            }

            // ReSharper disable once InvertIf
            if (!Main.Settings.EnableVersatileAmmunitionSlots && !Main.Settings.EnableVersatileOffHandSlot)
            {
                item.SlotTypes.SetRange("UtilitySlot",
                    "ContainerSlot");
                item.SlotsWhereActive.SetRange("UtilitySlot");
            }
        }
    }

    // The items whose attunement "Remove attunement requirements" took off, and the item properties it made active and
    // visible, kept so turning it off puts them back without a restart (issue #27). The first run is after the mod's
    // fixes (BootContext), so a property a fix made visible (FixesContext.FixArmorClassOnLegendaryArmors) isn't kept
    // and stays visible when the setting is turned off. The heroes are refreshed when anything changed, so items they
    // wear follow at once; an item that needs attunement again works once the hero attunes to it.
    private static readonly List<ItemDefinition> ItemsWithAttunementRemoved = [];
    private static readonly List<ItemPropertyDescription> PropertiesMadeVisible = [];

    internal static void SwitchRemoveAttunementRequirements()
    {
        var changed = false;

        if (!Main.Settings.RemoveAttunementRequirements)
        {
            foreach (var item in ItemsWithAttunementRemoved)
            {
                item.requiresAttunement = true;
            }

            foreach (var staticProperty in PropertiesMadeVisible)
            {
                staticProperty.knowledgeAffinity = KnowledgeAffinity.InactiveAndHidden;
            }

            changed = ItemsWithAttunementRemoved.Count > 0 || PropertiesMadeVisible.Count > 0;
            ItemsWithAttunementRemoved.Clear();
            PropertiesMadeVisible.Clear();
        }
        else
        {
            foreach (var item in DatabaseRepository.GetDatabase<ItemDefinition>())
            {
                if (item.requiresAttunement)
                {
                    item.requiresAttunement = false;
                    ItemsWithAttunementRemoved.Add(item);
                    changed = true;
                }

                foreach (var staticProperty in item.StaticProperties
                             .Where(x => x.KnowledgeAffinity == KnowledgeAffinity.InactiveAndHidden))
                {
                    staticProperty.knowledgeAffinity = KnowledgeAffinity.ActiveAndVisible;
                    PropertiesMadeVisible.Add(staticProperty);
                    changed = true;
                }
            }
        }

        if (!changed || Gui.Game == null)
        {
            return;
        }

        // the features of the items the heroes wear, their armor class and their saves are worked out again
        foreach (var hero in SpellPointsContext.EnumerateHeroesWithGuests())
        {
            hero.RefreshAll();
        }
    }

    private sealed class FocusDefinitionBuilder : ItemDefinitionBuilder
    {
        internal static readonly HashSet<StockUnitDescription> StockFocus = [];

        internal static readonly ItemDefinition ArcaneStaff = CreateAndAddToDB(
            "CEArcaneStaff",
            Quarterstaff,
            FocusType.Arcane,
            QuarterstaffPlus1.GuiPresentation.SpriteReference);

        internal static readonly ItemDefinition DruidicAmulet = CreateAndAddToDB(
            "CEDruidicAmulet",
            ComponentPouch_ArcaneAmulet,
            FocusType.Druidic,
            BeltOfGiantHillStrength.GuiPresentation.SpriteReference);

        internal static readonly ItemDefinition LivewoodClub = CreateAndAddToDB(
            "CELivewoodClub",
            Club,
            FocusType.Druidic,
            Sprites.GetSprite("LivewoodClub", Resources.LivewoodClub, 128));

        internal static readonly ItemDefinition LivewoodStaff = CreateAndAddToDB(
            "CELivewoodStaff",
            Quarterstaff,
            FocusType.Druidic,
            StaffOfHealing.GuiPresentation.SpriteReference);

        private FocusDefinitionBuilder(
            string name,
            ItemDefinition original,
            FocusType type,
            [CanBeNull] AssetReferenceSprite assetReferenceSprite,
            [NotNull] params string[] slotTypes) : base(original, name, CeNamespaceGuid)
        {
            // Use IsXXXItem = true/SetIsXXXItem(true) before using the XXXItemDescription
            Definition.IsFocusItem = true;
            Definition.FocusItemDescription.focusType = type;
            Definition.GuiPresentation = GuiPresentationBuilder.Build(name, Category.Item);

            if (assetReferenceSprite != null)
            {
                Definition.GuiPresentation.spriteReference = assetReferenceSprite;
            }

            Definition.costs = ComponentPouch.Costs;

            if (slotTypes.Length > 0)
            {
                Definition.SlotTypes.SetRange(slotTypes);
                Definition.SlotTypes.Add(SlotTypeContainer);
                Definition.SlotsWhereActive.SetRange(slotTypes);
            }

            var stockFocus = new StockUnitDescription
            {
                itemDefinition = Definition,
                initialAmount = 1,
                initialized = true,
                factionStatus = Indifference.Name,
                maxAmount = 2,
                minAmount = 1,
                stackCount = 1,
                reassortAmount = 1,
                reassortRateValue = 1,
                reassortRateType = DurationType.Day
            };

            StockFocus.Add(stockFocus);
        }

        private static ItemDefinition CreateAndAddToDB(
            string name,
            ItemDefinition original,
            FocusType type,
            AssetReferenceSprite assetReferenceSprite,
            [NotNull] params string[] slotTypes)
        {
            return new FocusDefinitionBuilder(name, original, type, assetReferenceSprite, slotTypes).AddToDB();
        }
    }
}
