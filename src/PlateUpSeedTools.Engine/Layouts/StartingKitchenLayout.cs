using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Layouts.Decorators;

namespace PlateUpSeedTools.Engine.Layouts;

/// <summary>A parcel waiting outside the front door: an appliance parcel (<see cref="ApplianceId"/>) or an ingredient parcel (<see cref="ItemId"/>).</summary>
public sealed record StartingParcel(LayoutPosition Position, int? ApplianceId, int? ItemId, int? ProviderId, bool IsStartingEnvelope);

/// <summary>The kitchen the game hands out at the start of a run for one starting dish at one heat level.</summary>
public sealed record StartingKitchen(IReadOnlyList<AppliancePlacement> Appliances, IReadOnlyList<StartingParcel> Parcels, IReadOnlyList<LayoutPosition> PostTiles);

/// <summary>
/// The starting dish's effect on a freshly built layout, ground-truthed against the real game (GTL "Run starting-kitchen sweep"; see
/// tools/gtl-import/import_kitchen_sweep.py). Three things happen:
///  1. Heat 1+ swaps the layout's starter appliances for their <c>WeakVariant</c> (CreateNewKitchen.InitialiseHeat).
///  2. The dish's recipe (<see cref="StartingKitchenRecipe"/>) fills the layout's ingredient slots (appliance 1270423542) and removes the rest.
///  3. Whatever did not fit becomes parcels on the "post tiles": the two rows outside the front door (GenericSystemBase.GetPostTiles with
///     Pref.LettersSpawnInside off - the default), taking the first free tile each time. The Booking Desk starting envelope comes first.
///     The ingredient parcels see the SAME free-tile list as the appliance parcels (HandleNewIngredients runs in the same frame as
///     HandleNewDish, before the tile occupancy cache is rebuilt), so they can stack on an appliance parcel's tile - the live game does too.
/// </summary>
public static class StartingKitchenLayout
{
    public const int IngredientSlotId = 1270423542;

    /// <summary>Heat 1 and up carries HeatWeakStartingAppliances.</summary>
    public static bool UsesWeakStarters(int heat) => heat >= 1;

    public static StartingKitchen? Build(GameDataRepository repo, ConstructedLayout layout, int dishId, int sub, int heat)
    {
        var weak = UsesWeakStarters(heat);
        var slotCount = layout.Decorations.Count(d => d.ApplianceId == IngredientSlotId);
        if (!repo.TryGetStartingKitchenRecipe(dishId, sub, weak, slotCount, out var recipe))
        {
            return null;
        }

        // 1 + 2: weak starters, slots filled / removed
        var slotIndex = 0;
        var creates = recipe.Creates.ToDictionary(c => c.Slot);
        var appliances = new List<AppliancePlacement>();
        foreach (var placement in layout.Decorations)
        {
            if (placement.ApplianceId == IngredientSlotId)
            {
                var index = slotIndex++;
                if (creates.TryGetValue(index, out var create) && !create.Destroyed)
                {
                    appliances.Add(placement with { ApplianceId = create.Id });
                }

                continue;
            }

            var id = placement.ApplianceId;
            if (weak && repo.GetApplianceCatalogEntry(id)?.WeakVariantId is { } weakId)
            {
                id = weakId;
            }

            appliances.Add(placement with { ApplianceId = id });
        }

        // 3: parcels
        var postTiles = PostTiles(layout, appliances);
        var parcels = new List<StartingParcel>();
        if (postTiles.Count == 0)
        {
            return new StartingKitchen(appliances, parcels, postTiles);
        }

        var door = FrontDoorExternalTile(layout);
        var fallback = new LayoutPosition(door.X, door.Y - 1);
        var occupied = new HashSet<LayoutPosition>(appliances.Select(a => a.Position));

        // the starting envelope goes on the first free post tile before anything else exists
        var envelopeTile = postTiles[0];
        parcels.Add(new StartingParcel(envelopeTile, recipe.ApplianceParcels.FirstOrDefault(), null, null, true));
        var free = postTiles.Skip(1).ToList();

        var used = new HashSet<LayoutPosition>();
        var next = 0;
        LayoutPosition TakeTile()
        {
            while (next < free.Count)
            {
                var tile = free[next++];
                if (!used.Contains(tile) && !occupied.Contains(tile))
                {
                    used.Add(tile);
                    return tile;
                }
            }

            used.Add(fallback);
            return fallback;
        }

        foreach (var applianceId in recipe.ApplianceParcels.Skip(1))
        {
            parcels.Add(new StartingParcel(TakeTile(), applianceId, null, null, false));
        }

        used.Clear();
        next = 0;
        foreach (var parcel in recipe.IngredientParcels)
        {
            parcels.Add(new StartingParcel(TakeTile(), null, parcel.Item, parcel.Provider, false));
        }

        return new StartingKitchen(appliances, parcels, free);
    }

    /// <summary>The front door's outside tile (CFrontDoorMarker.Location is the inside tile; the game steps one tile down for the external one).</summary>
    public static LayoutPosition FrontDoorExternalTile(ConstructedLayout layout)
    {
        var door = layout.Blueprint.Features.First(f => f.Type == FeatureType.FrontDoor);
        return new LayoutPosition(door.Tile1.X, door.Tile1.Y - 1);
    }

    /// <summary>GenericSystemBase.GetPostTiles (outside variant): for each x across the layout, skipping the two door columns, the tile one row below
    /// the door's outside tile and the outside tile itself - minus the reroll/practice/nameplate tiles and anything already occupied.</summary>
    public static List<LayoutPosition> PostTiles(ConstructedLayout layout, IEnumerable<AppliancePlacement> placed)
    {
        var door = FrontDoorExternalTile(layout);
        var num = door.X > 0 ? -1 : 1;
        var reroll = new LayoutPosition(door.X + (num * 3), door.Y);
        var practice = new LayoutPosition(door.X + (num * 4), door.Y);
        var nameplate = new LayoutPosition(door.X < 3 ? door.X + 1 : door.X - 1, door.Y);
        var occupied = new HashSet<LayoutPosition>(placed.Select(a => a.Position));
        var bounds = layout.Blueprint.GetBounds();

        var result = new List<LayoutPosition>();
        for (var x = bounds.MinX; x < bounds.MaxX; x++)
        {
            if (x == door.X || x == door.X + 1)
            {
                continue;
            }

            foreach (var y in new[] { door.Y - 1, door.Y })
            {
                var tile = new LayoutPosition(x, y);
                if (tile != reroll && tile != practice && tile != nameplate && !occupied.Contains(tile))
                {
                    result.Add(tile);
                }
            }
        }

        return result;
    }
}
