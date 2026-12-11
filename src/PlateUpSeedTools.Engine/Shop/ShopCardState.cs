using PlateUpSeedTools.Engine.Data;

namespace PlateUpSeedTools.Engine.Shop;

/// <summary>
/// What a set of owned cards does to the shop, as far as the game's shop systems read it (verified by reading them, and by the
/// card scenarios of GTL's shop drift check - see ShopDriftTests):
///   - a Dish card is a CProgressionUnlock whose menu / ingredients / processes feed the menu-driven filters (DishIds);
///   - an UnlockCard's ThemeAddEffect sets the decoration theme FilterByTheme checks (ThemeFlags);
///   - an UnlockCard's ShopEffect.AddStaple creates a CShopStaple that TagStaples turns into BonusStaple (BonusStapleApplianceIds).
/// Not modeled (listed in ShopEffectData, ignored here): ExtraShopBlueprints / UpgradedShopChance / refresh / rebuy chances.
/// AlsoAddRecipes is NOT a shop input (HandleNewDish only uses it for recipe popups), so nothing is needed for it.
/// Appliance-sourced effects (owned appliances that apply a theme/staple) need the kitchen and are not handled here.
/// </summary>
public sealed record ShopCardState(IReadOnlyList<int> DishIds, IReadOnlySet<int> BonusStapleApplianceIds, int ThemeFlags)
{
    public static ShopCardState FromOwnedCards(ShopMenuData data, IEnumerable<int> ownedCardIds)
    {
        var owned = ownedCardIds.ToHashSet();
        var dishIds = data.Dishes.Where(d => owned.Contains(d.Id)).Select(d => d.Id).ToList();
        var themeFlags = data.ThemeSources.Where(t => t.Kind == "card" && owned.Contains(t.Id)).Aggregate(0, (flags, t) => flags | t.AddsTheme);
        var staples = data.ShopEffects.Where(e => e.Kind == "card" && e.AddStaple != 0 && owned.Contains(e.Id)).Select(e => e.AddStaple).ToHashSet();
        return new ShopCardState(dishIds, staples, themeFlags);
    }
}
