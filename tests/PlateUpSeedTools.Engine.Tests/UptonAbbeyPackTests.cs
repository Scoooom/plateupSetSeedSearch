using PlateUpSeedTools.Engine.Cards;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;
using Xunit;

namespace PlateUpSeedTools.Engine.Tests;

/// <summary>
/// Rule-level tests for Upton Abbey's card pack (PlateUp 1.6), decoded from the asset blobs - NOT
/// ground-truth-captured yet (no real Upton run has been logged), so these pin the decoded RULES
/// (which pack fires on which day, what FilterByDish lets through), not specific seeds' offers.
/// </summary>
public class UptonAbbeyPackTests
{
    private const int PiesId = -133939790;
    private const int RefinedId = 378288802;
    private const int UptonPackId = 2029293964;
    private const int Day5PackId = 506141964;
    private const int SidesPackId = 26875866;
    private const int MainsPackId = -48268678;

    private static GameDataRepository Repo() => new(Path.Combine(AppContext.BaseDirectory, "data", "settings"));

    [Fact]
    public void SettingResolvesItsOwnPackAndStartingCard()
    {
        var repo = Repo();
        Assert.Equal(UptonPackId, repo.ResolveUnlockPackId("upton-abbey"));
        Assert.Equal(-1863298880, repo.GetSetting("upton-abbey").StartingUnlockId);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("vqrj")]
    [InlineData("bdghjmqr")]
    [InlineData("upton")]
    public void EachDayOffersFromTheExpectedSubPackAndDishTypes(string seed)
    {
        var repo = Repo();
        var startingUnlock = repo.GetSetting("upton-abbey").StartingUnlockId;
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: startingUnlock);
        var sim = new CardDrawSimulator(repo, new Seed(seed), UptonPackId, setup);

        var offersSeen = 0;
        for (var day = 0; day <= 14; day++)
        {
            var r = sim.SimulateDay(day, o => o.Unlock1Id);

            if (day == 5)
            {
                Assert.Equal(RefinedId, r.Unlock1Id);
                Assert.Null(r.Unlock2Id);
                Assert.Equal(Day5PackId, r.SourcePackId);
                continue;
            }

            if (r.Unlock1Id is null)
            {
                continue;
            }

            offersSeen++;
            // Odd days -> Sides pack, even days (>0) -> Mains pack; both groupChoice 1/1 => dishes only.
            var expectedPack = day % 2 == 1 ? SidesPackId : MainsPackId;
            Assert.Equal(expectedPack, r.SourcePackId);
            int[] allowed = day % 2 == 1 ? [2, 3, 4, 5] : [1, 0];
            foreach (var id in new[] { r.Unlock1Id, r.Unlock2Id }.OfType<int>())
            {
                var card = repo.GetUnlock(id);
                Assert.Equal("Dish", card.Kind);
                Assert.Contains(card.DishType!.Value, allowed);
            }
        }

        Assert.True(offersSeen > 0, "expected at least one Mains/Sides offer over 14 days");
    }
}
