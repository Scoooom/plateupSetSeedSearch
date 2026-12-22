using System.IO.Compression;
using System.Text.Json;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Layouts;
using PlateUpSeedTools.Engine.Seeding;
using Xunit;
using Xunit.Abstractions;

namespace PlateUpSeedTools.Engine.Tests;

/// <summary>
/// PlateUp 1.6.1 starting-kitchen ground truth: GTL "Run starting-kitchen sweep" (v1.14.42, 2026-12-21) - the game's own layout builder plus its
/// own HandleNewDish / HandleNewIngredients / ProvideStartingEnvelopes / DestroyBlockedProviders systems, for every setting x 4 seeds x every
/// starting dish (both sub-option cards) x heat 0/1/10 = 5,184 runs. The engine (<see cref="StartingKitchenLayout"/>, data/settings/starting-kitchen.json)
/// must reproduce, per run: the ingredient slot order, the weak-starter swap, every appliance placed on a slot, every parcel and its tile.
/// Also checked against hand-played runs on the real game (Alpine/cuddle/Pies, SBGD North Pole/Pies, Sundaes option 2 on North Pole and Alpine) - see CLAUDE.md.
/// </summary>
public class StartingKitchenGroundTruthTests(ITestOutputHelper output)
{
    private static readonly Dictionary<string, string> SlugBySetting = new()
    {
        ["Alpine"] = "normal", ["Autumn"] = "normal", ["Bakery"] = "normal", ["City"] = "normal", ["Coffee Shop"] = "normal",
        ["Country"] = "normal", ["Halloween"] = "normal", ["Lake"] = "normal", ["Romantic"] = "normal", ["Turbo"] = "normal",
        ["Banquet Hall"] = "banquet-hall", ["Elf Banquet"] = "banquet-hall", ["Witch Hut"] = "witch-hut",
        ["North Pole"] = "santa-workshop", ["Upton Abbey"] = "upton-abbey",
    };

    /// <summary>Settings where the real parcel tiles still differ from the engine's: their decorators place props on the post-tile rows (unported).</summary>
    private static readonly HashSet<string> ParcelGapSettings = ["Halloween", "Witch Hut", "Turbo", "City"];

    private const int KnownParcelGapRuns = 504;

    private static readonly HashSet<int> WeakPairIds = [-1248669347, 1521405905, 1154757341, -703157650, -1068749602, 179021494, 380220741, -951016989, 209074140, -995798081, -266993023, 307023830];

