using System.Text.RegularExpressions;
using PlateUpSeedTools.Engine.Data;

namespace PlateUpSeedTools.Web.Endpoints;

/// <summary>One starting dish the previewer can show. <see cref="Sub"/> is the option card the engine applies (0 = none, 1/2 = the dish's option cards).</summary>
public sealed record PreviewDish(string Slug, string Name, int DishId, int Sub);

/// <summary>
/// The starting dishes /preview/{setting}/{seed}/{dish}/{heat} accepts: every base dish the starting-kitchen sweep has a recipe for, minus the
/// sub-option cards themselves (the sweep lists "Spaghetti II: Extra Starch" etc. as dishes of their own). A dish with option cards gets one entry per
/// option when the options really change the kitchen (Sundaes: sundaes-scoops, sundaes-homemade); when they don't (Spaghetti) it is a single plain entry.
/// </summary>
public static partial class PreviewDishCatalog
{
    public const int MaxHeat = 15;

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonAlnum();

    public static string Slugify(string name) => NonAlnum().Replace(name.ToLowerInvariant(), "-").Trim('-');

    public static IReadOnlyList<PreviewDish> Build(GameDataRepository repo)
    {
        var withRecipes = repo.StartingKitchenDishIds;
        var optionCardIds = repo.AllUnlocksOrderedById
            .Where(u => u.HasSubOptions)
            .SelectMany(u => new[] { u.OptionCard1Id, u.OptionCard2Id })
            .Where(id => id is not null)
            .Select(id => id!.Value)
            .ToHashSet();

        var result = new List<PreviewDish>();
        foreach (var u in repo.AllUnlocksOrderedById.Where(u => u.IsBaseDish && u.IsUnlockable && withRecipes.Contains(u.Id) && !optionCardIds.Contains(u.Id)))
        {
            if (!(u.HasSubOptions && u.OptionCard1Id is { } a && u.OptionCard2Id is { } b))
            {
                result.Add(new PreviewDish(Slugify(u.Name), u.Name, u.Id, 0));
            }
            else if (!repo.StartingKitchenOptionsDiffer(u.Id))
            {
                result.Add(new PreviewDish(Slugify(u.Name), u.Name, u.Id, 1));
            }
            else
            {
                var sub = 1;
                foreach (var optionId in new[] { a, b })
                {
                    // "Sundaes II: Homemade" -> "Homemade"
                    var optionName = repo.GetUnlock(optionId).Name;
                    var label = optionName.Contains(": ") ? optionName[(optionName.IndexOf(": ", StringComparison.Ordinal) + 2)..] : optionName;
                    result.Add(new PreviewDish($"{Slugify(u.Name)}-{Slugify(label)}", $"{u.Name} ({label})", u.Id, sub++));
                }
            }
        }

        return result.OrderBy(d => d.Name, StringComparer.Ordinal).ToList();
    }
}
