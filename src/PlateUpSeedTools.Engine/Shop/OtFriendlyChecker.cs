using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;

namespace PlateUpSeedTools.Engine.Shop;

/// <summary>
/// One hardcoded strategy check for the web/CLI search's "OT Friendly" filter: does this seed's shop
/// offer Research Desk on day 1, again on day 2, and again on day 4 (decline day 1 -&gt; buy+place
/// day 2 -&gt; toss day 3 in between) - ground-truth-confirmed against seed "vqrj", see
/// ShopDaySimulatorGroundTruthTests. Deliberately not generalized to other appliances/day patterns -
/// this is a single named strategy, not a general search tool (see project plan).
/// </summary>
public static class OtFriendlyChecker
{
    public const int ResearchDeskId = 1139247360;

    public static bool Matches(GameDataRepository repo, Seed seed, string settingSlug, int currentSeason = 0, IReadOnlyCollection<int>? ownedCardIds = null)
    {
        var profile = repo.ResolveLayoutProfile(settingSlug, seed);
        // With the run's owned cards (dishes, theme cards, bonus-staple cards): the starting kitchen includes the dish's appliances + the Booking Desk and the
        // menu-driven shop filters apply. Without them (null) it is the older layout-required-only model.
        var cards = ownedCardIds is null ? null : ShopCardState.FromOwnedCards(repo.ShopMenu, ownedCardIds);
        var kitchen = new KitchenApplianceState(cards is null
            ? profile.RequiredApplianceIds
            : StartingKitchenBuilder.Build(repo, profile.RequiredApplianceIds, cards.DishIds));
        var menu = cards is null ? null : ShopMenuContext.FromCardState(repo, cards);
        var sim = new ShopDaySimulator(repo, seed, kitchen, cards?.BonusStapleApplianceIds, currentSeason, menu, cards?.ExtraShopBlueprints ?? 0, cards?.UpgradedShopChances, cards?.RandomiseShopPrices ?? false, cards?.ExtraStartingBlueprints ?? 0);

        if (!OffersResearchDesk(sim, 1))
        {
            return false;
        }

        if (!OffersResearchDesk(sim, 2))
        {
            return false;
        }

        kitchen.PlaceAppliance(ResearchDeskId);
        kitchen.TossAppliance(ResearchDeskId);

        return OffersResearchDesk(sim, 4);
    }

    private static bool OffersResearchDesk(ShopDaySimulator sim, int day) =>
        sim.SimulateDay(day).Slots.Any(s => s.ApplianceId == ResearchDeskId);
}
