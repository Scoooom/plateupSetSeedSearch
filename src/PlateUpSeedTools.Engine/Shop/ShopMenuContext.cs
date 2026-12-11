using PlateUpSeedTools.Engine.Data;

namespace PlateUpSeedTools.Engine.Shop;

/// <summary>
/// The menu-derived state the shop's filters read, built the way the game builds it from the owned dishes:
///   FilterByRequiredCourse.BuildCache  - for each menu item of an owned dish: RequiresPlates |= (Main phase && the dish's
///                                        main needs plates); if the dish RequiresCleaning its menu phase joins CurrentPhases.
///   FilterByRequiredProcessOrIngredient.BuildProcessCache - for each owned dish: Clean if it requires cleaning, each required
///                                        process (a pseudo-process maps to the real one), plus (for dishes with menu items) the
///                                        raw required-process IDs.
///   FilterByRequiredProcessOrIngredient.BuildIngredientCache - each owned dish's minimum + beneficial ingredients.
///   FilterByTheme                      - the decoration-theme flags currently active.
/// Not modeled: dishes added by AlsoAddRecipes keep their own menu items in the real game; only the owned dishes' own menus are used.
/// </summary>
public sealed class ShopMenuContext
{
    private const int MainPhase = 1; // KitchenData.MenuPhase.Main

    public IReadOnlySet<int> CurrentPhases { get; }

    public bool RequiresPlates { get; }

    public IReadOnlySet<int> RequiredProcessIds { get; }

    public IReadOnlySet<int> RequiredIngredientIds { get; }

    /// <summary>KitchenData.DecorationType flags active (a theme-restricted appliance needs all of its flags present).</summary>
    public int ThemeFlags { get; }

    private ShopMenuContext(
        IReadOnlySet<int> phases, bool requiresPlates, IReadOnlySet<int> processes, IReadOnlySet<int> ingredients, int themeFlags)
    {
        CurrentPhases = phases;
        RequiresPlates = requiresPlates;
        RequiredProcessIds = processes;
        RequiredIngredientIds = ingredients;
        ThemeFlags = themeFlags;
    }

    /// <summary>The menu context for a set of owned cards: its dishes plus the decoration themes its theme cards add.</summary>
    public static ShopMenuContext FromCardState(GameDataRepository repo, ShopCardState cards) =>
        FromOwnedDishes(repo, cards.DishIds, cards.ThemeFlags);

    public static ShopMenuContext FromOwnedDishes(GameDataRepository repo, IEnumerable<int> ownedDishIds, int themeFlags = 0)
    {
        var phases = new HashSet<int>();
        var processes = new HashSet<int>();
        var ingredients = new HashSet<int>();
        var requiresPlates = false;

        foreach (var id in ownedDishIds)
        {
            if (!repo.TryGetDishShopData(id, out var dish))
            {
                continue;
            }

            foreach (var item in dish.Menu)
            {
                requiresPlates |= item.Phase == MainPhase && !dish.IsMainThatDoesNotNeedPlates;
                if (dish.RequiresCleaning)
                {
                    phases.Add(item.Phase);
                }
            }

            ingredients.UnionWith(dish.MinimumIngredientIds);
            ingredients.UnionWith(dish.BeneficialIngredientIds);

            if (dish.RequiresCleaning)
            {
                processes.Add(repo.ShopMenu.CleanProcessId);
            }

            foreach (var process in dish.RequiredProcesses)
            {
                processes.Add(process.PseudoFor == 0 ? process.Id : process.PseudoFor);
                if (dish.Menu.Count > 0)
                {
                    processes.Add(process.Id);
                }
            }
        }

        return new ShopMenuContext(phases, requiresPlates, processes, ingredients, themeFlags);
    }
}
