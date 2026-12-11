namespace PlateUpSeedTools.Engine.Data;

/// <summary>
/// data/settings/shop/dishes.json - what the shop filters and a dish's starting kitchen read from the menu. Produced from a
/// GroundTruthLogger "Run dish dump" by tools/gtl-import/import_dish_dump.py (the source fields live in Odin blobs the
/// DataExtractor can't read).
/// </summary>
public sealed class ShopMenuData
{
    /// <summary>AssetReference.CleanProcess.</summary>
    public int CleanProcessId { get; init; }

    public List<DishShopData> Dishes { get; init; } = [];

    /// <summary>Cards / appliances that add a decoration theme (UnlockCard.Effects / Appliance.AppliesEffects -> ThemeAddEffect).</summary>
    public List<ThemeSourceData> ThemeSources { get; init; } = [];

    public List<ProcessShopData> Processes { get; init; } = [];

    /// <summary>Every ShopEffect on a card / owned appliance (GTL dish dump SHOP_EFFECT lines). Empty until a dump with them is imported.</summary>
    public List<ShopEffectData> ShopEffects { get; init; } = [];
}

public sealed class ShopEffectData
{
    /// <summary>"card" (UnlockCard.Effects) or "appliance" (Appliance.AppliesEffects).</summary>
    public string Kind { get; init; } = "";

    public int Id { get; init; }

    public string Name { get; init; } = "";

    /// <summary>ShopEffect.AddStaple appliance ID (0 = none) - ShopEffectExtensions.AddStaple creates a CShopStaple that TagStaples reads.</summary>
    public int AddStaple { get; init; }

    public int BlueprintDeskAddition { get; init; }

    public int ExtraShopBlueprints { get; init; }

    public double ShopCostDecrease { get; init; }

    public bool RandomiseShopPrices { get; init; }

    public int ExtraStartingBlueprints { get; init; }

    public double BlueprintRebuyableChance { get; init; }

    public double BlueprintRefreshChance { get; init; }

    public double UpgradedShopChance { get; init; }
}

public sealed class DishShopData
{
    public required int Id { get; init; }

    public string Name { get; init; } = "";

    public int Type { get; init; }

    public bool RequiresCleaning { get; init; }

    public bool IsMainThatDoesNotNeedPlates { get; init; }

    public List<int> MinimumIngredientIds { get; init; } = [];

    public List<int> BeneficialIngredientIds { get; init; } = [];

    public List<DishProcessData> RequiredProcesses { get; init; } = [];

    public List<DishMenuItemData> Menu { get; init; } = [];

    /// <summary>Item.DedicatedProvider of each minimum ingredient - HandleNewDish places these as starting appliances.</summary>
    public List<int> DedicatedProviderIds { get; init; } = [];

    /// <summary>Process.BasicEnablingAppliance x EnablingApplianceCount for each required process.</summary>
    public List<DishProcessApplianceData> ProcessAppliances { get; init; } = [];

    public List<int> AlsoAddRecipeIds { get; init; } = [];
}

public sealed class DishProcessData
{
    public int Id { get; init; }

    /// <summary>Process.IsPseudoprocessFor (0 = none).</summary>
    public int PseudoFor { get; init; }
}

public sealed class DishMenuItemData
{
    public int ItemId { get; init; }

    /// <summary>KitchenData.MenuPhase: 0 Starter, 1 Main, 2 Dessert, 3 Side, 4 Complete.</summary>
    public int Phase { get; init; }
}

public sealed class DishProcessApplianceData
{
    public int ApplianceId { get; init; }

    public int Count { get; init; }
}

public sealed class ThemeSourceData
{
    public string Kind { get; init; } = "";

    public int Id { get; init; }

    public string Name { get; init; } = "";

    /// <summary>KitchenData.DecorationType flags the source adds.</summary>
    public int AddsTheme { get; init; }
}

public sealed class ProcessShopData
{
    public int Id { get; init; }

    public string Name { get; init; } = "";

    public int PseudoFor { get; init; }

    public int BasicEnablingApplianceId { get; init; }

    public int EnablingCount { get; init; }
}
