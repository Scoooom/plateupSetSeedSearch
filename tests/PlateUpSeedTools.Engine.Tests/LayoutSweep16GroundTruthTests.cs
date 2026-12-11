using System.Globalization;
using System.IO.Compression;
using System.Text.RegularExpressions;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Layouts;
using PlateUpSeedTools.Engine.Seeding;
using Xunit;

namespace PlateUpSeedTools.Engine.Tests;

/// <summary>
/// PlateUp 1.6 layout ground truth: replays the GroundTruthLogger v1.14.0 "Run layout sweep" capture
/// (2026-12-10) - the game's own LayoutSeed -> Graph.Build -> LayoutDecorator, per setting x 12 seeds -
/// and requires the engine to reproduce every room tile's type and every feature (door/hatch) exactly.
/// Covers the shared-pool ("normal") layouts, Banquet Hall/Elf Banquet, Witch Hut and Upton Abbey
/// (verified 12/12 seeds), which is the first real-game verification of Upton's layout.
///
/// Appliances: the real layout also includes decoration appliances placed by the setting's decorators
/// (not ported), so the check is that every appliance the ENGINE places is also in the real list at the
/// same position/rotation/ID (subset), not equality.
///
/// Known gaps deliberately NOT covered (omitted from the fixture): North Pole/santa-workshop (tiles match
/// but the setting's ConveyorDecorator turns two doors into EmployeesOnlyDoor - decorator not ported;
/// pre-existing, not a 1.6 change) and Bakery/Coffee Shop/Lake (1.6 gives each its own ForceLayout
/// profile - 206333080 / -1203731809 / -1207945624 - that the engine's consolidated "normal" doesn't have).
/// </summary>
public class LayoutSweep16GroundTruthTests
{
    private sealed record RealLayout(string Slug, string Setting, string Seed, Dictionary<(int, int), string> Tiles, List<string> Features, List<string> Appliances);

    private static int R(string s) => (int)Math.Round(double.Parse(s, CultureInfo.InvariantCulture));

    private static List<RealLayout> Load()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "LayoutSweep_1_6.txt.gz");
        using var reader = new StreamReader(new GZipStream(File.OpenRead(path), CompressionMode.Decompress));
        var result = new List<RealLayout>();
        string slug = "";
        RealLayout? cur = null;
        string? l;
        while ((l = reader.ReadLine()) is not null)
        {
            if (l.StartsWith("SLUG ")) { slug = l[5..]; }
            else if (l.StartsWith("LAYOUT_SWEEP_BEGIN"))
            {
                var m = Regex.Match(l, "setting=\"(.*?)\".*? seed=\"(.*?)\"");
                cur = new RealLayout(slug, m.Groups[1].Value, m.Groups[2].Value, new(), new(), new());
                result.Add(cur);
            }
            else if (cur is not null && l.StartsWith("TILE"))
            {
                var t = Regex.Match(l, "x=(-?\\d+) y=(-?\\d+) roomId=-?\\d+ roomType=(\\w+)");
                cur.Tiles[(int.Parse(t.Groups[1].Value), int.Parse(t.Groups[2].Value))] = t.Groups[3].Value;
            }
            else if (cur is not null && l.StartsWith("FEATURE"))
            {
                var f = Regex.Match(l, "tile1=\\((-?\\d+),(-?\\d+)\\) tile2=\\((-?\\d+),(-?\\d+)\\) type=(\\w+)");
                cur.Features.Add($"{f.Groups[1]},{f.Groups[2]}|{f.Groups[3]},{f.Groups[4]}|{f.Groups[5]}");
            }
            else if (cur is not null && l.StartsWith("APPLIANCE"))
            {
                var a = Regex.Match(l, "pos=\\(([^,]+),([^,]+),([^)]+)\\) rotY=(\\S+) applianceId=(-?\\d+)");
                cur.Appliances.Add($"{R(a.Groups[1].Value)},{R(a.Groups[3].Value)}|{((R(a.Groups[4].Value) % 360) + 360) % 360}|{a.Groups[5]}");
            }
        }

        return result;
    }

    [Fact]
    public void EngineReproducesEveryModeledLayoutOfTheReal16Sweep()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var layouts = Load();
        Assert.True(layouts.Count >= 40, $"fixture unexpectedly small ({layouts.Count})");
        Assert.Contains(layouts, x => x.Slug == "upton-abbey");

        var failures = new List<string>();
        foreach (var real in layouts)
        {
            var seed = new Seed(real.Seed);
            var (profile, graph) = repo.ResolveLayout(real.Slug, seed);
            var ours = CreateLayoutHelper.ConstructLayout(graph, profile, LayoutSeed.ConstructionSeed(seed));

            var tilesOk = ours.Blueprint.Tiles.Count == real.Tiles.Count
                && ours.Blueprint.Tiles.All(t => real.Tiles.TryGetValue((t.Key.X, t.Key.Y), out var type) && type == t.Value.Type.ToString());
            var ourFeatures = ours.Blueprint.Features.Select(f => $"{f.Tile1.X},{f.Tile1.Y}|{f.Tile2.X},{f.Tile2.Y}|{f.Type}").OrderBy(x => x);
            var featuresOk = ourFeatures.SequenceEqual(real.Features.OrderBy(x => x));
            var realApps = real.Appliances.ToHashSet();
            var ourApps = ours.Decorations.Select(a => $"{a.Position.X},{a.Position.Y}|{((a.RotationDegrees % 360) + 360) % 360}|{a.ApplianceId}").ToList();
            var appsOk = ourApps.All(realApps.Contains);

            if (!tilesOk || !featuresOk || !appsOk)
            {
                failures.Add($"{real.Setting}({real.Slug})/{real.Seed}: tiles={tilesOk} features={featuresOk} appliancesSubset={appsOk}");
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count}/{layouts.Count} layout(s) diverged from the real 1.6 game:\n" + string.Join("\n", failures.Take(15)));
    }
}
