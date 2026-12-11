using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;
using PlateUpSeedTools.Engine.Shop;
using Xunit;

namespace PlateUpSeedTools.Engine.Tests;

/// <summary>
/// The permanent ALL-SEASON shop test: seed "bbbg", Alpine (= synthetic `normal`), Pies, PlateUp 1.6. It is OT-friendly
/// (Research Desk offered on days 1, 2 and 4 with a day-2 buy and a day-3 toss) in Normal, Halloween AND Christmas, so one
/// seed exercises the whole season-dependent shop pool (190 / 198 / 196 options).
///
/// Oracle: GroundTruthLogger's restaurant-free ShopSim (v1.14.18), which runs the game's own shop systems and was validated
/// slot-for-slot against a real PlateUp 1.6 run (seed "test", Christmas) - see ShopDaySimulator16GroundTruthTests - and whose
/// DERIVED start kitchen (layout decorator + dish appliances + the starting Booking Desk) reproduced that real run's offers in
/// all 3 seasons x 4 days. The kitchen below is the sim's derived kitchen for "bbbg" (SHOP_SIM_KITCHEN_IDS). Offers are by
/// appliance ID. NOT a real capture of "bbbg" - if the game updates, regenerate this from a fresh sim run.
/// </summary>
public class ShopDaySimulatorAllSeasonTests
{
    private const int ResearchDeskId = 1139247360;

    private static readonly int[] DerivedKitchen =
    {
        209074140, -1248669347, -1248669347, -1248669347, -1248669347, -1248669347, -1248669347, -1248669347,
        -266993023, 481495292, 1270423542, -571205127, -1291027873, -214921468, -923570273, -214921468, -923570273,
        -214921468, -214921468, -214921468, -214921468, -214921468, -214921468, -214921468, -923570273, -923570273,
        -214921468, -214921468, -214921468, -214921468, -214921468, -214921468, -214921468, -923570273, -214921468,
        -214921468, -923570273, -214921468, -923570273, -214921468, -923570273, -214921468, -214921468, -214921468,
        -214921468, -923570273, -214921468, -923570273, -214921468, -214921468, -214921468, -923570273, -214921468,
        -923570273, -923570273, -214921468, -923570273, -923570273, -372462424, -372462424, -372462424, -372462424,
        -372462424, -372462424, -372462424, -372462424, -372462424, -372462424, -372462424, -372462424, -372462424,
        -372462424, -372462424, -372462424, -372462424, -372462424, -372462424, -372462424, -372462424, -372462424,
        -372462424, -1265562836, -1265562836, -1265562836, -1265562836, -1265562836, -1265562836, -1265562836,
        -1265562836, -1265562836, -2046940874, -2046940874, -2046940874, -2046940874, -2046940874, -2046940874,
        -2046940874, -2046940874, -2046940874, -2046940874, -2046940874, -2046940874, -483535085, -2046940874,
        -2046940874, -2046940874, -2046940874, 2073091578, 925796718, -484165118, 380220741, -1068749602,
        -1248669347, 238041352
    };

    public static TheoryData<int, int[][]> Oracle => new()
    {
        {
            0, new[] // Normal
            {
                new[] { 209074140, 1083874952, -1248669347, 1139247360, 1738351766 },
                new[] { 1139247360, 862493270, 1083874952, -1248669347, -1610332021 },
                new[] { -1248669347, 1313469794, 209074140, 1083874952, 639111696 },
                new[] { -1248669347, 862493270, 1083874952, 1139247360, 639111696 },
            }
        },
        {
            1, new[] // Halloween
            {
                new[] { -1248669347, 209074140, 1083874952, 1139247360, -571205127 },
                new[] { 209074140, -1248669347, 1139247360, 862493270, -484165118 },
                new[] { -1248669347, 209074140, 1083874952, 1313469794, 1329097317 },
                new[] { 1139247360, 862493270, 1313469794, 209074140, 532998682 },
            }
        },
        {
            2, new[] // Christmas
            {
                new[] { 209074140, 1139247360, 1083874952, -1248669347, 1738351766 },
                new[] { -1248669347, 1139247360, 1313469794, 209074140, -484165118 },
                new[] { 862493270, 1083874952, 209074140, -1248669347, -571205127 },
                new[] { 209074140, 1139247360, 862493270, 1083874952, 1358522063 },
            }
        },
    };

    [Theory]
    [MemberData(nameof(Oracle))]
    public void MatchesShopSimUnderEachSeason(int season, int[][] expected)
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var kitchen = new KitchenApplianceState(DerivedKitchen);
        var sim = new ShopDaySimulator(repo, new Seed("bbbg"), kitchen, currentSeason: season);

        var actual = new List<int[]> { Offers(sim, 1), Offers(sim, 2) };
        Assert.Contains(ResearchDeskId, actual[1]); // OT-friendly in every season: offered day 2 -> bought
        kitchen.PlaceAppliance(ResearchDeskId);
        actual.Add(Offers(sim, 3));
        kitchen.TossAppliance(ResearchDeskId);
        actual.Add(Offers(sim, 4));

        for (var i = 0; i < expected.Length; i++)
        {
            Assert.True(
                expected[i].SequenceEqual(actual[i]),
                $"season {season} day {i + 1}: expected [{string.Join(",", expected[i])}] but got [{string.Join(",", actual[i])}]");
        }
    }

    private const int PiesId = -133939790;

    [Theory]
    [MemberData(nameof(Oracle))]
    public void ProductionKitchenAndMenuFiltersMatchShopSim(int season, int[][] expected)
    {
        // What a real search uses: layout required appliances + the starting dish's appliances + the Booking Desk (no decor), with
        // the course / process-or-ingredient / theme filters driven by the dish's menu data (data/settings/shop/dishes.json).
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var seed = new Seed("bbbg");
        var profile = repo.ResolveLayoutProfile("normal", seed);
        var kitchen = new KitchenApplianceState(StartingKitchenBuilder.Build(repo, profile.RequiredApplianceIds, [PiesId]));
        var menu = ShopMenuContext.FromOwnedDishes(repo, [PiesId]);
        var sim = new ShopDaySimulator(repo, seed, kitchen, currentSeason: season, menu: menu);

        var actual = new List<int[]> { Offers(sim, 1), Offers(sim, 2) };
        kitchen.PlaceAppliance(ResearchDeskId);
        actual.Add(Offers(sim, 3));
        kitchen.TossAppliance(ResearchDeskId);
        actual.Add(Offers(sim, 4));

        for (var i = 0; i < expected.Length; i++)
        {
            Assert.True(
                expected[i].SequenceEqual(actual[i]),
                $"season {season} day {i + 1}: expected [{string.Join(",", expected[i])}] but got [{string.Join(",", actual[i])}]");
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void IsOtFriendlyInEverySeason(int season)
    {
        // OtFriendlyChecker uses the layout's required appliances only (no decor/dish), which is enough for Research Desk.
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        Assert.True(OtFriendlyChecker.Matches(repo, new Seed("bbbg"), "normal", season));
    }

    private static int[] Offers(ShopDaySimulator sim, int day) =>
        sim.SimulateDay(day).Slots.Select(s => s.ApplianceId ?? 0).ToArray();
}
