using System.Globalization;

namespace PlateUpSeedTools.Engine.Seeding;

/// <summary>One RestaurantSetting as the seeded-run logic sees it (GTL "Run seeded-run dump": id, FixedRunSeason, ForceLayout id or 0).</summary>
public sealed record SeededRunSetting(int Id, int FixedRunSeason, int ForceLayoutId, string Name);

/// <summary>
/// Port of the game's daily/weekly seeded runs (Kitchen.CreateSeededRuns): they depend on the UTC date only, no server.
///   weekly seed = Seed.Generate(year*100 + weekOfYear) (CalendarWeekRule.FirstDay, weeks start Monday); daily = year*1000 + dayOfYear;
///   normal season: the setting is FixedRunSetting.Random() under FixedSeedContext(seed, 1238979);
///   Halloween/Christmas: CreateSeasonalOverride shuffles the RestaurantSetting list (GameData order) under FixedSeedContext(seed, 1285382) and
///   takes the first whose FixedRunSeason matches (its forced layout; the seed stays Seed.Generate(source)).
/// Verified against GTL's seeded-run dump (see SeededRunTests).
/// </summary>
public static class SeededRuns
{
    private const int NormalSettingCategory = 1238979;
    private const int SeasonalOverrideCategory = 1285382;

    public static int WeeklySource(DateTime utc)
    {
        var cal = new GregorianCalendar();
        return cal.GetYear(utc) * 100 + cal.GetWeekOfYear(utc, CalendarWeekRule.FirstDay, DayOfWeek.Monday);
    }

    public static int DailySource(DateTime utc)
    {
        var cal = new GregorianCalendar();
        return cal.GetYear(utc) * 1000 + cal.GetDayOfYear(utc);
    }

    private const int SpeedrunCategory = 8853129;

    /// <summary>First leaderboard week starts here (SpeedrunHelpers.CurrentLeaderboardYearAndWeek: year 0, weeks since 2025-01-06 UTC).</summary>
    public static readonly DateTime SpeedrunEpoch = new(2025, 1, 6, 0, 0, 0, DateTimeKind.Utc);

    public static int SpeedrunWeek(DateTime utc) => (int)Math.Floor((utc - SpeedrunEpoch).TotalDays / 7);

    /// <summary>
    /// The game's weekly SPEEDRUN (CreateStatsRoom.CreateSpeedrunBoard): seed = Seed.Generate(year*200 + week) with year 0; the setting is
    /// FixedRunSetting.Random() under FixedSeedContext(seed, 8853129) subcontext 0 and the dish a random speedrun dish under subcontext 1.
    /// </summary>
    public static SpeedrunRun? Speedrun(SeededRunData data, int week)
    {
        if (data.FixedRunSettings.Count == 0 || data.SpeedrunDishIds.Count == 0)
        {
            return null;
        }

        var seed = GenerateSeed(week);
        var ctx = new FixedSeedContext(seed, SpeedrunCategory);
        var settingId = data.FixedRunSettings[ctx.UseSubcontext(0).CreateRandom().Range(0, data.FixedRunSettings.Count)];
        var dishId = data.SpeedrunDishIds[ctx.UseSubcontext(1).CreateRandom().Range(0, data.SpeedrunDishIds.Count)];
        return new SpeedrunRun(week, seed.Value, settingId, dishId);
    }

    /// <summary>Seed.Generate(int): re-seed, then 8 draws from the friendly alphabet.</summary>
    public static Seed GenerateSeed(int source)
    {
        var rng = new Random.UnityRandom(source);
        var chars = new char[Seed.MaxLength];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = Seed.FriendlyCharacters[rng.Range(0, Seed.FriendlyCharacters.Length)];
        }

        return new Seed(new string(chars));
    }

    /// <summary>The setting a normal-season weekly/daily run uses: one of AssetReference.FixedRunSetting, drawn from the run's seed.</summary>
    public static int NormalSettingId(Seed seed, IReadOnlyList<int> fixedRunSettingIds) =>
        fixedRunSettingIds[new FixedSeedContext(seed, NormalSettingCategory).CreateRandom().Range(0, fixedRunSettingIds.Count)];

    /// <summary>
    /// The seasonal override's setting, or null when no setting with a forced layout matches the season (the original then falls through to
    /// the normal pick; a non-forced season setting would also draw layout-profile shuffles, which is not modeled).
    /// </summary>
    public static SeededRunSetting? SeasonalSetting(Seed seed, int season, IReadOnlyList<SeededRunSetting> settingsInGameOrder)
    {
        var rng = new FixedSeedContext(seed, SeasonalOverrideCategory).CreateRandom();
        // RandomExtensions.Shuffle = OrderBy(Random.value): one key per element, drawn in list order (explicitly - see ConveyorDecorator's note).
        var shuffled = settingsInGameOrder.Select(s => (Setting: s, Key: rng.Value)).OrderBy(k => k.Key).Select(k => k.Setting);
        foreach (var setting in shuffled)
        {
            if (setting.FixedRunSeason == season && setting.ForceLayoutId != 0)
            {
                return setting;
            }
        }

        return null;
    }
}

/// <summary>data/settings/seeded-runs.json.</summary>
public sealed class SeededRunData
{
    public List<SeededRunSetting> Settings { get; init; } = [];

    public List<int> FixedRunSettings { get; init; } = [];

    /// <summary>Dishes with IsSpeedrunDish, in GameData order (GTL "Run weekly speedrun dump").</summary>
    public List<int> SpeedrunDishIds { get; init; } = [];
}

/// <summary>One weekly seeded run: the seed, the game setting (id + name) and its forced layout id (0 = the shared pool).</summary>
public sealed record WeeklyRun(int Source, string Seed, int SettingId, string SettingName, int ForceLayoutId, int Season, bool SeasonalOverride);

public static class WeeklyRunResolver
{
    /// <summary>The game's weekly seeded run for a UTC time: seasonal override during the Halloween/Christmas windows, else the normal pick.</summary>
    public static WeeklyRun? Resolve(SeededRunData data, DateTime utc, int season)
    {
        if (data.Settings.Count == 0 || data.FixedRunSettings.Count == 0)
        {
            return null;
        }

        var source = SeededRuns.WeeklySource(utc);
        var seed = SeededRuns.GenerateSeed(source);
        if (season != 0 && SeededRuns.SeasonalSetting(seed, season, data.Settings) is { } seasonal)
        {
            return new WeeklyRun(source, seed.Value, seasonal.Id, seasonal.Name, seasonal.ForceLayoutId, season, true);
        }

        var id = SeededRuns.NormalSettingId(seed, data.FixedRunSettings);
        var setting = data.Settings.FirstOrDefault(s => s.Id == id);
        return new WeeklyRun(source, seed.Value, id, setting?.Name ?? "Normal", setting?.ForceLayoutId ?? 0, 0, false);
    }
}

/// <summary>One weekly speedrun: leaderboard week, seed, setting id, dish id.</summary>
public sealed record SpeedrunRun(int Week, string Seed, int SettingId, int DishId);
