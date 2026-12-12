using PlateUpSeedTools.Engine.Data;

namespace PlateUpSeedTools.Engine.Shop;

/// <summary>
/// The appliances a new run starts with, as far as the shop cares (it reads ownership only): the layout's required
/// appliances, the starting dish's appliances (HandleNewDish: each minimum ingredient's DedicatedProvider and each required
/// process's enabling appliance x count - de-duplicated by appliance like the game's hashSet6), and the Booking Desk the game
/// provides at the start of a run when the player's level is >= 1 (ProvideStartingEnvelopes; assumed true).
///
/// Decorator furniture/decor (chairs, tables, outdoor scenery) is not included: it never affected the shop in the validated
/// scenarios (a derived kitchen WITH decor reproduced the real offers; this reduced one is checked against the same oracle).
/// </summary>
public static class StartingKitchenBuilder
{
    public const int BookingDeskId = 238041352;

    public static List<int> Build(GameDataRepository repo, IEnumerable<int> layoutRequiredApplianceIds, IEnumerable<int> ownedDishIds)
    {
        var kitchen = new List<int>(layoutRequiredApplianceIds);
        var placedDishAppliances = new HashSet<int>();

        foreach (var dishId in ownedDishIds)
        {
            if (!repo.TryGetDishShopData(dishId, out var dish))
            {
                continue;
            }

            foreach (var providerId in dish.DedicatedProviderIds)
            {
                if (placedDishAppliances.Add(providerId))
                {
                    kitchen.Add(providerId);
                }
            }

            foreach (var process in dish.ProcessAppliances)
            {
                if (placedDishAppliances.Add(process.ApplianceId))
                {
                    for (var i = 0; i < process.Count; i++)
                    {
                        kitchen.Add(process.ApplianceId);
                    }
                }
            }
        }

        kitchen.Add(BookingDeskId);
        return kitchen;
    }

    /// <summary>
    /// What the game's HandleNewDish + HandleNewIngredients add to the kitchen when a dish card is picked mid-run: the dish's dedicated ingredient
    /// providers and its process appliances, minus what the kitchen already has (the real systems check the items/processes currently provided; the
    /// dish's own provider/appliance IDs stand in for them here). The default (non-dedicated) ingredient providers it also creates never change
    /// the shop's offers and are not modeled. Ground truth: GTL purchase sweep, every non-base dish picked on night 3.
    /// </summary>
    public static List<int> MidRunDishAdditions(GameDataRepository repo, KitchenApplianceState kitchen, int dishId)
    {
        var additions = new List<int>();
        if (!repo.TryGetDishShopData(dishId, out var dish))
        {
            return additions;
        }

        foreach (var providerId in dish.DedicatedProviderIds.Distinct())
        {
            if (!kitchen.IsPlaced(providerId))
            {
                additions.Add(providerId);
            }
        }

        foreach (var process in dish.ProcessAppliances)
        {
            if (!kitchen.IsPlaced(process.ApplianceId) && !additions.Contains(process.ApplianceId))
            {
                for (var i = 0; i < process.Count; i++)
                {
                    additions.Add(process.ApplianceId);
                }
            }
        }

        return additions;
    }
}
