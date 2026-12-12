using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;

namespace PlateUpSeedTools.Engine.Shop;

/// <summary>
/// Generic "does the shop ever offer each of these appliances by day N" reachability check -
/// backs the Search page's achievement presets (e.g. Safety Last needs Sharp Knife + Trainers
/// obtainable; Charcoal Factory needs Danger Hob + Gas Override). Deliberately independent of any
/// buy/toss sequence (unlike <see cref="OtFriendlyChecker"/>, which encodes one specific
/// multi-day strategy): an achievement preset only needs each enabling appliance to be
/// *obtainable* at some point in the run, since appliances are kept once bought, so every day is
/// simulated against the same starting KitchenApplianceState (the layout's required appliances)
/// with nothing purchased in between. This only tells you the appliances are reachable - it can't
/// verify the in-game achievement action itself (e.g. holding a knife while wearing trainers),
/// since that's player behavior, not seed state.
///
/// Days start at 1, not 0 - day 0's shop isn't ground-truth-verified on this branch (see
/// ShopDaySimulatorGroundTruthTests), matching OtFriendlyChecker's own day range.
/// </summary>
public static class ShopApplianceReachabilityChecker
{
    public static bool AllReachableByDay(
        GameDataRepository repo, Seed seed, string settingSlug, IReadOnlyCollection<int> requiredApplianceIds, int maxDay, int currentSeason = 0, IReadOnlyCollection<int>? ownedCardIds = null, Func<int, IReadOnlyCollection<int>>? ownedCardsByDay = null)
    {
        var profile = repo.ResolveLayoutProfile(settingSlug, seed);
        // ownedCardIds = what the run starts with (decides the starting kitchen); ownedCardsByDay (optional) = the cards owned on each night, which
        // also drives each night's shop (see PerDayShop). Without it every night uses ownedCardIds.
        var cards = ownedCardIds is null ? null : ShopCardState.FromOwnedCards(repo.ShopMenu, ownedCardIds);
        var kitchen = new KitchenApplianceState(cards is null
            ? profile.StartingOwnedApplianceIds
            : StartingKitchenBuilder.Build(repo, profile.StartingOwnedApplianceIds, cards.DishIds));
        var menu = cards is null ? null : ShopMenuContext.FromCardState(repo, cards);
        var perDay = ownedCardsByDay is not null ? new PerDayShop(repo, seed, kitchen, currentSeason, ownedCardsByDay, cards?.DishIds) : null;
        var plain = perDay is null
            ? new ShopDaySimulator(repo, seed, kitchen, cards?.BonusStapleApplianceIds, currentSeason, menu, cards?.ExtraShopBlueprints ?? 0, cards?.UpgradedShopChances, cards?.RandomiseShopPrices ?? false, cards?.ExtraStartingBlueprints ?? 0)
            : null;
        Func<int, ShopDayResult> simulate = day => perDay is not null ? perDay.SimulateDay(day) : plain!.SimulateDay(day);

        var remaining = new HashSet<int>(requiredApplianceIds);
        for (var day = 1; day <= maxDay && remaining.Count > 0; day++)
        {
            var offeredThisDay = simulate(day).Slots;
            remaining.RemoveWhere(id => offeredThisDay.Any(s => s.ApplianceId == id));
        }

        return remaining.Count == 0;
    }
}
