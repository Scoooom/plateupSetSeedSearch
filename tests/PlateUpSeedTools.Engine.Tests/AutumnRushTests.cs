using System.Text.Json.Nodes;
using PlateUpSeedTools.Engine.Cards;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;
using Xunit;

namespace PlateUpSeedTools.Engine.Tests;

/// <summary>
/// Autumn Rush is a Workshop mod (steamModPUHasselFreeReplacement/AutumnRush), so its card and packs are
/// not in the game assets. Its IDs come from a real capture (GroundTruthLogger v1.14.0 AUTUMN_RUSH_*
/// lines) and are re-applied by the extractor's ModDefinedData. These tests pin the captured structure
/// and check the simulation behaves as the mod's source says. They are NOT a captured card-draw
/// sequence from a real Autumn Rush run.
/// </summary>
public class AutumnRushTests
{
    private const string Slug = "autumn-rush";
    private const int AutumnRushCardId = -794975431;
    private const int AutumnRushPackId = 173815062;
    private const int DailyDishesId = 1530960941;
    private const int AutumnDishCardsId = -320463696;
    private const int TurboCardId = 1958825350;
    private const int CommunityCardId = 319209671;
    private const int SpaghettiBaseId = 1764920765;
    private const int CoffeeBaseId = 16318784;
    private const int TomatoSoupId = -233806503;
    private const int ThemePackId = 786043106;
    private const int Starter = 0, Main = 1, Dessert = 2;
    private static readonly string[] Seeds = ["cuddle", "bbbg", "vqrj", "test", "4t8gwh", "abc", "qwerty", "m4p"];
    private static readonly int[] RushCardIds = [-37551439, -53330922, 2079763934];

    private static GameDataRepository CreateRepository() =>
        new(Path.Combine(AppContext.BaseDirectory, "data", "settings"));

    [Fact]
    public void ScheduleResolvesToCapturedPackAndCard()
    {
        var repo = CreateRepository();
        Assert.Equal(AutumnRushPackId, repo.ResolveCardSchedulePackId(Slug));
        Assert.Equal(AutumnRushCardId, repo.ResolveCardScheduleStartingUnlockId(Slug));
    }

    [Fact]
    public void PackOrderIsFranchiseThemeDailyNormal()
    {
        var repo = CreateRepository();
        Assert.Equal(new List<int> { 1355831133, 786043106, DailyDishesId, 1659224512 }, repo.GetPack(AutumnRushPackId).SubPackIds);
    }

    [Fact]
    public void DailyDishesIsAutumnDishCardsEveryDayWithoutEncourageSorter()
    {
        var repo = CreateRepository();
        var daily = repo.GetPack(DailyDishesId);
        var autumn = repo.GetPack(AutumnDishCardsId);

        Assert.Equal(1, daily.Condition!.DayInterval);
        Assert.Null(daily.SorterEncourageCard);
        Assert.NotNull(autumn.SorterEncourageCard);

        // Everything else is Autumn's own.
        Assert.Equal(autumn.Selector!.Group1, daily.Selector!.Group1);
        Assert.Equal(autumn.Selector.Group2, daily.Selector.Group2);
        Assert.Equal(autumn.Condition!.DayMin, daily.Condition.DayMin);
        Assert.Equal(autumn.Filter!.AllowBaseDishes, daily.Filter!.AllowBaseDishes);
        Assert.Equal(autumn.SorterPriority!.Probability, daily.SorterPriority!.Probability);
    }

    [Fact]
    public void CardBlocksExactlyTheRushCardsTurboBlocks()
    {
        var repo = CreateRepository();
        var blockedByAutumnRush = repo.AllUnlocksOrderedById
            .Where(u => u.BlockedByIds.Contains(AutumnRushCardId)).Select(u => u.Id).OrderBy(x => x).ToList();
        var blockedByTurbo = repo.AllUnlocksOrderedById
            .Where(u => u.BlockedByIds.Contains(TurboCardId)).Select(u => u.Id).OrderBy(x => x).ToList();

        Assert.Equal(RushCardIds.OrderBy(x => x).ToList(), blockedByAutumnRush);
        Assert.Equal(blockedByTurbo, blockedByAutumnRush);

        // Not Community's blocking: the Variety cards stay available.
        Assert.DoesNotContain(repo.AllUnlocksOrderedById, u => u.Name == "Variety" && u.BlockedByIds.Contains(AutumnRushCardId));
    }

