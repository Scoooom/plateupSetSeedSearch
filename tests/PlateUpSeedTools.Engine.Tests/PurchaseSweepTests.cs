using System.Text.Json;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;
using PlateUpSeedTools.Engine.Shop;
using Xunit;

namespace PlateUpSeedTools.Engine.Tests;

/// <summary>
/// The shop purchase sweep (TODO 6b + 6a): replays every scenario of a GroundTruthLogger "Run shop purchase sweep" file (converted by
/// tools/gtl-import/import_purchase_sweep.py into Fixtures/PurchaseSweep_*.json) through the engine. GTL ran the game's own shop systems for
/// 10 nights while a buy policy bought/tossed between nights (so the kitchen kept changing), and in card scenarios picked a dish card on
/// night 3 through the game's own HandleNewDish + HandleNewIngredients. The engine must offer the same appliances every night.
/// </summary>
public class PurchaseSweepTests
{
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

        public string Policy { get; init; } = "";

        public int? CardId { get; init; }

        public string CardName { get; init; } = "";

        public int CardDay { get; init; }

        public List<Day> Days { get; init; } = [];

        public Delta? Delta { get; init; }
    }

    private sealed class Day
    {
        public int DayNumber { get; init; }

        public List<int> Offers { get; init; } = [];

        public List<ActionEntry> Actions { get; init; } = [];
    }

    private sealed class ActionEntry
    {
        public string Action { get; init; } = "";

        public int Id { get; init; }
    }

    private sealed class Delta
    {
        public List<int> Created { get; init; } = [];

        public List<int> ApplianceParcels { get; init; } = [];

        public List<int> IngredientParcels { get; init; } = [];

        public List<int> PlacedAs { get; init; } = [];
    }

    private static Fixture? LoadFixture()
    {
        var path = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures"), "PurchaseSweep_*.json").OrderBy(p => p).LastOrDefault();
        if (path is null)
        {
            return null;
        }

        // The converter writes "day" for each day entry; map it onto DayNumber.
        var json = File.ReadAllText(path).Replace("\"day\":", "\"dayNumber\":").Replace("\"dayNumber\": ", "\"dayNumber\":");
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        return JsonSerializer.Deserialize<Fixture>(json, options);
    }

    private const int ParcelId = -1936421857;

    // GTL v1.14.27 did not pin the season (the log header says "Normal" but the sim followed the player's date, 11 December = Christmas).
    private const int GameSeason = 2;

    /// <summary>Replays one scenario; returns the mismatch descriptions (empty = engine matched the game every night).</summary>
    private static List<string> ReplayScenario(GameDataRepository repo, Scenario sc, Func<Scenario, IEnumerable<int>>? cheatDelta = null)
    {
        var mismatches = new List<string>();
        var seed = new Seed(sc.Seed);
        var slug = repo.ListSettings().FirstOrDefault(x => repo.GetSetting(x.Slug).ForceLayoutId == sc.ProfileId)?.Slug ?? "normal";
        var profile = repo.ResolveLayoutProfile(slug, seed);
        var kitchen = new KitchenApplianceState(StartingKitchenBuilder.Build(repo, profile.StartingOwnedApplianceIds, [sc.DishId]));
        var cardPicked = false;
        var shop = new PerDayShop(repo, seed, kitchen, season: GameSeason, day =>
            sc.CardId is int card && day >= sc.CardDay ? [sc.DishId, card] : [sc.DishId], cheatDelta is null ? [sc.DishId] : [sc.DishId, .. (sc.CardId is int c ? new[] { c } : [])]);

        foreach (var day in sc.Days)
        {
            if (sc.CardId is not null && day.DayNumber == sc.CardDay && !cardPicked)
            {
                cardPicked = true;
                foreach (var id in cheatDelta?.Invoke(sc) ?? [])
                {
                    kitchen.PlaceAppliance(id);
                }
            }

            var actual = shop.SimulateDay(day.DayNumber).Slots.Where(s => s.ApplianceId is not null).Select(s => s.ApplianceId!.Value).ToList();
            if (!day.Offers.SequenceEqual(actual))
            {
                mismatches.Add($"{sc.Seed}/{sc.Dish}/{sc.Policy}{(sc.CardId is null ? "" : "+" + sc.CardName)}/day{day.DayNumber}: game [{string.Join(",", day.Offers)}] engine [{string.Join(",", actual)}]");
            }

            foreach (var a in day.Actions)
            {
                if (a.Action == "buy")
                {
                    kitchen.PlaceAppliance(a.Id);
                }
                else if (kitchen.IsPlaced(a.Id))
                {
                    kitchen.TossAppliance(a.Id);
                }
            }
        }

        return mismatches;
    }

    [Fact]
    public void EngineMatchesGameForEveryBuyPolicyScenarioWithoutCards()
    {
        var fixture = LoadFixture();
        if (fixture is null)
        {
            return;
        }

        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var mismatches = fixture.Scenarios.Where(s => s.CardId is null).SelectMany(s => ReplayScenario(repo, s)).ToList();
        Assert.True(mismatches.Count == 0, $"{mismatches.Count} night(s) differ (GTL v{fixture.GtlVersion}). First 12:\n" + string.Join("\n", mismatches.Take(12)));
    }

    /// <summary>A dish card picked on night 3 changes the kitchen (HandleNewDish) and so later nights' offers: 678 scenarios, one per non-base dish.</summary>
    [Fact]
    public void EngineMatchesGameForEveryMidRunDishCardScenario()
    {
        var fixture = LoadFixture();
        if (fixture is null)
        {
            return;
        }

        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var cards = fixture.Scenarios.Where(s => s.CardId is not null).ToList();
        Assert.NotEmpty(cards);
        var mismatches = cards.SelectMany(s => ReplayScenario(repo, s)).ToList();
        Assert.True(mismatches.Count == 0, $"{mismatches.Count} night(s) differ across {cards.Count} scenarios (GTL v{fixture.GtlVersion}). First 12:\n" + string.Join("\n", mismatches.Take(12)));
    }

    /// <summary>Guards the claim behind MidRunDishAdditions: without the kitchen additions a real share of the card scenarios would differ.</summary>
    [Fact]
    public void WithoutTheKitchenAdditionsManyCardScenariosWouldDiffer()
    {
        var fixture = LoadFixture();
        if (fixture is null)
        {
            return;
        }

        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var cards = fixture.Scenarios.Where(s => s.CardId is not null).ToList();
        // Cheat mode with an empty delta = the old behaviour (the card's dish counts for the menu, the kitchen is left alone).
        var differing = cards.Count(s => ReplayScenario(repo, s, _ => []).Count > 0);
        Assert.True(differing > 100, $"only {differing} of {cards.Count} scenarios differ without the additions");
    }
}
