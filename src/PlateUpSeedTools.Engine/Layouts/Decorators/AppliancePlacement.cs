namespace PlateUpSeedTools.Engine.Layouts.Decorators;

public sealed record AppliancePlacement(LayoutPosition Position, int ApplianceId, int RotationDegrees);

/// <summary>
/// The subset of KitchenData.LayoutProfile/RestaurantSetting fields the decorators need. Appliance
/// references are plain int IDs here (matching AssetReference-style IDs) rather than the game's
/// GameDataObject references, since the Engine doesn't load full appliance definitions.
/// </summary>
public sealed class LayoutProfileInfo
{
    public required int TableApplianceId { get; init; }

    public required int CounterApplianceId { get; init; }

    public required int MaximumTables { get; init; }

    public required IReadOnlyList<int> RequiredApplianceIds { get; init; }

    public SettingDecoratorInfo? Decorators { get; init; }

    /// <summary>
    /// What the player owns the moment a run starts, as far as the shop cares: the layout's required appliances plus appliances the setting's own
    /// decorators place (Bakery's ingredient appliances, Upton's rug). The shop reads ownership only, and e.g. "sell only as duplicate" / "blocked by
    /// appliance" rules depend on these (verified against GTL's settings drift scenarios).
    /// </summary>
    public IReadOnlyList<int> StartingOwnedApplianceIds =>
        Decorators is null
            ? RequiredApplianceIds
            : [.. RequiredApplianceIds, .. Decorators.BakeryIngredientIds, .. Decorators.PlacedAppliances.Select(p => p.ApplianceId)];
}

/// <summary>
/// The RNG-relevant slice of a RestaurantSetting.Decorators list, currently only Bakery's
/// (Bakery: CountrysideDecorator then BakeryDecorator; North Pole: CountrysideDecorator then ConveyorDecorator). Other decorators are either not needed by an extracted
/// setting or are cosmetic-only and unported (see LayoutDecorator).
/// </summary>
public sealed class SettingDecoratorInfo
{
    public IReadOnlyList<double> CountrysideScatterProbabilities { get; init; } = [];

    public bool CountrysideOnlyLowerHalf { get; init; }

    public IReadOnlyList<int> BakeryIngredientIds { get; init; } = [];

    /// <summary>AppliancePlacerDecorator: fixed appliances at fixed positions (Upton's rug).</summary>
    public IReadOnlyList<PlacedApplianceInfo> PlacedAppliances { get; init; } = [];

    /// <summary>North Pole's ConveyorDecorator.DecorationsConfiguration (null = not used).</summary>
    public ConveyorDecoratorInfo? Conveyor { get; init; }
}

public sealed class ConveyorDecoratorInfo
{
    public int GrabberId { get; init; }

    public int BeltId { get; init; }

    public int ShedInputPlaceholderId { get; init; }

    public int ShedOutputPlaceholderId { get; init; }
}

public sealed record PlacedApplianceInfo(int X, int Y, int ApplianceId);