    [Fact]
    public void RunSetupOwnsAutumnRushCardOnly()
    {
        var repo = CreateRepository();
        var setup = RunSetup.Resolve(repo, SpaghettiBaseId, 1, 0, repo.ResolveCardScheduleStartingUnlockId(Slug));

        Assert.Contains(AutumnRushCardId, setup.InitiallyOwnedIds);
        Assert.DoesNotContain(TurboCardId, setup.InitiallyOwnedIds);
        Assert.DoesNotContain(CommunityCardId, setup.InitiallyOwnedIds);
    }

    [Fact]
    public void OffersDishesEveryDay_AndNeverARushCard()
    {
        var repo = CreateRepository();
        var setup = RunSetup.Resolve(repo, SpaghettiBaseId, 1, 0, repo.ResolveCardScheduleStartingUnlockId(Slug));
        var sim = new CardDrawSimulator(repo, new Seed("cuddle"), AutumnRushPackId, setup);

        for (var day = 1; day <= 4; day++)
        {
            // Accept the first offered card each day, so later days run on a growing owned set.
            var result = sim.SimulateDay(day, o => o.Unlock1Id);

            // Days 1, 2, 4 have no other pack firing (franchise day 15, theme from day 5, normal every 3rd
            // day), so a dish offer there can only have come from the daily set.
            if (day != 3)
            {
                Assert.Equal(DailyDishesId, result.SourcePackId);
                Assert.NotNull(result.Unlock1Id);
            }

            foreach (var id in new[] { result.Unlock1Id, result.Unlock2Id })
            {
                Assert.DoesNotContain(id ?? 0, RushCardIds);
            }
        }
    }

    // --- MissingCourseFilter (mod 1.5.0): after days 4, 6 and 7 ---

    [Fact]
    public void OnlyTheDailyDishesPackHasTheCourseRule()
    {
        var repo = CreateRepository();
        Assert.Equal(
            new Dictionary<int, int> { [4] = Main, [6] = Starter, [7] = Dessert },
            repo.GetPack(DailyDishesId).Filter!.RequiredPhaseByDay);
        Assert.Null(repo.GetPack(AutumnDishCardsId).Filter!.RequiredPhaseByDay);
    }

    [Theory]
    [InlineData(SpaghettiBaseId, 6, Starter)]
    [InlineData(SpaghettiBaseId, 7, Dessert)]
    [InlineData(CoffeeBaseId, 4, Main)]
    public void MissingCourse_OffersTwoOfIt_IncludingRerolls(int startingDishId, int day, int phase)
    {
        var repo = CreateRepository();
        foreach (var seed in Seeds)
        {
            var sim = SimulatorOwning(repo, seed, startingDishId);
            foreach (var skipChoices in new[] { 0, 1 })
            {
                var (options, sourcePackId) = sim.PeekOffer(day, skipChoices);
                Assert.Equal(DailyDishesId, sourcePackId);
                Assert.NotEqual(options.Unlock1Id, options.Unlock2Id);
                Assert.True(repo.GetUnlock(options.Unlock1Id!.Value).ProvidesPhase(phase));
                Assert.True(repo.GetUnlock(options.Unlock2Id!.Value).ProvidesPhase(phase));
            }
        }
    }

    [Theory]
    [InlineData(SpaghettiBaseId, 4)] // a main is already owned
    [InlineData(TomatoSoupId, 6)]    // a starter was picked earlier
    [InlineData(CoffeeBaseId, 7)]    // a dessert is already owned
    public void CourseAlreadyOwned_OfferIsUnfiltered(int ownedDishId, int day)
    {
        var repo = CreateRepository();
        var unfiltered = CreateRepositoryWithoutCourseRule();
        foreach (var seed in Seeds)
        {
            int[] owned = ownedDishId == TomatoSoupId ? [SpaghettiBaseId, TomatoSoupId] : [ownedDishId];
            Assert.Equal(
                SimulatorOwning(unfiltered, seed, owned).PeekOffer(day),
                SimulatorOwning(repo, seed, owned).PeekOffer(day));
        }
    }

