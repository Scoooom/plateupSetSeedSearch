namespace PlateUpSeedTools.Web.Contracts;

public sealed record LayoutResponse(
    string Seed,
    string SettingSlug,
    string SettingName,
    int LayoutProfileId,
    // The resolved named map size (e.g. "Diner") - null for a setting that forces its own bespoke
    // layout (ForceLayoutId is never one of the 5 shared-pool IDs LayoutSeed.TryGetSize knows about),
    // where size isn't a meaningful concept at all. See LayoutSeed.TryGetSize.
    string? MapSizeName,
    int Width,
    int Height,
    IReadOnlyList<TileDto> Tiles,
    IReadOnlyList<ApplianceDto> Appliances,
    IReadOnlyList<FeatureDto> Features,
    int TableApplianceId,
    // Set when the request named a starting dish: Appliances then already holds the dish's providers/process appliances
    // (in place of the generic ingredient slots) and the heat swaps. Parcels outside the front door are deliberately not shown.
    LayoutDishDto? Dish = null);

/// <summary>The starting dish / sub-option / heat a layout was built for (see /preview/{setting}/{seed}/{dish}/{heat}).</summary>
public sealed record LayoutDishDto(string Slug, string Name, int Heat, bool WeakStarters);

public readonly record struct TileDto(int X, int Y, string RoomType, int RoomId);

/// <summary>
/// One placed appliance. <c>Role</c> is the appliance catalog's layout role (normal, grabber, belt, shedInput, shedOutput);
/// <c>IconFile</c> is the file under /images/appliances (null = nothing to show, draw it yourself or fall back to initials);
/// <c>PairIndex</c> (0-based) links a North Pole shed to the shed it teleports to - an input and an output with the same
/// index are a pair; null for everything else.
/// </summary>
public readonly record struct ApplianceDto(
    int X, int Y, int ApplianceId, string ApplianceName, int RotationDegrees,
    string Role = "normal", string? IconFile = null, int? PairIndex = null);

/// <summary>
/// A door/hatch/etc. on the wall segment between two adjacent tiles (Kitchen.Layouts.Features.Feature).
/// FrontDoor is the entrance/exit players spawn at and walk through each customer wave - the single
/// most speedrun-relevant coordinate in a layout, since it fixes where the run's pathing starts.
/// </summary>
public readonly record struct FeatureDto(int Tile1X, int Tile1Y, int Tile2X, int Tile2Y, string Type);
