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
            repo, [.. setup.BonusPackIds, packId], setup.InitiallyOwnedIds,
            [.. pinned.Select(p => ((int?)p.Day, p.Matcher))], day, Horizon, 0);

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
    public void APinnedTargetLimitsWhatCanFollow()
    {
        var repo = CreateRepository();
        var (packId, setup) = Resolve(repo, null, 0);
        var individualDining = repo.AllUnlocksOrderedById.First(u => u.Name == "Individual Dining").Id;
        var mediumGroups = repo.AllUnlocksOrderedById.First(u => u.Name == "Medium Groups").Id;

        Assert.DoesNotContain(mediumGroups, Reachable(repo, packId, setup, 9, (3, new TargetMatcher.ExactCard(individualDining))));
        Assert.Contains(mediumGroups, Reachable(repo, packId, setup, 9));
    }

    // The five examples the rule was agreed with: Tacos, a card every day, no heat.
    [Theory]
    [InlineData("", "Sponge Cake", 4, true)]
    [InlineData("", "Sponge Cake", 1, false)]
    [InlineData("1=Sundaes;2=Salad", "Sponge Cake", 3, false)]
    [InlineData("", "Affogato", 3, true)]
    [InlineData("1=Sundaes", "Affogato", 3, false)]
    // The whole form has to fit: Affogato's two requirements use nights 1 and 2, leaving none for Cakes.
    [InlineData("3=Affogato", "Sponge Cake", 4, false)]
    [InlineData("3=Affogato", "Coffee", 1, true)]
    [InlineData("3=Affogato", "Sundaes", 1, false)]
    // The screenshot's case: one night before day 2, two requirements.
    [InlineData("1=Sundaes", "Affogato", 2, false)]
    // An impossible row (Affogato straight after Sundaes) still uses its night, so there is none left for Cakes.
    [InlineData("1=Sundaes;2=Affogato", "Sponge Cake", 3, false)]
    // ...and it does not empty the other lists.
    [InlineData("1=Sundaes;2=Affogato", "Salad", 3, true)]
    // An "any day" row can supply the requirement, and "Any Dessert" does not stand in for Cakes.
    [InlineData("any=Cakes", "Sponge Cake", 2, true)]
    [InlineData("any=Cakes", "Sponge Cake", 1, false)]
    [InlineData("1=class:5", "Sponge Cake", 2, false)]
    public void RequiredCardsMustFitOnEarlierNights(string form, string card, int day, bool listed)
    {
        var repo = CreateRepository();
        int Id(string name) => repo.AllUnlocksOrderedById.First(u => u.Name == name && !u.ModOnly).Id;
        var packId = repo.ResolveCardSchedulePackId("autumn-rush")!.Value;
        var setup = RunSetup.Resolve(repo, Id("Tacos"), null, 0, repo.ResolveCardScheduleStartingUnlockId("autumn-rush"));
        var rows = form.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(entry =>
        {
            var parts = entry.Split('=');
            TargetMatcher matcher = parts[1].StartsWith("class:")
                ? new TargetMatcher.AnyOfClass(int.Parse(parts[1][6..]))
                : new TargetMatcher.ExactCard(Id(parts[1]));
            return (parts[0] == "any" ? (int?)null : int.Parse(parts[0]), matcher);
        }).ToList();

        var ids = UnlockPackEvaluator.GetReachableCardIds(repo, [packId], setup.InitiallyOwnedIds, rows, day, Horizon, 0);

        Assert.Equal(listed, ids.Contains(Id(card)));
    }

    // With two picks from a real run already in the form, every card that run offered on other nights stays listed.
    [Theory]
    [InlineData(null)]
    [InlineData("autumn-rush")]
    public void CardsOfARunStayListedWithThatRunsOtherPicksInTheForm(string? schedule)
    {
        var repo = CreateRepository();
        var (packId, setup) = Resolve(repo, schedule, 0);
        var random = new System.Random(2);
        for (var run = 0; run < 60; run++)
        {
            var sim = new CardDrawSimulator(repo, new Seed($"f{run}"), packId, setup);
            var picks = new List<(int Day, int Card)>();
            for (var day = 0; day <= Horizon; day++)
            {
                sim.SimulateNight(day, (_, offered) =>
                {
                    var pick = offered.Unlock2Id is int second && random.Next(2) == 0 ? second : offered.Unlock1Id!.Value;
                    picks.Add((day, pick));
                    return pick;
                });
            }

            var inForm = picks.OrderBy(_ => random.Next()).Take(2).ToList();
            foreach (var (day, card) in picks.Except(inForm))
            {
                var rows = inForm.Select(p => ((int?)p.Day, (TargetMatcher)new TargetMatcher.ExactCard(p.Card))).ToList();
                var ids = UnlockPackEvaluator.GetReachableCardIds(repo, [.. setup.BonusPackIds, packId], setup.InitiallyOwnedIds, rows, day, Horizon, 0);
                Assert.True(ids.Contains(card), $"run {run}: day {day} {repo.GetUnlock(card).Name} missing with {string.Join(", ", inForm.Select(p => $"{p.Day}={repo.GetUnlock(p.Card).Name}"))}");
            }
        }
    }
}
