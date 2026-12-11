using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;
using PlateUpSeedTools.Engine.Shop;
using Xunit;

namespace PlateUpSeedTools.Engine.Tests;

/// <summary>
/// Pins Engine.Shop.ShopDaySimulator against a REAL PlateUp 1.6 run: seed "test" (typed TEST; the game lowercases),
/// Alpine (= synthetic `normal`), starting dish Pies, "Seeds affect everything" ON. Player actions: decline Research
/// Desk day 1, buy + place it from the day-2 shop, toss it after the day-3 shop. Captured with GroundTruthLogger
/// (Player.log SHOP_OPTIONS / OWNED_APPLIANCES) and independently reproduced slot-for-slot by GTL's restaurant-free
/// ShopSim (v1.14.14), which runs the game's own shop systems - so this is the 1.6 oracle for the engine.
///
/// The 1.6 starting kitchen is NOT just the layout's RequiredAppliances (Oven, Starter Plates, dish providers,
/// furniture, decor...), so the test feeds the real captured DAY_START kitchen (105 CAppliance entities).
/// The captured offers are listed by appliance ID (names differ under the user's Cuter Names mod).
/// </summary>
public class ShopDaySimulator16GroundTruthTests
{
    private const int ResearchDeskId = 1139247360;

    // OWNED_APPLIANCES day=1 trigger=DAY_START, seed "test".
    private static readonly int[] CapturedKitchen =
    {
        -1248669347, -1248669347, -1248669347, -1248669347, -1248669347, -1248669347, -1248669347, -1291027873,
        -571205127, -214921468, -214921468, -214921468, -923570273, -214921468, -214921468, -923570273, -923570273,
        -214921468, -214921468, -923570273, -214921468, -214921468, -214921468, -923570273, -214921468, -923570273,
        -214921468, -214921468, -214921468, -214921468, -214921468, -214921468, -214921468, -923570273, -214921468,
        -214921468, -214921468, -214921468, -214921468, -214921468, -214921468, -214921468, -923570273, -923570273,
        -214921468, -372462424, -372462424, -372462424, -372462424, -372462424, -372462424, -372462424, -372462424,
        -372462424, -372462424, -372462424, -372462424, -372462424, -372462424, -372462424, -372462424, -372462424,
        -372462424, -372462424, -372462424, -372462424, -1265562836, -1265562836, -1265562836, -1265562836,
        -1265562836, -1265562836, -1265562836, -1265562836, -1265562836, -2046940874, -2046940874, -2046940874,
        -2046940874, -2046940874, -2046940874, -2046940874, -2046940874, -2046940874, -2046940874, -2046940874,
        -2046940874, -2046940874, -2046940874, -2046940874, -2046940874, -483535085, 209074140, -266993023,
        481495292, 2073091578, -1068749602, 925796718, 380220741, -484165118, -1979922052, -1979922052, -1979922052,
        -1979922052, 238041352
    };

    private static readonly int[][] RealOffers =
    {
        // day 1: Stove, Dining Table, Counter, Research Desk, Flour
        new[] { 862493270, 209074140, -1248669347, 1139247360, 925796718 },
        // day 2: Stove, Research Desk, Counter, Plates, Kitchen Floor Protector
        new[] { 862493270, 1139247360, -1248669347, 1313469794, 1765889988 },
        // day 3 (Research Desk owned): Sink, Plates, Stove, Counter, Clipboard Stand
        new[] { 1083874952, 1313469794, 862493270, -1248669347, -2070005162 },
        // day 4 (Research Desk tossed): Counter, Research Desk, Dining Table, Sink, Portioner
        new[] { -1248669347, 1139247360, 209074140, 1083874952, -1462602185 },
    };

    [Fact]
    public void MatchesRealCapturedShopSequence()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var kitchen = new KitchenApplianceState(CapturedKitchen);
        // The captured run was on 2026-12-10, so the game's Seasons.GetSeason() was Christmas (2): CreateShopOptions
        // adds the 6 Christmas-restricted appliances (190 -> 196 options). The shop pool is date-dependent.
        var sim = new ShopDaySimulator(repo, new Seed("test"), kitchen, currentSeason: 2);

        var actual = new List<int[]>();
        actual.Add(Offers(sim, 1));
        actual.Add(Offers(sim, 2));
        kitchen.PlaceAppliance(ResearchDeskId); // bought + placed from the day-2 shop
        actual.Add(Offers(sim, 3));
        kitchen.TossAppliance(ResearchDeskId); // tossed after the day-3 shop
        actual.Add(Offers(sim, 4));

