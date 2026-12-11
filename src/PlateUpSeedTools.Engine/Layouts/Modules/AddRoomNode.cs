using PlateUpSeedTools.Engine.Random;

namespace PlateUpSeedTools.Engine.Layouts.Modules;

/// <summary>
/// Port of Kitchen.Layouts.Modules.AddRoom: ONE new Room (a single ID draw) filling the whole
/// [X, X+Width) x [Y, Y+Height) rectangle, so every tile shares the same room instance.
/// </summary>
public sealed class AddRoomNode : SingleInputLayoutModuleNode
{
    public required int X { get; init; }

    public required int Y { get; init; }

    public required int Height { get; init; }

    public required int Width { get; init; }

    public required RoomType Type { get; init; }

    protected override void ActOn(LayoutBlueprint blueprint, UnityRandom rng)
    {
        var room = Room.Create(Type, rng);
        for (var y = Y; y < Y + Height; y++)
        {
            for (var x = X; x < X + Width; x++)
            {
                blueprint[x, y] = room;
            }
        }
    }
}
