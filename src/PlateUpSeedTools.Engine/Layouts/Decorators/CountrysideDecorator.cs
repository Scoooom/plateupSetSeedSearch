using PlateUpSeedTools.Engine.Random;

namespace PlateUpSeedTools.Engine.Layouts.Decorators;

/// <summary>
/// Port of the RNG behaviour of Kitchen.CountrysideDecorator (OnlyDecorateLowerHalf as configured).
/// The props it places are outdoor scenery only and are NOT emitted; what matters for layout fidelity
/// is (a) its Random.value draws, in exact order, because they advance the shared RNG stream that
/// the following decorator and any retry attempt continue from, and (b) the Ground prop it puts at
/// tile (0,0), which the next decorator treats as an already-used tile.
/// Unity Bounds min/max reduce to the integer tile bounds (center +/- size/2 is exact for ints).
/// </summary>
public static class CountrysideDecorator
{
    public static void Decorate(LayoutBlueprint blueprint, SettingDecoratorInfo info, UnityRandom rng, List<AppliancePlacement> decorations)
    {
        var bounds = blueprint.GetBounds();
        decorations.Add(new AppliancePlacement(new LayoutPosition(0, 0), GroundMarkerId, 0));

        // for x in [min.x-4, max.x+4] step 1: per scatter, the lower-edge draw, then (unless
        // OnlyDecorateLowerHalf) the upper-edge draw.
        for (var x = bounds.MinX - 4; x <= bounds.MaxX + 4; x++)
        {
            foreach (var p in info.CountrysideScatterProbabilities)
            {
                _ = rng.Value < (float)p;
                if (!info.CountrysideOnlyLowerHalf)
                {
                    _ = rng.Value < (float)p;
                }
            }
        }

        // for y in [min.y-2, max.y+2]: lower-half-only skips y >= 0 entirely; per scatter, the left edge
        // draw only happens when y > min.y (short-circuit &&), the right edge always.
        for (var y = bounds.MinY - 2; y <= bounds.MaxY + 2; y++)
        {
            if (info.CountrysideOnlyLowerHalf && y >= 0)
            {
                continue;
            }

            foreach (var p in info.CountrysideScatterProbabilities)
            {
                if (y > bounds.MinY)
                {
                    _ = rng.Value < (float)p;
                }

                _ = rng.Value < (float)p;
            }
        }
    }

    /// <summary>Stand-in ID for the Ground prop at (0,0); filtered from output (see LayoutDecorator callers) - it only marks the tile used.</summary>
    internal const int GroundMarkerId = 0;
}
