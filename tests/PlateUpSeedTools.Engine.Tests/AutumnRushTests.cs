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
}
