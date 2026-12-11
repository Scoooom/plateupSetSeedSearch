using PlateUpSeedTools.Engine.Cards;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;
using PlateUpSeedTools.Engine.Shop;
using Xunit;

namespace PlateUpSeedTools.Engine.Tests;

public class OtFriendlyCheckerTests
{
    private static GameDataRepository LoadRepo() => new(Path.Combine(AppContext.BaseDirectory, "data", "settings"));

    // PlateUp 1.6 ground truth (real runs, 2026-12-10, "Seeds affect everything" on; also reproduced by GTL's ShopSim).
    // CreateShopOptions adds appliances restricted to the CURRENT season, chosen from the player's system date, so the
    // pool - and therefore which seeds are "OT friendly" - depends on the date. On the Christmas date of these runs
    // (season 2) "test" offers Research Desk on days 1, 2 and 4 (day-2 buy, day-3 toss), while "vqrj" does NOT.
    private const int Christmas = 2;

    [Fact]
    public void SeedTest_InChristmasSeason_IsOtFriendly()
    {
        var repo = LoadRepo();
        Assert.True(OtFriendlyChecker.Matches(repo, new Seed("test"), "normal", Christmas));
    }

    [Fact]
    public void SeedVqrj_InChristmasSeason_IsNotOtFriendly()
    {
        // Real 1.6 run: vqrj offered Research Desk on day 1 but not day 2 (it did in the pre-1.6 capture).
        var repo = LoadRepo();
        Assert.False(OtFriendlyChecker.Matches(repo, new Seed("vqrj"), "normal", Christmas));
    }

    [Fact]
    public void OtFriendlyResultDependsOnSeason()
    {
        // The Normal-season pool (190 options) differs from the Christmas pool (196), changing the shuffle.
        var repo = LoadRepo();
        Assert.NotEqual(
            OtFriendlyChecker.Matches(repo, new Seed("test"), "normal", 0),
            OtFriendlyChecker.Matches(repo, new Seed("test"), "normal", Christmas));
    }

    private const int PiesId = -133939790;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void SeedBbbg_WithPiesMenu_IsOtFriendlyInEverySeason(int season)
    {
        // The all-season test seed with the starting dish's appliances and menu-driven filters (what a real search passes).
        var repo = LoadRepo();
        Assert.True(OtFriendlyChecker.Matches(repo, new Seed("bbbg"), "normal", season, ownedCardIds: [PiesId]));
    }

    [Fact]
    public void RealRun_WithPiesMenu_TestIsOtFriendlyInChristmasButNotNormal()
    {
        var repo = LoadRepo();
        Assert.True(OtFriendlyChecker.Matches(repo, new Seed("test"), "normal", Christmas, ownedCardIds: [PiesId]));
        Assert.False(OtFriendlyChecker.Matches(repo, new Seed("test"), "normal", 0, ownedCardIds: [PiesId]));
    }

    [Fact]
    public void SeedGggg_UnderNormalSetting_IsNotOtFriendly()
    {
        // Research Desk is offered day 1 but NOT day 2 for this seed (checked directly against
        // ShopDaySimulator) - a genuine negative case, not just "some seed that happens to fail".
        var repo = LoadRepo();
        Assert.False(OtFriendlyChecker.Matches(repo, new Seed("gggg"), "normal"));
    }

    [Fact]
    public void Search_OtFriendlyWithoutSettingSlug_Throws()
    {
        var repo = LoadRepo();
        var setup = RunSetup.Resolve(repo, -133939790, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);
        var request = new SeedSearchRequest(
            repo.ResolveUnlockPackId("normal"), setup, new Dictionary<int, TargetMatcher>(), Tier: 0,
            Alphabet: "vqrj", Length: 1, TotalToCheck: 4,
            OtFriendly: true, SettingSlug: null);

        Assert.Throws<ArgumentException>(() => SeedSearcher.Search(
            repo, request, maxDegreeOfParallelism: 1, matchCap: 1,
            onMatch: (_, _) => { }, onProgress: _ => { }, cancellationToken: CancellationToken.None));
    }
}
