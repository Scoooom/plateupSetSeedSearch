using PlateUpSeedTools.Engine.Data;

namespace PlateUpSeedTools.Engine.Shop;

/// <summary>
/// What a set of owned cards does to the shop, as far as the game's shop systems read it (verified by reading them, and by the
/// card scenarios of GTL's shop drift check - see ShopDriftTests):
///   - a Dish card is a CProgressionUnlock whose menu / ingredients / processes feed the menu-driven filters (DishIds);
///   - an UnlockCard's ThemeAddEffect sets the decoration theme FilterByTheme checks (ThemeFlags);
///   - an UnlockCard's ShopEffect.AddStaple creates a CShopStaple that TagStaples turns into BonusStaple (BonusStapleApplianceIds);
///   - ShopEffect.ExtraShopBlueprints = n becomes CRemovesShopBlueprint{Count=-n}: CreateShopRequests then asks for n more slots on a
///     normal day (staple count unchanged) and n more Decoration slots on a day%5 day (ExtraShopBlueprints);
///   - ShopEffect.UpgradedShopChance adds a CUpgradedShopChance that HandleNewShop folds into the base chance, one card at a time:
///     chance += (1 - chance) * card chance (UpgradedShopChances).
///   - ShopEffect.RandomiseShopPrices (Supplier Error) makes HandleNewShop draw a price for every letter it creates (RandomPrice: up to 5
///     Random.value draws) from the SAME RNG stream as the picks, so it changes WHICH appliances later slots get (RandomiseShopPrices);
///   - ShopEffect.ExtraStartingBlueprints = n (Bootstrapping) creates n free CNewShop letters (default non-staple tags) that are consumed, ahead
///     of that night's own slots, by the first shop after the card is owned (ExtraStartingBlueprints; the simulator applies them on day 1 - for a
///     card owned from the start of a run the real game could consume them on a day-0 shop instead, which is unverified).
/// Deliberately not modeled (they never change WHICH appliances are offered): ShopCostDecrease, BlueprintDeskAddition, BlueprintRefreshChance /
/// BlueprintRebuyableChance (applied when a letter is bought). The dump has no appliance-sourced shop or theme effects at all (only cards), so
/// there is nothing to model for owned appliances. AlsoAddRecipes is NOT a shop input (HandleNewDish only uses it for recipe popups).
/// </summary>
public sealed record ShopCardState(
    IReadOnlyList<int> DishIds, IReadOnlySet<int> BonusStapleApplianceIds, int ThemeFlags,
    int ExtraShopBlueprints = 0, IReadOnlyList<float>? UpgradedShopChances = null,
    bool RandomiseShopPrices = false, int ExtraStartingBlueprints = 0)
{
    public static ShopCardState FromOwnedCards(ShopMenuData data, IEnumerable<int> ownedCardIds)
    {
        var owned = ownedCardIds.ToHashSet();
        var dishIds = data.Dishes.Where(d => owned.Contains(d.Id)).Select(d => d.Id).ToList();
        var themeFlags = data.ThemeSources.Where(t => t.Kind == "card" && owned.Contains(t.Id)).Aggregate(0, (flags, t) => flags | t.AddsTheme);
        var staples = data.ShopEffects.Where(e => e.Kind == "card" && e.AddStaple != 0 && owned.Contains(e.Id)).Select(e => e.AddStaple).ToHashSet();
        var shopEffects = data.ShopEffects.Where(e => e.Kind == "card" && owned.Contains(e.Id)).ToList();
        var extraBlueprints = shopEffects.Sum(e => e.ExtraShopBlueprints);
        var upgradedChances = shopEffects.Where(e => e.UpgradedShopChance > 0).Select(e => (float)e.UpgradedShopChance).ToList();
        return new ShopCardState(
            dishIds, staples, themeFlags, extraBlueprints, upgradedChances,
            shopEffects.Any(e => e.RandomiseShopPrices), shopEffects.Sum(e => e.ExtraStartingBlueprints));
    }
}
