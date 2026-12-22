namespace PlateUpSeedTools.Engine.Data;

/// <summary>data/settings/starting-kitchen.json (written by tools/gtl-import/import_kitchen_sweep.py from a GTL "Run starting-kitchen sweep").</summary>
public sealed class StartingKitchenFile
{
    public string Source { get; init; } = "";

    public List<StartingKitchenRecipe> Recipes { get; init; } = [];
}

/// <summary>
/// What the game's HandleNewDish + HandleNewIngredients do to a fresh kitchen for one starting dish (+ sub-option card) with normal (heat 0) or
/// weak (heat 1+) starter appliances and a layout with <see cref="Slots"/> ingredient slots. The real game's sweep showed this depends on
/// nothing else (same recipe for every setting with that many slots and every seed), so it is stored as data rather than re-derived.
/// </summary>
public sealed class StartingKitchenRecipe
{
    public int DishId { get; init; }

    /// <summary>0 = no sub-option, 1/2 = the dish's first/second option card.</summary>
    public int Sub { get; init; }

    public bool Weak { get; init; }

    public int Slots { get; init; }

    /// <summary>Appliances placed on the layout's ingredient slots (Slot = index among the layout's slot placements, in placement order).</summary>
    public List<RecipeCreate> Creates { get; init; } = [];

    /// <summary>Appliance parcels that overflow to the post tiles, in order; the first is the Booking Desk starting envelope.</summary>
    public List<int> ApplianceParcels { get; init; } = [];

    public List<RecipeIngredientParcel> IngredientParcels { get; init; } = [];

    /// <summary>Items whose providers the dish blocks (DestroyBlockedProviders).</summary>
    public List<int> BlockedItems { get; init; } = [];
}

public sealed class RecipeCreate
{
    public int Id { get; init; }

    public int Slot { get; init; }

    /// <summary>True when the dish blocks this provider: the game creates it and then deletes it again.</summary>
    public bool Destroyed { get; init; }
}

public sealed class RecipeIngredientParcel
{
    public int Item { get; init; }

    public int Provider { get; init; }
}
