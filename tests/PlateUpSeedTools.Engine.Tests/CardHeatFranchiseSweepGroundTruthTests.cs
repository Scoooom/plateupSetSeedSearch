using System.IO.Compression;
using System.Text.RegularExpressions;
using PlateUpSeedTools.Engine.Cards;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;
using Xunit;

namespace PlateUpSeedTools.Engine.Tests;

/// <summary>
/// PlateUp 1.6 heat + franchise card-draw ground truth: replays the GroundTruthLogger v1.14.26
/// "Run heat/franchise card sweep" capture (2026-12-11): every setting x 3 starting dishes x 6 seeds x
/// heat {2,5,10,15,Chill 3} (tier 0) and franchise tiers 1-3 with carryover cards (heat 0/2/10), days 0-15.
/// The sweep polls EVERY active pack in turn each night (the game shows each pack as its own popup),
/// accepting Unlock1 and updating the owned set after each pick. NOTE: the sweep polled the setting pack FIRST; the real game shows the
/// heat bonus packs first (see RealTurboHeat10RunShowsHeatCardsBeforeTheSettingsCard), so on the nights where two packs
/// offer, the sweep's owned-set evolution differs from the game's - those nights are only checked per pack
/// (EngineReproducesEveryPopupOfTheHeatAndFranchiseSweep), never replayed through the simulator.
/// </summary>
public class CardHeatFranchiseSweepGroundTruthTests
{
    private sealed record Popup(int Day, int PackIdx, int PackId, int? U1, int? U2, int? Src);

    private sealed record Run(string Label, int Tier, int Heat, int SettingPackId, int? StartingUnlockId, int DishId, string Seed,
        List<int> Carryover, List<int> Packs, HashSet<int> InitialOwned, List<Popup> Popups);