        for (var i = 0; i < RealOffers.Length; i++)
        {
            Assert.True(
                RealOffers[i].SequenceEqual(actual[i]),
                $"day {i + 1}: expected [{string.Join(",", RealOffers[i])}] but got [{string.Join(",", actual[i])}]");
        }
    }

    // GTL ShopSim (v1.14.15) output for the same seed/dish/kitchen under each season, via its Seasons.GetSeason() override.
    // Christmas is validated slot-for-slot against the real run above, so the sim is trusted as the oracle for the others
    // (these are NOT real captures). Script: buy Research Desk after day 2 ONLY if it was offered, toss after day 3 only if owned.
    // In Normal and Halloween Research Desk is not offered on day 2, so nothing is bought or tossed.
    public static TheoryData<int, int[][]> SeasonOracle => new()
    {
        {
            0, new[] // Normal: 190 options
            {
                new[] { 1139247360, 862493270, 1313469794, -1248669347, 1286554202 },
                new[] { 862493270, 209074140, -1248669347, 1083874952, 532998682 },
                new[] { 1083874952, -1248669347, 1313469794, 1139247360, -770041014 },
                new[] { 1083874952, -1248669347, 209074140, 1313469794, 230848637 },
            }
        },
        {
            1, new[] // Halloween: 198 options
            {
                new[] { 209074140, 1313469794, -1248669347, 1083874952, 639111696 },
                new[] { 1083874952, 862493270, 1313469794, 209074140, -571205127 },
                new[] { 1139247360, 209074140, 1083874952, -1248669347, 446555792 },
                new[] { 862493270, -1248669347, 1083874952, 209074140, 221442949 },
            }
        },
        { 2, RealOffers }, // Christmas: 196 options (the real run)
    };

    [Theory]
    [MemberData(nameof(SeasonOracle))]
    public void MatchesShopSimUnderEachSeason(int season, int[][] expected)
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var kitchen = new KitchenApplianceState(CapturedKitchen);
        var sim = new ShopDaySimulator(repo, new Seed("test"), kitchen, currentSeason: season);

        var actual = new List<int[]> { Offers(sim, 1), Offers(sim, 2) };
        if (actual[1].Contains(ResearchDeskId))
        {
            kitchen.PlaceAppliance(ResearchDeskId);
        }

        actual.Add(Offers(sim, 3));
        if (kitchen.IsPlaced(ResearchDeskId))
        {
            kitchen.TossAppliance(ResearchDeskId);
        }

        actual.Add(Offers(sim, 4));

        for (var i = 0; i < expected.Length; i++)
        {
            Assert.True(
                expected[i].SequenceEqual(actual[i]),
                $"season {season} day {i + 1}: expected [{string.Join(",", expected[i])}] but got [{string.Join(",", actual[i])}]");
        }
    }

    [Fact]
    public void ProductionKitchenAndMenuFiltersMatchTheRealRun()
    {
        // Same real run, but with the kitchen/filters a real search uses (no captured kitchen): layout required appliances +
        // Pies' appliances + the Booking Desk, and the menu-driven course / process-or-ingredient / theme filters.
        const int piesId = -133939790;
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var seed = new Seed("test");
        var profile = repo.ResolveLayoutProfile("normal", seed);
        var kitchen = new KitchenApplianceState(StartingKitchenBuilder.Build(repo, profile.RequiredApplianceIds, [piesId]));
        var sim = new ShopDaySimulator(repo, seed, kitchen, currentSeason: 2, menu: ShopMenuContext.FromOwnedDishes(repo, [piesId]));

        var actual = new List<int[]> { Offers(sim, 1), Offers(sim, 2) };
        kitchen.PlaceAppliance(ResearchDeskId);
        actual.Add(Offers(sim, 3));
        kitchen.TossAppliance(ResearchDeskId);
        actual.Add(Offers(sim, 4));

        for (var i = 0; i < RealOffers.Length; i++)
        {
            Assert.True(
                RealOffers[i].SequenceEqual(actual[i]),
                $"day {i + 1}: expected [{string.Join(",", RealOffers[i])}] but got [{string.Join(",", actual[i])}]");
        }
    }

    [Fact]
    public void MenuFiltersActuallyRemoveOptions()
    {
        // Guards against the three menu filters silently being no-ops: with Pies' menu, strictly more options are removed.
        const int piesId = -133939790;
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var kitchen = new KitchenApplianceState(StartingKitchenBuilder.Build(repo, [], [piesId]));
        var without = ShopOptionEvaluator.BuildDailyOptions(repo, kitchen, currentSeason: 2).Count(o => o.IsRemoved);
        var with = ShopOptionEvaluator.BuildDailyOptions(repo, kitchen, currentSeason: 2, menu: ShopMenuContext.FromOwnedDishes(repo, [piesId])).Count(o => o.IsRemoved);
        Assert.True(with > without, $"expected menu filters to remove more options (without menu {without}, with menu {with})");
    }

    private static int[] Offers(ShopDaySimulator sim, int day) =>
        sim.SimulateDay(day).Slots.Select(s => s.ApplianceId ?? 0).ToArray();
}
