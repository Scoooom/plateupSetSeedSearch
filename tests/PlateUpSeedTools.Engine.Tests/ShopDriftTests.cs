using System.Text.Json;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;
using PlateUpSeedTools.Engine.Shop;
using Xunit;

namespace PlateUpSeedTools.Engine.Tests;

/// <summary>
/// The shop drift check: replays every scenario of a GroundTruthLogger "Run shop drift check" file (converted by
/// tools/gtl-import/import_shop_drift.py into Fixtures/ShopDrift_*.json) through the engine and compares the offers slot by slot.
/// GTL's sim runs the game's OWN shop systems, so after a game update any difference here means the engine (or its data) has
/// drifted from the game. Scenario = seed x starting dish x season x days, with the engine's production kitchen/filters
/// (layout required appliances + dish appliances + Booking Desk, menu-driven filters) against GTL's derived full kitchen.
/// The player script is the sim's: after day 2 buy Research Desk if it was offered, after day 3 toss it if owned.
/// With no fixture present the test does nothing (so a fresh checkout still builds); regenerate the fixture from a drift run.
/// </summary>
public class ShopDriftTests
{
    private const int ResearchDeskId = 1139247360;

    private sealed class Fixture
    {
        public string? GtlVersion { get; init; }

        public List<Scenario> Scenarios { get; init; } = [];
    }

    private sealed class Scenario
    {
        public string Seed { get; init; } = "";

        public int ProfileId { get; init; }

        public string Dish { get; init; } = "";

        public int DishId { get; init; }

        public int Season { get; init; }

        public List<List<int>> Days { get; init; } = [];
    }

    [Fact]
    public void EngineMatchesGameShopSimForEveryDriftScenario()
    {
        var path = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures"), "ShopDrift_*.json").OrderBy(p => p).LastOrDefault();
        if (path is null)
        {
            return; // no fixture yet
        }

        var fixture = JsonSerializer.Deserialize<Fixture>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));

        var mismatches = new List<string>();
        var slotChecks = 0;
        foreach (var sc in fixture.Scenarios)
        {
            var seed = new Seed(sc.Seed);
            var profile = repo.ResolveLayoutProfile("normal", seed);
            var kitchen = new KitchenApplianceState(StartingKitchenBuilder.Build(repo, profile.RequiredApplianceIds, [sc.DishId]));
            var menu = ShopMenuContext.FromOwnedDishes(repo, [sc.DishId]);
            var sim = new ShopDaySimulator(repo, seed, kitchen, currentSeason: sc.Season, menu: menu);

            for (var day = 1; day <= sc.Days.Count; day++)
            {
                var expected = sc.Days[day - 1];
                // The game creates no letter for a slot with no eligible option, so only filled slots are compared.
                var actual = sim.SimulateDay(day).Slots.Where(s => s.ApplianceId is not null).Select(s => s.ApplianceId!.Value).ToList();
                slotChecks += expected.Count;
                if (!expected.SequenceEqual(actual))
                {
                    mismatches.Add($"{sc.Seed}/{sc.Dish}/season{sc.Season}/day{day}: sim [{string.Join(",", expected)}] engine [{string.Join(",", actual)}]");
                }

                // The sim's player script.
                if (day == 2 && expected.Contains(ResearchDeskId))
                {
                    kitchen.PlaceAppliance(ResearchDeskId);
                }
                else if (day == 3 && kitchen.IsPlaced(ResearchDeskId))
                {
                    kitchen.TossAppliance(ResearchDeskId);
                }
            }
        }

        Assert.True(
            mismatches.Count == 0,
            $"{mismatches.Count} scenario-day mismatches of {fixture.Scenarios.Count} scenarios (GTL v{fixture.GtlVersion}), {slotChecks} slots checked. First 15:\n"
            + string.Join("\n", mismatches.Take(15)));
    }
}