    private static List<Run> LoadRuns()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "CardHeatFranchiseSweep_1_6.txt.gz");
        using var gz = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var reader = new StreamReader(gz);
        var runs = new List<Run>();
        Run? cur = null;
        string? line;
        int? N(string s) => s == "null" ? null : int.Parse(s);
        List<int> Ids(string s) => s.Length == 0 ? [] : s.Split(',').Select(int.Parse).ToList();
        while ((line = reader.ReadLine()) is not null)
        {
            if (line.StartsWith("CARD_HF_BEGIN"))
            {
                var m = Regex.Match(line, "setting=\"(.*?)\" settingId=-?\\d+ packId=(-?\\d+) startingUnlockId=(null|-?\\d+) dish=\"(.*?)\" dishId=(-?\\d+) seed=\"(.*?)\" seedHash=-?\\d+ tier=(\\d+) heat=(-?\\d+) carryover=\\[(.*?)\\] packs=\\[(.*?)\\] initialOwned=\\[(.*?)\\]");
                cur = new Run($"{m.Groups[1].Value}/{m.Groups[4].Value}/{m.Groups[6].Value}/heat{m.Groups[8].Value}/tier{m.Groups[7].Value}",
                    int.Parse(m.Groups[7].Value), int.Parse(m.Groups[8].Value), int.Parse(m.Groups[2].Value), N(m.Groups[3].Value), int.Parse(m.Groups[5].Value),
                    m.Groups[6].Value, Ids(m.Groups[9].Value), Ids(m.Groups[10].Value), Ids(m.Groups[11].Value).ToHashSet(), []);
                runs.Add(cur);
            }
            else if (cur is not null && line.StartsWith("CARD_HF_DAY"))
            {
                var m = Regex.Match(line, "day=(\\d+) pack=(\\d+) packId=(-?\\d+) unlock1Id=(null|-?\\d+)(?: unlock1Name=\".*?\")? unlock2Id=(null|-?\\d+)(?: unlock2Name=\".*?\")? sourcePackId=(null|-?\\d+)");
                cur.Popups.Add(new Popup(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), N(m.Groups[4].Value), N(m.Groups[5].Value), N(m.Groups[6].Value)));
            }
        }

        return runs;
    }

    /// <summary>The engine's own setup (heat cards, bonus packs, carryover) must equal what the real game derived.</summary>
    [Fact]
    public void RunSetupMatchesTheRealHeatCardsAndBonusPacks()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var failures = new List<string>();
        foreach (var run in LoadRuns())
        {
            var setup = RunSetup.Resolve(repo, run.DishId, null, run.Heat, run.StartingUnlockId, run.Carryover);
            var expectedPacks = run.Packs.Skip(1).OrderBy(x => x).ToList();
            if (!setup.InitiallyOwnedIds.SetEquals(run.InitialOwned) || !setup.BonusPackIds.OrderBy(x => x).SequenceEqual(expectedPacks))
            {
                failures.Add($"{run.Label}: owned/packs differ (ours packs=[{string.Join(",", setup.BonusPackIds)}] real=[{string.Join(",", expectedPacks)}])");
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} run(s):\n" + string.Join("\n", failures.Distinct().Take(10)));
    }

    /// <summary>Replays every popup of every run through the engine's pack evaluator (all packs in turn, owned set updated per pick).</summary>
    [Fact]
    public void EngineReproducesEveryPopupOfTheHeatAndFranchiseSweep()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var runs = LoadRuns();
        var failures = new List<string>();
        var multiPackNights = 0;
        foreach (var run in runs)
        {
            var owned = new HashSet<int>(run.InitialOwned);
            foreach (var p in run.Popups)
            {
                var rng = new FixedSeedContext(new Seed(run.Seed), unchecked(84902921 * 1231231 + p.Day)).UseSubcontext(1).CreateRandom();
                var (opts, src) = UnlockPackEvaluator.GetOptionsWithSource(repo, p.PackId, owned, new UnlockRequest(p.Day, run.Tier), rng);
                if (opts.Unlock1Id != p.U1 || opts.Unlock2Id != p.U2 || (p.U1 is not null && src != p.Src))
                {
                    failures.Add($"{run.Label} day {p.Day} pack#{p.PackIdx}: real=({p.U1},{p.U2},src {p.Src}) ours=({opts.Unlock1Id},{opts.Unlock2Id},src {src})");
                    break;
                }

                if (p.U1 is int id)
                {
                    if (p.PackIdx > 0)
                    {
                        multiPackNights++;
                    }

                    owned.Add(id);
                }
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} run(s) diverged from the real 1.6 game:\n" + string.Join("\n", failures.Take(15)));
    }

    /// <summary>
    /// Pins WHERE a night produces offers from more than one pack (the game shows each pack as its own popup, so a
    /// real player picks twice). CardDrawSimulator still takes only the first pack's offer; this documents that the
    /// divergence is confined to Turbo and Upton Abbey (their setting pack offers on days 1-2), heat >= 2, days 1-2.
    /// Every other setting/heat/tier combination in the sweep never has two offering packs on one night.
    /// </summary>
    [Fact]
    public void MultiPackNightsAreConfinedToTurboAndUptonAtHeat2Plus()
    {
        var multi = LoadRuns()
            .SelectMany(r => r.Popups.Where(p => p.U1 is not null).GroupBy(p => p.Day).Where(g => g.Count() > 1).Select(g => (Run: r, Day: g.Key)))
            .ToList();
        Assert.NotEmpty(multi);
        Assert.All(multi, m =>
        {
            Assert.True(m.Run.Label.StartsWith("Turbo/") || m.Run.Label.StartsWith("Upton Abbey/"), m.Run.Label);
            Assert.True(m.Run.Heat >= 2 && m.Day is 1 or 2, $"{m.Run.Label} day {m.Day}");
        });
    }

    /// <summary>The simulator itself (not just the pack evaluator): every night of every run, including the two-popup nights.</summary>
    [Fact]
    public void SimulatorReproducesEveryNightUpToTheFirstTwoPopupNight()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var failures = new List<string>();
        var twoPopupNights = 0;
        foreach (var run in LoadRuns())
        {
            var setup = RunSetup.Resolve(repo, run.DishId, null, run.Heat, run.StartingUnlockId, run.Carryover);
            var sim = new CardDrawSimulator(repo, new Seed(run.Seed), run.SettingPackId, setup, run.Tier);
            foreach (var night in run.Popups.GroupBy(p => p.Day))
            {
                var expected = night.Where(p => p.U1 is not null).ToList();
                if (expected.Count > 1)
                {
                    twoPopupNights++;
                    break; // the sweep's pack order differs from the real game's from here on - see the class comment
                }

                var result = sim.SimulateNight(night.Key, (_, o) => o.Unlock1Id);
                var actual = CardDrawSimulator.Popups(result).Where(p => p.Unlock1Id is not null).ToList();
                if (actual.Count != expected.Count || actual.Zip(expected).Any(z => z.First.Unlock1Id != z.Second.U1 || z.First.Unlock2Id != z.Second.U2))
                {
                    failures.Add($"{run.Label} day {night.Key}: real {expected.Count} popup(s), ours {actual.Count}");
                    break;
                }
            }
        }

        Assert.True(twoPopupNights > 0);
        Assert.True(failures.Count == 0, $"{failures.Count} run(s):\n" + string.Join("\n", failures.Take(10)));
    }

    /// <summary>
    /// REAL capture (Player.log 2026-12-12): Turbo schedule, Pies, heat 10, seed "cuddle", played by hand through night 2. On nights 1 and 2
    /// the game showed the heat packs' popups first (Heat 2's pack, Heat 10's pack), then Turbo's own - and each pick fed the next popup's owned
    /// set. Picks: night 1 Ice Cream (Heat 10 popup) then Herd Mentality (Turbo); night 2 Vegetable Pies (Heat 2 popup) then Leisurely Eating (Turbo).
    /// </summary>
    [Fact]
    public void RealTurboHeat10RunShowsHeatCardsBeforeTheSettingsCard()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        const int pies = -133939790;
        var setup = RunSetup.Resolve(repo, pies, null, 10, repo.ResolveCardScheduleStartingUnlockId("turbo"));
        var sim = new CardDrawSimulator(repo, new Seed("cuddle"), repo.ResolveCardSchedulePackId("turbo")!.Value, setup);

        // (day) -> expected popups as (unlock1, unlock2, pick), in order.
        var picks = new Dictionary<int, (int U1, int U2, int Pick)[]>
        {
            [1] = [(2012685115, 373996608, 373996608), (1696424557, 1642577536, 1642577536)], // Carrot Soup/Ice Cream -> Ice Cream; Mandarin Starter/Herd Mentality -> Herd Mentality
            [2] = [(-1802123036, -1992316049, -1802123036), (-997241706, -287956430, -287956430)], // Vegetable Pies/Mushroom Pies -> Vegetable Pies; Meat Soup/Leisurely Eating -> Leisurely Eating
        };
        for (var day = 0; day <= 2; day++)
        {
            var result = sim.SimulateNight(day, (i, o) => picks.TryGetValue(day, out var exp) && i < exp.Length ? exp[i].Pick : o.Unlock1Id);
            var popups = CardDrawSimulator.Popups(result).Where(p => p.Unlock1Id is not null).ToList();
            if (!picks.TryGetValue(day, out var expected))
            {
                Assert.Empty(popups);
                continue;
            }

            Assert.Equal(expected.Length, popups.Count);
            for (var i = 0; i < expected.Length; i++)
            {
                Assert.Equal(expected[i].U1, popups[i].Unlock1Id);
                Assert.Equal(expected[i].U2, popups[i].Unlock2Id);
            }
        }
    }
}
