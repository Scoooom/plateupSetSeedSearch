using PlateUpSeedTools.Engine.Random;

namespace PlateUpSeedTools.Engine.Layouts.Decorators;

/// <summary>
/// Port of Kitchen.BakeryDecorator: a counter on every hatch tile (without a door) of each Unassigned
/// room, and the configured ingredient appliances in a row along the flat-wall tiles of the Storage room,
/// starting from a random free tile. Throws LayoutFailureException (=> the whole layout attempt is
/// retried) when the Storage room has no tile / not enough spaces - this is what makes real Bakery
/// layouts take several attempts.
/// </summary>
public static class BakeryDecorator
{
    public static void Decorate(LayoutBlueprint blueprint, LayoutProfileInfo profile, SettingDecoratorInfo info, UnityRandom rng, List<AppliancePlacement> decorations)
    {
        var queue = new Queue<int>(info.BakeryIngredientIds);
        // Snapshot of used tiles BEFORE this decorator (Countryside's Ground prop sits on (0,0)).
        var usedTiles = new List<LayoutPosition>(decorations.Select(d => d.Position));

        // The Ground marker (see CountrysideDecorator) only blocks the tile; it is not a real placement.
        decorations.RemoveAll(d => d.ApplianceId == CountrysideDecorator.GroundMarkerId);

        foreach (var room in blueprint.Rooms())
        {
            switch (room.Type)
            {
                case RoomType.Unassigned:
                    foreach (var tile in blueprint.TilesOfRoom(room))
                    {
                        if (blueprint.HasFeature(tile, FeatureType.Hatch) && !blueprint.HasFeature(tile, FeatureType.Door))
                        {
                            decorations.Add(new AppliancePlacement(tile, profile.CounterApplianceId, KitchenDecorator.FindWallRotation(blueprint, tile)));
                        }
                    }

                    break;

                case RoomType.Storage:
                {
                    var roomTiles = blueprint.TilesOfRoom(room);
                    var candidates = roomTiles.Where(x => !usedTiles.Contains(x)).ToList();
                    var current = NextTile(candidates[rng.Range(0, candidates.Count)]);
                    while (queue.Count > 0)
                    {
                        decorations.Add(new AppliancePlacement(current, queue.Dequeue(), KitchenDecorator.FindWallRotation(blueprint, current)));
                        usedTiles.Add(current);
                        current = NextTile(current);
                    }

                    LayoutPosition NextTile(LayoutPosition tile)
                    {
                        foreach (var candidate in blueprint.AdjacentInRoom(tile).Concat(roomTiles))
                        {
                            if (blueprint.IsTileAccessible(candidate) && !blueprint.HasFeature(candidate)
                                && blueprint.IsTileFlatWall(candidate) && !usedTiles.Contains(candidate))
                            {
                                usedTiles.Add(candidate);
                                return candidate;
                            }
                        }

                        throw new LayoutFailureException("Not enough spaces to place kitchen equipment");
                    }

                    break;
                }
            }
        }
    }
}
