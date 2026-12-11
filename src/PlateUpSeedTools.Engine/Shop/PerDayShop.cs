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

    public PerDayShop(GameDataRepository repo, Seed seed, KitchenApplianceState kitchen, int season, Func<int, IReadOnlyCollection<int>> ownedByDay)
    {
        _repo = repo;
        _seed = seed;
        _kitchen = kitchen;
        _season = season;
        _ownedByDay = ownedByDay;
    }

    public ShopDayResult SimulateDay(int day)
    {
        var cards = ShopCardState.FromOwnedCards(_repo.ShopMenu, _ownedByDay(day));
        var menu = ShopMenuContext.FromCardState(_repo, cards);
        var newStartingLetters = Math.Max(0, cards.ExtraStartingBlueprints - _startingLettersApplied);
        _startingLettersApplied += newStartingLetters;
        return new ShopDaySimulator(
            _repo, _seed, _kitchen, cards.BonusStapleApplianceIds, _season, menu,
            cards.ExtraShopBlueprints, cards.UpgradedShopChances, cards.RandomiseShopPrices, newStartingLetters).SimulateDay(day, firstShopDay: newStartingLetters > 0);
    }
}
