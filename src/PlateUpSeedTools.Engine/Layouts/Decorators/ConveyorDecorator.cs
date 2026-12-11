using PlateUpSeedTools.Engine.Random;

namespace PlateUpSeedTools.Engine.Layouts.Decorators;

/// <summary>
/// Port of Kitchen.ConveyorDecorator (North Pole). Turns every Door feature into an EmployeesOnlyDoor, then builds the conveyor
/// loop between the kitchen's and the dining room's outside hatch on the left garden (BuildConveyorPath.BuildExteriorPath, a Grabber then
/// Belts), and places Grabber + shed placeholders on the remaining hatches of both outside rooms in a random (Random.value) order,
/// alternating output / input. Throws (=> attempt retried) when a required hatch is missing, like the original's .First().
/// </summary>
public static class ConveyorDecorator
{
    private enum Orientation { Right, Down, Left, Up }

    public static void Decorate(LayoutBlueprint blueprint, ConveyorDecoratorInfo config, UnityRandom rng, List<AppliancePlacement> decorations)
    {
        foreach (var feature in blueprint.Features)
        {
            if (feature.Type == FeatureType.Door)
            {
                feature.Type = FeatureType.EmployeesOnlyDoor;
            }
        }

        var bounds = blueprint.GetBounds();
        var outsideLeft = blueprint[bounds.MinX, 0];
        var outsideRight = blueprint[bounds.MaxX, 0];
        var reserved = new HashSet<LayoutPosition>();

        ConnectRooms(blueprint, outsideLeft, config, reserved, decorations, bounds);

        var isOutput = true;
        AddSheds(blueprint, outsideLeft, config, reserved, rng, decorations, ref isOutput);
        AddSheds(blueprint, outsideRight, config, reserved, rng, decorations, ref isOutput);
    }

    private static List<Feature> FeaturesBetween(LayoutBlueprint blueprint, Room room, RoomType other, FeatureType type) =>
        blueprint.Features.Where(f => f.Type == type
            && ((blueprint[f.Tile1].Id == room.Id && blueprint[f.Tile2].Type == other)
                || (blueprint[f.Tile2].Id == room.Id && blueprint[f.Tile1].Type == other))).ToList();

    private static (LayoutPosition, LayoutPosition) OrderedTiles(LayoutBlueprint blueprint, Feature feature, RoomType firstType) =>
        blueprint[feature.Tile1].Type == firstType ? (feature.Tile1, feature.Tile2) : (feature.Tile2, feature.Tile1);

    private static void AddSheds(
        LayoutBlueprint blueprint, Room outsideRoom, ConveyorDecoratorInfo config, HashSet<LayoutPosition> reserved,
        UnityRandom rng, List<AppliancePlacement> decorations, ref bool isOutput)
    {
        var hatches = FeaturesBetween(blueprint, outsideRoom, RoomType.Kitchen, FeatureType.Hatch);
        hatches.AddRange(FeaturesBetween(blueprint, outsideRoom, RoomType.Dining, FeatureType.Hatch));

        // `orderby Random.value`: one draw per element, in sequence, then a stable sort on the keys.
        var candidates = hatches
            .Where(h => !reserved.Contains(h.Tile1) && !reserved.Contains(h.Tile2))
            .Select(h => OrderedTiles(blueprint, h, outsideRoom.Type))
            .ToList();
        // Keys are drawn explicitly, one per candidate in sequence: the game's LINQ always evaluates the key selector (even for a single
        // candidate), whereas .NET's OrderBy skips it for a one-element list - which would shift every later draw (verified: this was the
        // only difference in the 2 North Pole layouts with exactly one free shed hatch on the left).
        var ordered = candidates.Select(c => (Tiles: c, Key: rng.Value)).OrderBy(k => k.Key).Select(k => k.Tiles).ToList();

        foreach (var (first, second) in ordered)
        {
            var relative = RelativeOrientation(second, first);
            Add(decorations, config.GrabberId, first, isOutput ? Flip(relative) : relative);
            Add(decorations, isOutput ? config.ShedOutputPlaceholderId : config.ShedInputPlaceholderId, first + Offset(relative), relative);
            isOutput = !isOutput;
        }
    }

