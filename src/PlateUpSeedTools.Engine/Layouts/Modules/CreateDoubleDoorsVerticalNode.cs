using PlateUpSeedTools.Engine.Random;

namespace PlateUpSeedTools.Engine.Layouts.Modules;

/// <summary>Port of Kitchen.Layouts.Modules.CreateDoubleDoorsVertical (no parameters).</summary>
public sealed class CreateDoubleDoorsVerticalNode : SingleInputLayoutModuleNode
{
    protected override void ActOn(LayoutBlueprint blueprint, UnityRandom rng)
    {
        if (blueprint.Tiles.Count == 0)
        {
            return;
        }

        // Faithful to the original: the outer foreach keeps iterating the ORIGINAL list, while the
        // inner foreach re-reads blueprint.Features each outer iteration (so it sees the replaced
        // list after a match), and `break` only exits the inner loop.
        foreach (var feature in blueprint.Features)
        {
            if (feature.Type != FeatureType.Door)
            {
                continue;
            }

            foreach (var feature2 in blueprint.Features)
            {
                var sameRow = (feature.Tile1.Y == feature2.Tile1.Y && feature.Tile2.Y == feature2.Tile2.Y)
                    || (feature.Tile2.Y == feature2.Tile1.Y && feature.Tile1.Y == feature2.Tile2.Y);
                if (!sameRow)
                {
                    continue;
                }

                var num = feature.Tile1.X - feature2.Tile2.X;
                if (num > 0 && (float)num <= 1.5f)
                {
                    var (lo, hi) = feature.Tile1.Y < feature.Tile2.Y
                        ? (feature.Tile1.Y, feature.Tile2.Y)
                        : (feature.Tile2.Y, feature.Tile1.Y);
                    blueprint.Features =
                    [
                        new Feature(new LayoutPosition(feature.Tile1.X, lo), new LayoutPosition(feature.Tile1.X, hi), FeatureType.DoorReversed),
                        new Feature(new LayoutPosition(feature2.Tile1.X, lo), new LayoutPosition(feature2.Tile1.X, hi), FeatureType.Door),
                    ];
                    break;
                }
            }
        }
    }
}
