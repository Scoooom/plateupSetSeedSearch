using System.IO.Compression;
using System.Text.RegularExpressions;
using PlateUpSeedTools.Engine.Cards;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;
using Xunit;

namespace PlateUpSeedTools.Engine.Tests;

/// <summary>
/// PlateUp 1.6 card-draw ground truth: replays the GroundTruthLogger v1.14.1 "Run card-draw sweep"
/// capture (2026-12-10, no mods besides GTL and its dependencies) - 576 runs = every restaurant
/// setting (Upton Abbey included) x 3 starting dishes x 12 seeds x days 0-15 - and requires the engine
/// to reproduce EVERY day's two offers and which sub-pack produced them. The sweep calls the game's own
/// UnlockPack.GetOptions with accept-Unlock1 and an owned set of {starting dish, setting.StartingUnlock},
/// heat 0, tier 0, no reroll (see Fixtures/CardSweep_1_6_clean.txt.gz). Replaces the pre-1.6 captures,
/// which the 1.6 card pool and pack-order changes invalidated.
///
/// Findings this capture pinned (all in data/settings/cards/packs.json): Theme Cards Pack is a fixed
/// 4-card set and is tried right after the Franchise pack in every composite (despite the asset order);
/// June/Halloween Cards use group-based sets; January Cards' encourage list has 4 cards; Upton Abbey's
/// pack; the 1.6 dish-type filter; Autumn Rush (a Workshop mod's card) is NOT in the vanilla pool.
/// </summary>
public class CardSweep16GroundTruthTests
{
    private sealed record Run(string Label, int PackId, int? StartingUnlockId, int DishId, string Seed, List<(int Day, int? U1, int? U2, int? Src)> Days);

    private static List<Run> LoadRuns()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "CardSweep_1_6_clean.txt.gz");
        using var gz = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var reader = new StreamReader(gz);
        var runs = new List<Run>();
        Run? cur = null;
        string? line;
        int? Nullable(string s) => s == "null" ? null : int.Parse(s);
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.StartsWith("CARD_SWEEP_BEGIN"))
            {
                var m = Regex.Match(line, "setting=\"(.*?)\" settingId=-?\\d+ packId=(-?\\d+) startingUnlockId=(null|-?\\d+) dish=\"(.*?)\" dishId=(-?\\d+) seed=\"(.*?)\"");
                cur = new Run($"{m.Groups[1].Value}/{m.Groups[4].Value}/{m.Groups[6].Value}", int.Parse(m.Groups[2].Value), Nullable(m.Groups[3].Value), int.Parse(m.Groups[5].Value), m.Groups[6].Value, []);
                runs.Add(cur);
            }
            else if (cur is not null && line.StartsWith("CARD_SWEEP_DAY"))
            {
                var m = Regex.Match(line, "day=(\\d+) unlock1Id=(null|-?\\d+)(?: unlock1Name=\".*?\")? unlock2Id=(null|-?\\d+)(?: unlock2Name=\".*?\")? sourcePackId=(null|-?\\d+)");
                cur.Days.Add((int.Parse(m.Groups[1].Value), Nullable(m.Groups[2].Value), Nullable(m.Groups[3].Value), Nullable(m.Groups[4].Value)));
            }
        }

        return runs;
    }

    [Fact]
    public void EngineReproducesEveryDayOfTheReal16Sweep()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var runs = LoadRuns();
        Assert.Equal(576, runs.Count);

        var failures = new List<string>();
        var days = 0;
        foreach (var run in runs)
        {
            var setup = RunSetup.Resolve(repo, run.DishId, subOptionChoice: null, heatLevel: 0, startingUnlockId: run.StartingUnlockId);
            var sim = new CardDrawSimulator(repo, new Seed(run.Seed), run.PackId, setup);
            foreach (var (day, u1, u2, src) in run.Days)
            {
                var r = sim.SimulateDay(day, o => o.Unlock1Id);
                days++;
                if (r.Unlock1Id != u1 || r.Unlock2Id != u2 || (u1 is not null && r.SourcePackId != src))
                {
                    failures.Add($"{run.Label} day {day}: real=({u1},{u2},src {src}) ours=({r.Unlock1Id},{r.Unlock2Id},src {r.SourcePackId})");
                    break; // later days of this run depend on the diverged owned set
                }
            }
        }

        Assert.Equal(9216, days);
        Assert.True(failures.Count == 0, $"{failures.Count} run(s) diverged from the real 1.6 game:\n" + string.Join("\n", failures.Take(15)));
    }
}
