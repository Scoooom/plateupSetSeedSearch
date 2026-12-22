namespace PlateUpSeedTools.Engine.Data;

/// <summary>
/// One entry of data/settings/appliance-catalog.json (written by tools/icons/import_icons.py): every appliance the
/// game has, with the display name, how the layout renderer should treat it, its icon file and its heat-level
/// "weak" variant. Replaces the old tiny appliances.json whose "Provider" names doubled as a hide-from-preview flag.
/// </summary>
public sealed class ApplianceCatalogEntry
{
    public required string Name { get; init; }

    /// <summary>normal, ingredientSlot, grabber, belt, shedInput or shedOutput.</summary>
    public string Role { get; init; } = ApplianceRoles.Normal;

    /// <summary>File name under wwwroot/images/appliances, or null when the dump has no usable top-down render.</summary>
    public string? IconFile { get; init; }

    /// <summary>True when the renderer must draw this itself (its top-down render is blank: sheds, snow scenery).</summary>
    public bool Drawn { get; init; }

    /// <summary>True for logic-only appliances with nothing to see.</summary>
    public bool Invisible { get; init; }

    /// <summary>The Appliance.WeakVariant the game swaps in for starting appliances at heat 1+ (null when there is none).</summary>
    public int? WeakVariantId { get; init; }
}

public static class ApplianceRoles
{
    public const string Normal = "normal";
    public const string IngredientSlot = "ingredientSlot";
    public const string Grabber = "grabber";
    public const string Belt = "belt";
    public const string ShedInput = "shedInput";
    public const string ShedOutput = "shedOutput";
}