    private static JsonElement LoadRuns()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "StartingKitchen_1_6.json.gz");
        using var stream = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        return JsonDocument.Parse(stream).RootElement.GetProperty("runs").Clone();
    }

    private static (double X, double Z) Pos(JsonElement e, int i) => (e[i].GetDouble(), e[i + 1].GetDouble());

    [Fact]
    public void EngineReproducesTheRealStartingKitchenForEveryRun()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var runs = LoadRuns();
        Assert.True(runs.GetArrayLength() >= 5000, "fixture unexpectedly small");

        var layouts = new Dictionary<(string, string), ConstructedLayout>();
        var failures = new Dictionary<string, List<string>>();
        void Fail(string kind, string detail)
        {
            if (!failures.TryGetValue(kind, out var list))
            {
                failures[kind] = list = [];
            }

            list.Add(detail);
        }

        var checkedRuns = 0;
        foreach (var run in runs.EnumerateArray())
        {
            var setting = run.GetProperty("setting").GetString()!;
            var seedText = run.GetProperty("seed").GetString()!;
            var slug = SlugBySetting[setting];
            var seed = new Seed(seedText);
            if (!layouts.TryGetValue((slug, seedText), out var layout))
            {
                var (profile, graph) = repo.ResolveLayout(slug, seed);
                layouts[(slug, seedText)] = layout = CreateLayoutHelper.ConstructLayout(graph, profile, LayoutSeed.ConstructionSeed(seed));
            }

            var dishId = run.GetProperty("dishId").GetInt32();
            var sub = run.GetProperty("sub").GetInt32();
            var heat = run.GetProperty("heat").GetInt32();
            var label = $"{setting}/{seedText}/dish {dishId} sub {sub} heat {heat}";
            checkedRuns++;

            // ingredient slot order
            var realSlots = run.GetProperty("slots").EnumerateArray().Select(s => ((int)s[0].GetDouble(), (int)s[1].GetDouble())).ToList();
            var ourSlots = layout.Decorations.Where(d => d.ApplianceId == StartingKitchenLayout.IngredientSlotId).Select(d => (d.Position.X, d.Position.Y)).ToList();
            if (!realSlots.SequenceEqual(ourSlots))
            {
                Fail("slot order", label);
                continue;
            }

            var kitchen = StartingKitchenLayout.Build(repo, layout, dishId, sub, heat);
            if (kitchen is null)
            {
                Fail("no recipe", label);
                continue;
            }

            // weak / normal starter placements (every layout appliance among the six heat-swapped pairs)
            var realWeak = run.GetProperty("weakPlaced").EnumerateArray()
                .Select(e => $"{e[0].GetInt32()}@{(int)e[1].GetDouble()},{(int)e[2].GetDouble()}").Order().ToList();
            var ourWeak = kitchen.Appliances.Where(a => WeakPairIds.Contains(a.ApplianceId))
                .Select(a => $"{a.ApplianceId}@{a.Position.X},{a.Position.Y}").ToHashSet();
            // the dish's own creates are not part of PLACED (logged before the systems run), so only compare what the real layout lists
            if (!realWeak.All(ourWeak.Contains))
            {
                Fail("starter swap", label);
            }

            // appliances created on slots (net of the blocked providers that get deleted again)
            foreach (var c in run.GetProperty("creates").EnumerateArray())
            {
                var ok = kitchen.Appliances.Any(a => a.ApplianceId == c[0].GetInt32() && a.Position.X == (int)c[1].GetDouble() && a.Position.Y == (int)c[2].GetDouble());
                if (!ok)
                {
                    Fail("slot appliance", label);
                    break;
                }
            }

            foreach (var d in run.GetProperty("destroyed").EnumerateArray())
            {
                if (kitchen.Appliances.Any(a => a.ApplianceId == d[0].GetInt32() && a.Position.X == (int)d[1].GetDouble() && a.Position.Y == (int)d[2].GetDouble()))
                {
                    Fail("blocked provider kept", label);
                    break;
                }
            }

            // parcels (the starting envelope is also listed among the real appliance parcels)
            var realParcels = run.GetProperty("applianceParcels").EnumerateArray().Select(p => $"A{p[0].GetInt32()}@{(int)p[1].GetDouble()},{(int)p[2].GetDouble()}")
                .Concat(run.GetProperty("ingredientParcels").EnumerateArray().Select(p => $"I{p[0].GetInt32()}/{p[1].GetInt32()}@{(int)p[2].GetDouble()},{(int)p[3].GetDouble()}"))
                .Order().ToList();
            var ourParcels = kitchen.Parcels
                .Select(p => p.ItemId is { } item ? $"I{item}/{p.ProviderId}@{p.Position.X},{p.Position.Y}" : $"A{p.ApplianceId}@{p.Position.X},{p.Position.Y}")
                .Order().ToList();
            if (!realParcels.SequenceEqual(ourParcels))
            {
                // Settings whose own decorators put props on the two rows outside the front door (HalloweenDecorator, WitchDecorator, StreetDecorator)
                // change which post tiles are free; those decorators are not ported, so only the PARCEL TILES are a known gap there.
                Fail(ParcelGapSettings.Contains(setting) ? "parcels (known gap: unported setting decorator)" : "parcels",
                    $"{label}\n      real: {string.Join(" ", realParcels)}\n      ours: {string.Join(" ", ourParcels)}");
            }
        }

        foreach (var (kind, list) in failures)
        {
            output.WriteLine($"{kind}: {list.Count} run(s); by setting/seed: "
                + string.Join(", ", list.GroupBy(x => string.Join('/', x.Split('\n')[0].Split('/').Take(2))).Select(g => $"{g.Key}={g.Count()}")));
            foreach (var s in list.Take(4))
            {
                output.WriteLine("   " + s);
            }
        }

        var gap = failures.GetValueOrDefault("parcels (known gap: unported setting decorator)")?.Count ?? 0;
        failures.Remove("parcels (known gap: unported setting decorator)");
        Assert.True(gap <= KnownParcelGapRuns, $"known parcel gap grew: {gap} > {KnownParcelGapRuns}");
        Assert.True(failures.Count == 0, $"{failures.Sum(f => f.Value.Count)} divergence(s) over {checkedRuns} runs: "
            + string.Join(", ", failures.Select(f => $"{f.Key}={f.Value.Count}")) + "\n" + string.Join("\n", failures.SelectMany(f => f.Value.Take(2).Select(v => $"[{f.Key}] {v}"))));
    }
}