    [Fact]
    public void OtherDaysAreUnchanged()
    {
        var repo = CreateRepository();
        var unfiltered = CreateRepositoryWithoutCourseRule();
        foreach (var seed in Seeds)
        {
            foreach (var day in new[] { 1, 2, 3, 5, 8, 9, 10, 11, 12, 13, 14, 15 })
            {
                foreach (var dishId in new[] { SpaghettiBaseId, CoffeeBaseId })
                {
                    Assert.Equal(
                        SimulatorOwning(unfiltered, seed, dishId).PeekOffer(day),
                        SimulatorOwning(repo, seed, dishId).PeekOffer(day));
                }
            }
        }
    }

    [Fact]
    public void StarterTakenFromAHeatCard_LeavesDaySixUnfiltered()
    {
        var repo = CreateRepository();
        var unfiltered = CreateRepositoryWithoutCourseRule();
        var setup = RunSetup.Resolve(repo, SpaghettiBaseId, 1, 10, repo.ResolveCardScheduleStartingUnlockId(Slug));

        foreach (var seed in Seeds)
        {
            var sim = new CardDrawSimulator(repo, new Seed(seed), AutumnRushPackId, setup);
            var tookStarter = false;
            foreach (var day in new[] { 1, 2 })
            {
                sim.SimulateNight(day, (_, offered) =>
                {
                    foreach (var id in new[] { offered.Unlock1Id, offered.Unlock2Id })
                    {
                        if (!tookStarter && id is int cid && repo.GetUnlock(cid).ProvidesPhase(Starter))
                        {
                            tookStarter = true;
                            return cid;
                        }
                    }

                    return null;
                });
            }

            if (!tookStarter)
            {
                continue;
            }

            var owned = sim.OwnedSnapshot().Append(ThemeCardId(repo)).ToArray();
            var expected = new CardDrawSimulator(unfiltered, new Seed(seed), AutumnRushPackId, new ResolvedRunSetup([.. owned], setup.BonusPackIds)).PeekOffer(6);
            var actual = new CardDrawSimulator(repo, new Seed(seed), AutumnRushPackId, new ResolvedRunSetup([.. owned], setup.BonusPackIds)).PeekOffer(6);
            Assert.Equal(expected, actual);
            return;
        }

        Assert.Fail("No test seed was offered a starter by a heat card.");
    }

    [Fact]
    public void PossibleCardsFollowTheCourseRule()
    {
        var repo = CreateRepository();

        var withoutStarter = UnlockPackEvaluator.GetPossibleCardIds(repo, [AutumnRushPackId], [SpaghettiBaseId, ThemeCardId(repo)], 6, 0);
        Assert.NotEmpty(withoutStarter);
        Assert.All(withoutStarter, id => Assert.True(repo.GetUnlock(id).ProvidesPhase(Starter)));

        var withStarter = UnlockPackEvaluator.GetPossibleCardIds(repo, [AutumnRushPackId], [SpaghettiBaseId, TomatoSoupId, ThemeCardId(repo)], 6, 0);
        Assert.Contains(withStarter, id => !repo.GetUnlock(id).ProvidesPhase(Starter));
    }

    private static int ThemeCardId(GameDataRepository repo) => repo.GetPack(ThemePackId).FixedCandidateIds![0];

    /// <summary>Owns the given dishes plus a theme card, so the theme pack (ahead of the daily set from day 5) stays quiet.</summary>
    private static CardDrawSimulator SimulatorOwning(GameDataRepository repo, string seed, params int[] dishIds) =>
        new(repo, new Seed(seed), AutumnRushPackId,
            new ResolvedRunSetup([.. dishIds, AutumnRushCardId, ThemeCardId(repo)], []));

    private static GameDataRepository CreateRepositoryWithoutCourseRule()
    {
        var source = Path.Combine(AppContext.BaseDirectory, "data", "settings");
        var copy = Directory.CreateTempSubdirectory("autumn-rush-").FullName;
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(copy, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        var packsPath = Path.Combine(copy, "cards", "packs.json");
        var packs = JsonNode.Parse(File.ReadAllText(packsPath))!;
        Assert.True(packs[DailyDishesId.ToString()]!["filter"]!.AsObject().Remove("requiredPhaseByDay"));
        File.WriteAllText(packsPath, packs.ToJsonString());
        return new GameDataRepository(copy);
    }
}
