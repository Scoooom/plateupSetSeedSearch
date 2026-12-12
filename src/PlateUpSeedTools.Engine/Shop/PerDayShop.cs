using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;

namespace PlateUpSeedTools.Engine.Shop;

/// <summary>
/// A shop simulator whose card-driven state follows the cards owned on each night. Verified against a real run (GTL v1.14.25
/// SHOP_OWNED_CARDS): HandleNewShop waits for the night's card pick, so night N's shop already sees the card picked on night N, and there is no
/// shop on day 0. The kitchen is shared and caller-mutated (buy/toss) exactly like <see cref="ShopDaySimulator"/>; Bootstrapping-style
/// free starting letters are consumed by the first shop that sees the card.
/// </summary>
public sealed class PerDayShop
{
    private readonly GameDataRepository _repo;
    private readonly Seed _seed;
    private readonly KitchenApplianceState _kitchen;
    private readonly int _season;
    private readonly Func<int, IReadOnlyCollection<int>> _ownedByDay;
    private int _startingLettersApplied;
    // Dishes whose appliances are already in the kitchen (the starting kitchen was built for them). Null = unknown, taken from the first night.
    private HashSet<int>? _handledDishIds;

    /// <param name="startingDishIds">The dishes the starting kitchen was built for (StartingKitchenBuilder). A dish that shows up in a later night's
    /// owned set is a mid-run dish card: the game's HandleNewDish then adds the providers (and process appliances) it lacks to the kitchen, which
    /// changes later nights' offers (verified: GTL purchase sweep, 678 dish-card scenarios). Null = take whatever is owned on the first night as the starting set.</param>
    public PerDayShop(GameDataRepository repo, Seed seed, KitchenApplianceState kitchen, int season, Func<int, IReadOnlyCollection<int>> ownedByDay, IEnumerable<int>? startingDishIds = null)
    {
        _repo = repo;
        _seed = seed;
        _kitchen = kitchen;
        _season = season;
        _ownedByDay = ownedByDay;
        _handledDishIds = startingDishIds?.ToHashSet();
    }

    public ShopDayResult SimulateDay(int day)
    {
        var owned = _ownedByDay(day);
        ApplyMidRunDishes(owned);
        var cards = ShopCardState.FromOwnedCards(_repo.ShopMenu, owned);
        var menu = ShopMenuContext.FromCardState(_repo, cards);
        var newStartingLetters = Math.Max(0, cards.ExtraStartingBlueprints - _startingLettersApplied);
        _startingLettersApplied += newStartingLetters;
        return new ShopDaySimulator(
            _repo, _seed, _kitchen, cards.BonusStapleApplianceIds, _season, menu,
            cards.ExtraShopBlueprints, cards.UpgradedShopChances, cards.RandomiseShopPrices, newStartingLetters).SimulateDay(day, firstShopDay: newStartingLetters > 0);
    }

    // HandleNewDish for every dish card owned tonight that the kitchen was not built for.
    private void ApplyMidRunDishes(IReadOnlyCollection<int> owned)
    {
        var dishIds = owned.Where(id => _repo.TryGetDishShopData(id, out _)).ToList();
        if (_handledDishIds is null)
        {
            _handledDishIds = dishIds.ToHashSet();
            return;
        }

        foreach (var id in dishIds)
        {
            if (_handledDishIds.Add(id))
            {
                foreach (var applianceId in StartingKitchenBuilder.MidRunDishAdditions(_repo, _kitchen, id))
                {
                    _kitchen.PlaceAppliance(applianceId);
                }
            }
        }
    }
}
