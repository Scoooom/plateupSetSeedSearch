using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Shop;
using Xunit;

namespace PlateUpSeedTools.Engine.Tests;

/// <summary>What owned cards do to the shop inputs (see ShopCardState). Uses a hand-built ShopMenuData, so it does not depend on a GTL dump.</summary>
public class ShopCardStateTests
{
    private static ShopMenuData Data() => new()
    {
        Dishes = [new DishShopData { Id = 10 }, new DishShopData { Id = 11 }],
        ThemeSources =
        [
            new ThemeSourceData { Kind = "card", Id = 20, AddsTheme = 2 },
            new ThemeSourceData { Kind = "card", Id = 21, AddsTheme = 8 },
            new ThemeSourceData { Kind = "appliance", Id = 22, AddsTheme = 4 },
        ],
        ShopEffects =
        [
            new ShopEffectData { Kind = "card", Id = 30, AddStaple = 900 },
            new ShopEffectData { Kind = "card", Id = 31, ExtraShopBlueprints = 1 },
            new ShopEffectData { Kind = "card", Id = 34, RandomiseShopPrices = true, ExtraStartingBlueprints = 2 },
            new ShopEffectData { Kind = "card", Id = 33, ExtraShopBlueprints = 2, UpgradedShopChance = 0.25 },
            new ShopEffectData { Kind = "appliance", Id = 32, AddStaple = 901 },
        ],
    };

    [Fact]
    public void OwnedCardsResolveToDishesThemesAndStaples()
    {
        var state = ShopCardState.FromOwnedCards(Data(), [10, 20, 21, 30, 999]);

        Assert.Equal([10], state.DishIds);
        Assert.Equal(2 | 8, state.ThemeFlags);
        Assert.Equal([900], state.BonusStapleApplianceIds);
    }

    [Fact]
    public void UnownedAndApplianceSourcedEffectsAreIgnored()
    {
        // 22 (appliance theme), 32 (appliance staple) need the kitchen; 31 has no staple; 11/20/30 are not owned.
        var state = ShopCardState.FromOwnedCards(Data(), [22, 31, 32]);

        Assert.Empty(state.DishIds);
        Assert.Equal(0, state.ThemeFlags);
        Assert.Empty(state.BonusStapleApplianceIds);
    }

    [Fact]
    public void ExtraBlueprintsAddUpAndUpgradedChancesAreCollected()
    {
        var state = ShopCardState.FromOwnedCards(Data(), [31, 33]);

        Assert.Equal(3, state.ExtraShopBlueprints);
        Assert.Equal([0.25f], state.UpgradedShopChances);
    }

    [Fact]
    public void RandomPricesAndStartingBlueprintsAreCollected()
    {
        var state = ShopCardState.FromOwnedCards(Data(), [34]);

        Assert.True(state.RandomiseShopPrices);
        Assert.Equal(2, state.ExtraStartingBlueprints);
        Assert.False(ShopCardState.FromOwnedCards(Data(), [31]).RandomiseShopPrices);
    }

    [Fact]
    public void ExtraBlueprintsGrowTheNormalShopAndTheDecorationDay()
    {
        // CRemovesShopBlueprint{Count=-n}: n more slots on a normal day (staples unchanged), n more Decoration slots on day%5.
        var normal = ShopDifficultyHelpers.GetSlotRequests(2, availableStapleTaggedOptionCount: 10, removedShopCount: -3);
        Assert.Equal(8, normal.Count);
        Assert.Equal(ShopDifficultyHelpers.StapleCount(2), normal.Count(t => t == ShoppingTags.Basic));

        var decor = ShopDifficultyHelpers.GetSlotRequests(5, 10, -3);
        Assert.Equal(11, decor.Count(t => t == ShoppingTags.Decoration));
    }

    [Fact]
    public void BonusStapleCardChangesWhichOptionsTakeStapleSlots()
    {
        // End to end through the evaluator: marking an otherwise non-staple appliance as a bonus staple makes it take a staple slot.
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var kitchen = new KitchenApplianceState([]);
        var plain = ShopOptionEvaluator.BuildDailyOptions(repo, kitchen);
        var candidate = plain.First(o => o.Staple == ShopStapleType.NonStaple && !o.IsRemoved);

        var withStaple = ShopOptionEvaluator.BuildDailyOptions(repo, kitchen, new HashSet<int> { candidate.ApplianceId });

        Assert.Equal(ShopStapleType.BonusStaple, withStaple.First(o => o.ApplianceId == candidate.ApplianceId).Staple);
    }
}
