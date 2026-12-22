using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;
using PlateUpSeedTools.Engine.Shop;
using PlateUpSeedTools.Infrastructure.Cache;
using PlateUpSeedTools.Web.Contracts;
using PlateUpSeedTools.Web.Rendering;

namespace PlateUpSeedTools.Web.Endpoints;

/// <summary>
/// Link-preview (Discord / Twitter / etc.) support for the home page: <c>/og/home.png</c> is a generated 1200x630 card showing a real
/// layout of the weekly seeded run, and <c>/</c> serves index.html with that image's URL stamped with today's date so unfurlers that
/// cache images by URL (Discord does, for a long time) pick up each day's new card.
/// </summary>
public static class SocialEndpoints
{
    private const string PublicOrigin = "https://pu.scooom.com";
    private const string ImagePath = "/og/home.png";

    private static readonly object CardLock = new();
    private static (string Day, byte[] Png)? _card;

    public static void MapSocialEndpoints(this WebApplication app)
    {
        app.MapGet(ImagePath, GetHomeCard);
        app.MapGet("/api/seeded-runs/speedrun", (GameDataRepository repo) =>
        {
            var sr = CurrentSpeedrun(repo, DateTime.UtcNow);
            return sr is null
                ? Results.NotFound()
                : Results.Ok(new
                {
                    sr.Run.Seed,
                    Setting = sr.SettingName,
                    Slug = sr.Slug,
                    Dish = sr.Dish?.Name,
                    DishSlug = sr.Dish?.Slug,
                    sr.Run.Week,
                    Preview = sr.Dish is { } d ? $"/preview/{sr.Slug}/{sr.Run.Seed}/{d.Slug}/0" : $"/preview/{sr.Slug}/{sr.Run.Seed}",
                });
        });
        app.MapGet("/api/seeded-runs/weekly", (GameDataRepository repo) =>
        {
            var (run, slug) = CurrentWeekly(repo, DateTime.UtcNow);
            return run is null
                ? Results.NotFound()
                : Results.Ok(new { run.Seed, Setting = run.SettingName, Slug = slug, run.Season, run.SeasonalOverride, run.Source, Preview = $"/preview/{slug}/{run.Seed}" });
        });

        // The static-file middleware would otherwise answer "/" with the untouched index.html (Program.cs does not use UseDefaultFiles).
        app.MapGet("/", (IWebHostEnvironment env) =>
        {
            var html = File.ReadAllText(Path.Combine(env.WebRootPath, "index.html"));
            html = html.Replace($"{PublicOrigin}{ImagePath}", $"{PublicOrigin}{ImagePath}?d={DateTime.UtcNow:yyyyMMdd}");
            return Results.Content(html, "text/html");
        });
    }

    private static async Task<IResult> GetHomeCard(GameDataRepository repo, ICacheStore<LayoutResponse> cache, IWebHostEnvironment env)
    {
        var today = DateTime.UtcNow.ToString("yyyyMMdd");
        lock (CardLock)
        {
            if (_card is { } existing && existing.Day == today)
            {
                return CardResult(existing.Png);
            }
        }

        // The card shows the game's weekly SPEEDRUN (seed, setting, dish), drawn with that dish's starting kitchen at heat 0.
        var speedrun = CurrentSpeedrun(repo, DateTime.UtcNow);
        byte[] png;
        if (speedrun is { } sr)
        {
            var (layout, _) = await LayoutEndpoints.ResolveLayout(sr.Slug, sr.Run.Seed, repo, cache, sr.Dish is { } d ? new LayoutEndpoints.DishSelection(d.Slug, 0) : null);
            if (layout is null)
            {
                return Results.NotFound();
            }

            png = SocialCardRenderer.Render(layout, env.WebRootPath, sr.SettingName + (sr.Dish is { } dd ? $" \u00b7 {dd.Name}" : ""), "This week\u2019s speedrun");
        }
        else
        {
            var (run, slug) = CurrentWeekly(repo, DateTime.UtcNow);
            var (layout, _) = await LayoutEndpoints.ResolveLayout(slug, run?.Seed ?? "cuddle", repo, cache);
            if (layout is null)
            {
                return Results.NotFound();
            }

            png = SocialCardRenderer.Render(layout, env.WebRootPath, run?.SettingName);
        }

        lock (CardLock)
        {
            _card = (today, png);
        }

        return CardResult(png);
    }

    private static IResult CardResult(byte[] png) =>
        Results.File(png, "image/png", lastModified: null, entityTag: null, enableRangeProcessing: false);

    /// <summary>
    /// The game's REAL weekly seeded run for the current UTC date (Engine.Seeding.SeededRuns, verified against GTL's dump): its seed and
    /// setting, mapped onto this site's settings by forced-layout id (any setting without one is "normal"). Falls back to a fixed seed
    /// only if the seeded-run data is missing.
    /// </summary>
    internal static (WeeklyRun? Run, string Slug) CurrentWeekly(GameDataRepository repo, DateTime utcNow)
    {
        var run = WeeklyRunResolver.Resolve(repo.SeededRunData, utcNow, ShopSeasons.FromDate(utcNow));
        if (run is null)
        {
            return (null, "normal");
        }

        var slug = run.ForceLayoutId != 0
            ? repo.ListSettings().FirstOrDefault(s => repo.GetSetting(s.Slug).ForceLayoutId == run.ForceLayoutId)?.Slug ?? "normal"
            : "normal";
        return (run, slug);
    }

    internal sealed record CurrentSpeedrunInfo(SpeedrunRun Run, string Slug, string SettingName, PreviewDish? Dish);

    /// <summary>
    /// The game's weekly speedrun (Engine.Seeding.SeededRuns.Speedrun, verified against GTL's dump): seed, setting and dish. Ice Cream/Sundaes
    /// uses the Scoops option. Heat is assumed 0 (not captured).
    /// </summary>
    internal static CurrentSpeedrunInfo? CurrentSpeedrun(GameDataRepository repo, DateTime utcNow)
    {
        var data = repo.SeededRunData;
        var run = SeededRuns.Speedrun(data, SeededRuns.SpeedrunWeek(utcNow));
        if (run is null)
        {
            return null;
        }

        var setting = data.Settings.FirstOrDefault(s => s.Id == run.SettingId);
        var slug = setting is { ForceLayoutId: not 0 }
            ? repo.ListSettings().FirstOrDefault(s => repo.GetSetting(s.Slug).ForceLayoutId == setting.ForceLayoutId)?.Slug ?? "normal"
            : "normal";
        var dishes = PreviewDishCatalog.Build(repo).Where(d => d.DishId == run.DishId).ToList();
        var dish = dishes.FirstOrDefault(d => d.Slug.EndsWith("-scoops")) ?? dishes.FirstOrDefault();
        return new CurrentSpeedrunInfo(run, slug, setting?.Name ?? "Normal", dish);
    }
}
