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

        /// <summary>Scenarios that also own extra cards (GTL v1.14.22+ DRIFT_CARDS lines); absent in older fixtures.</summary>
        public List<Scenario> CardScenarios { get; init; } = [];

        /// <summary>Every forced-layout setting and all shared-pool layouts (GTL v1.14.25+ DRIFT_SET lines).</summary>
        public List<Scenario> SettingScenarios { get; init; } = [];
    }

    private sealed class Scenario
    {
        public string Seed { get; init; } = "";

        public int ProfileId { get; init; }

        public string Dish { get; init; } = "";

        public int DishId { get; init; }

        public int Season { get; init; }

        public string Setting { get; init; } = "";

        public List<int> Cards { get; init; } = [];

        public List<List<int>> Days { get; init; } = [];
    }

    private static Fixture? LoadFixture()
    {
        var path = Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Fixtures"), "ShopDrift_*.json").OrderBy(p => p).LastOrDefault();
        return path is null ? null : JsonSerializer.Deserialize<Fixture>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    [Fact]
    public void EngineMatchesGameShopSimForEveryDriftScenario()
    {
        var fixture = LoadFixture();
        if (fixture is null)
        {
            return; // no fixture yet
        }

        Replay(fixture.Scenarios, fixture.GtlVersion, withCards: false);
    }

    /// <summary>
    /// The card scenarios: the starting dish's kitchen (the sim does not extend the kitchen with a card's own providers/appliances) but
    /// the menu/theme/staple state of the starting dish PLUS the extra owned cards, via <see cref="ShopCardState"/>.
    /// </summary>
    [Fact]
    public void EngineMatchesGameShopSimForEveryCardScenario()
    {
        var fixture = LoadFixture();
        if (fixture is null || fixture.CardScenarios.Count == 0)
        {
            return; // fixture predates the card scenarios (GTL < 1.14.22)
        }

        Replay(fixture.CardScenarios, fixture.GtlVersion, withCards: true);
    }

    /// <summary>
    /// Settings with their own forced layout and ALL five shared-pool layouts, against the game's sim. The engine's slug is chosen from the
    /// scenario's layout profile (a setting whose ForceLayoutId matches, else the shared-pool "normal").
    /// </summary>
    [Fact]
    public void EngineMatchesGameShopSimForEverySettingAndPoolLayout()
    {
        var fixture = LoadFixture();
        if (fixture is null || fixture.SettingScenarios.Count == 0)
        {
            return; // fixture predates GTL 1.14.25
        }

        Replay(fixture.SettingScenarios, fixture.GtlVersion, withCards: false);
    }

    private static void Replay(List<Scenario> scenarios, string? gtlVersion, bool withCards)
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));

        var mismatches = new List<string>();
        var slotChecks = 0;
        foreach (var sc in scenarios)
        {
            var seed = new Seed(sc.Seed);
            var slug = repo.ListSettings().FirstOrDefault(x => repo.GetSetting(x.Slug).ForceLayoutId == sc.ProfileId)?.Slug ?? "normal";
            var profile = repo.ResolveLayoutProfile(slug, seed);
            var kitchen = new KitchenApplianceState(StartingKitchenBuilder.Build(repo, profile.StartingOwnedApplianceIds, [sc.DishId]));
            ShopMenuContext menu;
            IReadOnlySet<int>? staples = null;
            var extraBlueprints = 0;
            IReadOnlyList<float>? upgradedChances = null;
            var randomPrices = false;
            var extraStarting = 0;
            if (withCards)
            {
                var cards = ShopCardState.FromOwnedCards(repo.ShopMenu, [sc.DishId, .. sc.Cards]);
                menu = ShopMenuContext.FromCardState(repo, cards);
                staples = cards.BonusStapleApplianceIds;
                extraBlueprints = cards.ExtraShopBlueprints;
                upgradedChances = cards.UpgradedShopChances;
                randomPrices = cards.RandomiseShopPrices;
                extraStarting = cards.ExtraStartingBlueprints;
            }
            else
            {
                menu = ShopMenuContext.FromOwnedDishes(repo, [sc.DishId]);
            }

            var sim = new ShopDaySimulator(repo, seed, kitchen, staples, sc.Season, menu, extraBlueprints, upgradedChances, randomPrices, extraStarting);
            var label = withCards ? $"{sc.Seed}/{sc.Dish}+cards[{string.Join(",", sc.Cards)}]" : $"{slug}/{sc.Seed}/{sc.Dish}/season{sc.Season}";

            for (var day = 1; day <= sc.Days.Count; day++)
            {
                var expected = sc.Days[day - 1];
                // The game creates no letter for a slot with no eligible option, so only filled slots are compared.
                var actual = sim.SimulateDay(day).Slots.Where(s => s.ApplianceId is not null).Select(s => s.ApplianceId!.Value).ToList();
                slotChecks += expected.Count;
                if (!expected.SequenceEqual(actual))
                {
                    mismatches.Add($"{label}/day{day}: sim [{string.Join(",", expected)}] engine [{string.Join(",", actual)}]");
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
            $"{mismatches.Count} scenario-day mismatches of {scenarios.Count} scenarios (GTL v{gtlVersion}), {slotChecks} slots checked. First 15:\n"
            + string.Join("\n", mismatches.Take(15)));
    }
}
