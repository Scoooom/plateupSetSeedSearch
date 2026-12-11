namespace PlateUpSeedTools.Engine.Shop;

/// <summary>
/// The game's shop seasons (KitchenData.Season) and the date windows that select them (Kitchen.Seasons.Dates), as dumped from a
/// real game by GroundTruthLogger's shop sim (SHOP_SIM_SEASON_DATES). CreateShopOptions includes appliances restricted to the
/// CURRENT season, chosen from the PLAYER's system date, so which appliances can be offered (and therefore which seeds are
/// "OT friendly" or reach an achievement) depends on the date: Normal 190 / Halloween 198 / Christmas 196 shop options.
/// </summary>
public static class ShopSeasons
{
    public const int Normal = 0;
    public const int Halloween = 1;
    public const int Christmas = 2;

    public sealed record Window(int Season, int StartMonth, int StartDay, int EndMonth, int EndDay);

    // Kitchen.Seasons.Dates: Halloween Oct 12 - Nov 17, Christmas Dec 10 - Dec 31 and Jan 1 - Jan 5.
    public static readonly IReadOnlyList<Window> Windows =
    [
        new Window(Halloween, 10, 12, 11, 17),
        new Window(Christmas, 12, 10, 12, 31),
        new Window(Christmas, 1, 1, 1, 5),
    ];

    public static readonly IReadOnlyList<(int Value, string Name)> All =
    [
        (Normal, "normal"),
        (Halloween, "halloween"),
        (Christmas, "christmas"),
    ];

    /// <summary>Same rule as Kitchen.Seasons.GetSeason(date): the first window containing the date, else Normal.</summary>
    public static int FromDate(DateTime date)
    {
        foreach (var w in Windows)
        {
            var year = date.Year;
            var start = new DateTime(year, w.StartMonth, w.StartDay).DayOfYear;
            var end = new DateTime(year, w.EndMonth, w.EndDay).DayOfYear;
            if (start <= date.DayOfYear && date.DayOfYear <= end)
            {
                return w.Season;
            }
        }

        return Normal;
    }

    public static string NameOf(int season) => All.FirstOrDefault(a => a.Value == season).Name ?? "normal";

    public static bool TryParse(string? name, out int season)
    {
        season = Normal;
        if (string.IsNullOrWhiteSpace(name))
        {
            return true; // unspecified = Normal (what every result computed before seasons existed used)
        }

        foreach (var (value, n) in All)
        {
            if (n.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                season = value;
                return true;
            }
        }

        return false;
    }
}
