using PlateUpSeedTools.Engine.Cards;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;
using Xunit;
using Xunit.Abstractions;

namespace PlateUpSeedTools.Engine.Tests;

/// <summary>The search form's dropdown (GetReachableCardIds) against the simulated draw.</summary>
public class ReachableCardsTests(ITestOutputHelper output)
{
    private const int SpaghettiBaseId = 1764920765;
    private const int Horizon = 15;

    private static GameDataRepository CreateRepository() =>
        new(Path.Combine(AppContext.BaseDirectory, "data", "settings"));

    private static (int PackId, ResolvedRunSetup Setup) Resolve(GameDataRepository repo, string? schedule, int heat) =>
        repo.ListSettings().Any(s => s.Slug == schedule)
            ? (repo.ResolveUnlockPackId(schedule!), RunSetup.Resolve(repo, SpaghettiBaseId, 1, heat, repo.GetSetting(schedule!).StartingUnlockId))
            : (repo.ResolveCardSchedulePackId(schedule) ?? GameDataRepository.DefaultUnlockPackId,
                RunSetup.Resolve(repo, SpaghettiBaseId, 1, heat, repo.ResolveCardScheduleStartingUnlockId(schedule)));

    private static HashSet<int> Reachable(
        GameDataRepository repo, int packId, ResolvedRunSetup setup, int? day, params (int Day, TargetMatcher Matcher)[] pinned) =>
        UnlockPackEvaluator.GetReachableCardIds(
            repo, [.. setup.BonusPackIds, packId], setup.BonusPackIds, setup.InitiallyOwnedIds, pinned, [], day, Horizon, 0);

    // Nothing a real run can offer may be missing from the dropdown: random seeds, random picks.
    [Theory]
    [InlineData(null, 0)]
    [InlineData(null, 10)]
    [InlineData("autumn-rush", 0)]
    [InlineData("autumn-rush", 10)]
    [InlineData("turbo", 2)]
    [InlineData("autumn", 0)]
    [InlineData("santa-workshop", 0)]
    [InlineData("upton-abbey", 0)]
    public void EveryCardOfferedBySomeRunIsReachable(string? schedule, int heat)
    {
        var repo = CreateRepository();
        var (packId, setup) = Resolve(repo, schedule, heat);
        var seen = Enumerable.Range(0, Horizon + 1).Select(_ => new HashSet<int>()).ToArray();
        var random = new System.Random(1);
        for (var run = 0; run < 4000; run++)
        {
            var sim = new CardDrawSimulator(repo, new Seed($"r{run}"), packId, setup);
            for (var day = 0; day <= Horizon; day++)
            {
                sim.SimulateNight(day, (_, offered) =>
                {
                    seen[day].Add(offered.Unlock1Id!.Value);
                    if (offered.Unlock2Id is int second)
                    {
                        seen[day].Add(second);
                        return random.Next(2) == 0 ? second : offered.Unlock1Id;
                    }

                    return offered.Unlock1Id;
                });
            }
        }

        foreach (var day in new[] { 0, 1, 3, 4, 6, 7, 9, 12, 15 })
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var reachable = Reachable(repo, packId, setup, day);
            output.WriteLine($"day {day}: dropdown took {timer.ElapsedMilliseconds} ms");
            Assert.Empty(seen[day].Except(reachable).Select(id => $"day {day}: {repo.GetUnlock(id).Name}"));

            // Listed but never seen is possible (rare cards); report it rather than guess a bound.
            var unseen = reachable.Except(seen[day]).Select(id => repo.GetUnlock(id).Name).Order().ToList();
            if (unseen.Count > 0)
            {
                output.WriteLine($"day {day}: {unseen.Count} listed but not seen in 4000 runs: {string.Join(", ", unseen)}");
            }
        }
    }

    [Fact]
    public void AutumnRush_DaySix_CountsStartersAndThemesPickedOnUntargetedNights()
    {
        var repo = CreateRepository();
        var (packId, setup) = Resolve(repo, "autumn-rush", 0);
        var names = Reachable(repo, packId, setup, 6).Select(id => repo.GetUnlock(id).Name).ToList();

        Assert.Contains("Apple Pies", names);
        Assert.Contains("Tomato Soup", names);
    }

    [Fact]
    public void AnyStarterTargetCountsAsOwningAStarter()
    {
        var repo = CreateRepository();
        var (packId, setup) = Resolve(repo, "autumn-rush", 0);
        var names = Reachable(repo, packId, setup, 6, (2, new TargetMatcher.AnyOfClass(4))).Select(id => repo.GetUnlock(id).Name).ToList();

        Assert.Contains("Apple Pies", names);
    }

    [Fact]
    public void APinnedTargetLimitsWhatCanFollow()
    {
        var repo = CreateRepository();
        var (packId, setup) = Resolve(repo, null, 0);
        var individualDining = repo.AllUnlocksOrderedById.First(u => u.Name == "Individual Dining").Id;
        var mediumGroups = repo.AllUnlocksOrderedById.First(u => u.Name == "Medium Groups").Id;

        Assert.DoesNotContain(mediumGroups, Reachable(repo, packId, setup, 9, (3, new TargetMatcher.ExactCard(individualDining))));
        Assert.Contains(mediumGroups, Reachable(repo, packId, setup, 9));
    }
}
