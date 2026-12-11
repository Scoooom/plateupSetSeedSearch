using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;
using PlateUpSeedTools.Engine.Shop;
using Xunit;

namespace PlateUpSeedTools.Engine.Tests;

/// <summary>A card picked on night N changes night N's shop (verified against a real run) and nothing before it.</summary>
public class PerDayShopTests
{
    private const int PiesId = -133939790;
    private const int CoffeeTablesCardId = -1121427945; // ShopEffect.AddStaple = Coffee Table

    private static IReadOnlyList<int?> Offers(ShopDayResult r) => r.Slots.Select(s => s.ApplianceId).ToList();

    [Fact]
    public void ACardPickedOnNightThreeOnlyAffectsNightThreeOnwards()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var seed = new Seed("bbbg");
        var profile = repo.ResolveLayoutProfile("normal", seed);
        KitchenApplianceState NewKitchen() => new(StartingKitchenBuilder.Build(repo, profile.StartingOwnedApplianceIds, [PiesId]));

        var plain = new PerDayShop(repo, seed, NewKitchen(), 0, _ => [PiesId]);
        var midRun = new PerDayShop(repo, seed, NewKitchen(), 0, day => day >= 3 ? [PiesId, CoffeeTablesCardId] : [PiesId]);
        var fromStart = new PerDayShop(repo, seed, NewKitchen(), 0, _ => [PiesId, CoffeeTablesCardId]);

        foreach (var day in new[] { 1, 2 })
        {
            Assert.Equal(Offers(plain.SimulateDay(day)), Offers(midRun.SimulateDay(day)));
        }

        foreach (var day in new[] { 3, 4, 6 })
        {
            Assert.Equal(Offers(fromStart.SimulateDay(day)), Offers(midRun.SimulateDay(day)));
        }
    }
}
