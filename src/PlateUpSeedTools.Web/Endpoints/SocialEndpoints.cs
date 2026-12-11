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

        var (run, slug) = CurrentWeekly(repo, DateTime.UtcNow);
        var (layout, _) = await LayoutEndpoints.ResolveLayout(slug, run?.Seed ?? "cuddle", repo, cache);
        if (layout is null)
        {
            return Results.NotFound();
        }

        var png = SocialCardRenderer.Render(layout, env.WebRootPath, run?.SettingName);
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
}