    private static void ConnectRooms(
        LayoutBlueprint blueprint, Room outsideRoom, ConveyorDecoratorInfo config, HashSet<LayoutPosition> reserved,
        List<AppliancePlacement> decorations, Bounds bounds)
    {
        var kitchenHatch = FeaturesBetween(blueprint, outsideRoom, RoomType.Kitchen, FeatureType.Hatch).First();
        var diningHatch = FeaturesBetween(blueprint, outsideRoom, RoomType.Dining, FeatureType.Hatch).First();
        reserved.Add(kitchenHatch.Tile1);
        reserved.Add(kitchenHatch.Tile2);
        reserved.Add(diningHatch.Tile1);
        reserved.Add(diningHatch.Tile2);

        var kitchenTiles = OrderedTiles(blueprint, kitchenHatch, RoomType.Kitchen);
        var diningTiles = OrderedTiles(blueprint, diningHatch, RoomType.Dining);
        var kitchenOrientation = RelativeOrientation(kitchenTiles.Item1, kitchenTiles.Item2);
        var diningOrientation = RelativeOrientation(diningTiles.Item1, diningTiles.Item2);

        // Detour 3, as in CreateCounterClockwiseBeltPath; the original ignores BuildExteriorPath's bool result and uses whatever it built.
        var path = BuildExteriorPath(kitchenTiles.Item1, kitchenOrientation, diningTiles.Item1, diningOrientation, bounds, 3);
        var first = true;
        foreach (var (pos, orientation) in path)
        {
            Add(decorations, first ? config.GrabberId : config.BeltId, pos, orientation);
            first = false;
        }
    }

    /// <summary>Port of BuildConveyorPath.BuildExteriorPath. Bounds.Contains on the integer tile bounds is inclusive on all sides.</summary>
    private static List<(LayoutPosition, Orientation)> BuildExteriorPath(
        LayoutPosition start, Orientation startOrientation, LayoutPosition end, Orientation endOrientation, Bounds bounds, int detour)
    {
        detour = Math.Max(detour, 1);
        var result = new List<(LayoutPosition, Orientation)>();
        var startOffset = Offset(startOrientation);
        var endOffset = Offset(endOrientation);
        var current = new LayoutPosition(start.X + startOffset.X, start.Y + startOffset.Y);
        var target = new LayoutPosition(end.X + endOffset.X * detour, end.Y + endOffset.Y * detour);
        var orientation = startOrientation;
        var budget = 100;
        while (budget-- > 0)
        {
            if (current == end)
            {
                return result;
            }

            var next = current + Offset(orientation);
            if (next == target)
            {
                result.Add((current, orientation));
                orientation = RotateCcw(orientation);
                current = next;
            }
            else if (next.X < bounds.MinX || next.X > bounds.MaxX || next.Y < bounds.MinY || next.Y > bounds.MaxY)
            {
                orientation = RotateCcw(orientation);
            }
            else
            {
                result.Add((current, orientation));
                current = next;
            }
        }

        return result;
    }

    private static void Add(List<AppliancePlacement> decorations, int applianceId, LayoutPosition pos, Orientation orientation)
    {
        if (applianceId != 0)
        {
            decorations.Add(new AppliancePlacement(pos, applianceId, Degrees(orientation)));
        }
    }

    // OrientationHelpers: ToOffset (Up is +y/forward), GetRelativeOrientation(start, target) with the 0.1 tolerance (irrelevant for ints), RotateCCW, Flip.
    private static LayoutPosition Offset(Orientation o) => o switch
    {
        Orientation.Right => new LayoutPosition(1, 0),
        Orientation.Down => new LayoutPosition(0, -1),
        Orientation.Left => new LayoutPosition(-1, 0),
        _ => new LayoutPosition(0, 1),
    };

    private static Orientation RelativeOrientation(LayoutPosition start, LayoutPosition target)
    {
        if (start.X < target.X) return Orientation.Right;
        if (start.X > target.X) return Orientation.Left;
        if (start.Y > target.Y) return Orientation.Down;
        return Orientation.Up;
    }

    private static Orientation RotateCcw(Orientation o) => o switch
    {
        Orientation.Right => Orientation.Up,
        Orientation.Down => Orientation.Right,
        Orientation.Left => Orientation.Down,
        _ => Orientation.Left,
    };

    private static Orientation Flip(Orientation o) => o switch
    {
        Orientation.Right => Orientation.Left,
        Orientation.Down => Orientation.Up,
        Orientation.Left => Orientation.Right,
        _ => Orientation.Down,
    };

    /// <summary>Look rotation about +y: forward (Up) = 0, Right = 90, Down = 180, Left = 270.</summary>
    private static int Degrees(Orientation o) => o switch
    {
        Orientation.Right => 90,
        Orientation.Down => 180,
        Orientation.Left => 270,
        _ => 0,
    };
}
