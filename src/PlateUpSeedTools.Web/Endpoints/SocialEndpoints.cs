using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;
using PlateUpSeedTools.Infrastructure.Cache;
using PlateUpSeedTools.Web.Contracts;
using PlateUpSeedTools.Web.Rendering;

namespace PlateUpSeedTools.Web.Endpoints;

/// <summary>
/// Link-preview (Discord / Twitter / etc.) support for the home page: <c>/og/home.png</c> is a generated 1200x630 card showing a real
/// layout of the "seed of the day", and <c>/</c> serves index.html with that image's URL stamped with today's date so unfurlers that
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

        var layout = await PickSeedOfTheDay(repo, cache, DateTime.UtcNow);
        if (layout is null)
        {
            return Results.NotFound();
        }

        var png = SocialCardRenderer.Render(layout, env.WebRootPath);
        lock (CardLock)
        {
            _card = (today, png);
        }

        return CardResult(png);
    }

    private static IResult CardResult(byte[] png) =>
        Results.File(png, "image/png", lastModified: null, entityTag: null, enableRangeProcessing: false);

    /// <summary>
    /// A deterministic setting + seed per UTC day (so every server instance and every request that day agrees), drawn from the
    /// game's own friendly seed alphabet. Tries a few candidates in case one fails to lay out, then falls back to a fixed seed.
    /// </summary>
    internal static async Task<LayoutResponse?> PickSeedOfTheDay(GameDataRepository repo, ICacheStore<LayoutResponse> cache, DateTime utcNow)
    {
        var settings = repo.ListSettings().OrderBy(s => s.Slug, StringComparer.Ordinal).ToList();
        var dayNumber = (int)(utcNow.Date - DateTime.UnixEpoch).TotalDays;
        var rng = new System.Random(unchecked(dayNumber * 7919 + 17));

        for (var attempt = 0; attempt < 6; attempt++)
        {
            var setting = settings[rng.Next(settings.Count)];
            var seed = new string(Enumerable.Range(0, Seed.MaxLength).Select(_ => Seed.FriendlyCharacters[rng.Next(Seed.FriendlyCharacters.Length)]).ToArray());
            try
            {
                var (layout, _) = await LayoutEndpoints.ResolveLayout(setting.Slug, seed, repo, cache);
                if (layout is not null)
                {
                    return layout;
                }
            }
            catch (Exception)
            {
                // A seed that can't be laid out - try the next candidate.
            }
        }

        return (await LayoutEndpoints.ResolveLayout("normal", "cuddle", repo, cache)).Layout;
    }
}
