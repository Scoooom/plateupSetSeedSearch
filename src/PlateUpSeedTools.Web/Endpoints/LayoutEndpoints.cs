using System.Text.Json;
using System.Text.RegularExpressions;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Layouts;
using PlateUpSeedTools.Engine.Layouts.Decorators;
using PlateUpSeedTools.Engine.Seeding;
using PlateUpSeedTools.Infrastructure.Cache;
using PlateUpSeedTools.Web.Contracts;
using PlateUpSeedTools.Web.Rendering;
using SkiaSharp;

namespace PlateUpSeedTools.Web.Endpoints;

public static partial class LayoutEndpoints
{
    // Kitchen.Seed's constructor (DecompiledSource/GameData/Kitchen/Seed.cs) accepts ANY string,
    // only truncating to 8 chars - Seed.FriendlyCharacters (bdghjmqrtvwxy346789) is just the
    // alphabet the game uses to auto-*generate* a seed for display, not an input restriction, and
    // Seed.Characters (a-z1-9) is declared but never actually referenced/enforced anywhere in the
    // decompiled source either. Real seeds people type/share can be any alphanumeric string up to
    // 8 characters. We still reject non-alphanumeric input here (not a game rule - just avoids
    // control characters/whitespace/URL-unsafe input reaching the cache key and hash function).
    [GeneratedRegex("^[a-zA-Z0-9]{1,8}$")]
    private static partial Regex ValidSeedPattern();

    // A player's saved color-customization panel (wwwroot/js/app.js) sends its overrides as this
    // shape on the .png request only - never on the bare hotlink/og:image routes, so shared links
    // and Discord embeds always render the shipped default palette regardless of who's viewing.
    [GeneratedRegex("^#[0-9a-fA-F]{6}$")]
    private static partial Regex HexColorPattern();

    // OG_META is the marker comment GetPreviewHtml injects <meta property="og:..."> tags at - see
    // wwwroot/preview.html's <head>.
    private const string OgMetaMarker = "<!-- OG_META -->";

    // Cookie mirroring the player's saved color overrides (same JSON shape as the `colors` query
    // param). Written client-side by wwwroot/js/shared.js so every page that shows a .png
    // (explorer, search, preview) renders with the player's colors, not just requests that carry
    // `?colors=` explicitly. The query param still wins when both are present.
    private const string ColorsCookieName = "plateup_colors";

    public static void MapLayoutEndpoints(this WebApplication app)
    {
        app.MapGet("/api/settings", (GameDataRepository repo) => repo.ListSettings());

        app.MapGet("/api/layout/{setting}/{seed}", GetLayout);
        app.MapGet("/api/layout/{setting}/{seed}/{dish}/{heat:int}", GetLayoutWithDish);
        app.MapGet("/api/preview/dishes", (GameDataRepository repo) => PreviewDishCatalog.Build(repo));
        app.MapPost("/api/layout", (LayoutRequest request, GameDataRepository repo, ICacheStore<LayoutResponse> cache) =>
            GetLayout(request.Setting, request.Seed, repo, cache));

        // Shareable image (see Rendering/LayoutImageRenderer) - the single source of truth also
        // displayed by the interactive page itself (wwwroot/js/app.js). Registered as an explicit,
        // more-specific route ("{seed}.png" has literal text after the parameter, same mechanism as
        // a typical "{id}.json"-style route) so it's matched in preference to the bare-seed route
        // below for the same URL shape, regardless of registration order.
        app.MapGet("/preview/{setting}/{seed}.png",
            (string setting, string seed, HttpContext http, GameDataRepository repo, ICacheStore<LayoutResponse> cache, IWebHostEnvironment env) =>
                GetLayoutPng(setting, seed, http, repo, cache, env));
        // With a starting dish: /preview/{setting}/{seed}/{dish}/{heat} - the dish slug already names the option card (sundaes-scoops, sundaes-homemade).
        app.MapGet("/preview/{setting}/{seed}/{dish}/{heat:int}.png", GetLayoutDishPng);
        app.MapGet("/preview/{setting}/{seed}/{dish}/{heat:int}", GetPreviewDishHtml);

        // Real (non-fallback) HTML endpoint for the bare hotlink, so it can inject og:title/
        // og:description/og:image tags pointing at the .png above - Discord (and similar
        // link-unfurlers) then show a rich embed with the setting name, seed, dimensions, and table
        // count as real copyable text, not just a bare image. Takes over from Program.cs's
        // MapFallbackToFile for this exact 2-segment shape, so it must reproduce "just serve the
        // static file" for invalid input itself.
        app.MapGet("/preview/{setting}/{seed}",
            (string setting, string seed, HttpContext http, GameDataRepository repo, ICacheStore<LayoutResponse> cache, IWebHostEnvironment env) =>
                GetPreviewHtml(setting, seed, http, repo, cache, env));
    }

    private static async Task<IResult> GetLayout(
        string setting, string seed, GameDataRepository repo, ICacheStore<LayoutResponse> cache)
    {
        var (layout, error) = await ResolveLayout(setting, seed, repo, cache);
        return layout is not null ? Results.Ok(layout) : Results.BadRequest(new { error });
    }

    private static async Task<IResult> GetLayoutWithDish(
        string setting, string seed, string dish, int heat, GameDataRepository repo, ICacheStore<LayoutResponse> cache)
    {
        var (layout, error) = await ResolveLayout(setting, seed, repo, cache, new DishSelection(dish, heat));
        return layout is not null ? Results.Ok(layout) : Results.BadRequest(new { error });
    }

    private static Task<IResult> GetLayoutDishPng(
        string setting, string seed, string dish, int heat, HttpContext httpContext, GameDataRepository repo,
        ICacheStore<LayoutResponse> cache, IWebHostEnvironment env) =>
        GetLayoutPng(setting, seed, httpContext, repo, cache, env, new DishSelection(dish, heat));

    private static async Task<IResult> GetLayoutPng(
        string setting, string seed, HttpContext httpContext, GameDataRepository repo,
        ICacheStore<LayoutResponse> cache, IWebHostEnvironment env, DishSelection? dish = null)
    {
        var (layout, error) = await ResolveLayout(setting, seed, repo, cache, dish);
        if (layout is null)
        {
            return Results.BadRequest(new { error });
        }

        // Content is deterministic per setting+seed+colors. The `?colors=` query param bakes the
        // override state into the URL, so that case is safe to cache publicly. A cookie-driven
        // render depends on who's asking, so it must be "private" (never stored by a shared
        // cache), and every response varies on Cookie so a browser doesn't reuse a default-colored
        // image after the player changes their colors. Crawlers/Discord send no cookie, so shared
        // links and og:image still always get the default palette.
        var queryColors = httpContext.Request.Query["colors"].ToString();
        var usedCookie = false;
        var colorOverrides = ParseColorOverrides(queryColors);
        if (colorOverrides is null && string.IsNullOrWhiteSpace(queryColors))
        {
            colorOverrides = ParseColorOverrides(httpContext.Request.Cookies[ColorsCookieName]);
            usedCookie = colorOverrides is not null;
        }

        httpContext.Response.Headers.Vary = "Cookie";
        httpContext.Response.Headers.CacheControl = usedCookie ? "private, max-age=86400" : "public, max-age=86400";
        var png = LayoutImageRenderer.Render(layout, env.WebRootPath, colorOverrides);
        return Results.File(png, "image/png");
    }

    // `colors` is a JSON object of lowercase keys (a RoomType name, "wall", "door", "frontdoor", or
    // "hatch" - see LayoutImageRenderer.Render's doc comment) to "#rrggbb" strings. Deliberately
    // lenient: malformed JSON or a bad individual value just falls back to the default for that
    // key/skips the whole param, rather than failing the image request - a stale/corrupted
    // localStorage value shouldn't be able to break a player's preview.
    private static IReadOnlyDictionary<string, SKColor>? ParseColorOverrides(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        Dictionary<string, string>? raw;
        try
        {
            raw = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
        }
        catch (JsonException)
        {
            return null;
        }

        if (raw is null)
        {
            return null;
        }

        var overrides = new Dictionary<string, SKColor>();
        foreach (var (key, value) in raw)
        {
            if (HexColorPattern().IsMatch(value))
            {
                overrides[key.ToLowerInvariant()] = SKColor.Parse(value);
            }
        }

        return overrides.Count > 0 ? overrides : null;
    }

    private static Task<IResult> GetPreviewDishHtml(
        string setting, string seed, string dish, int heat, HttpContext httpContext, GameDataRepository repo,
        ICacheStore<LayoutResponse> cache, IWebHostEnvironment env) =>
        GetPreviewHtml(setting, seed, httpContext, repo, cache, env, new DishSelection(dish, heat));

    private static async Task<IResult> GetPreviewHtml(
        string setting, string seed, HttpContext httpContext, GameDataRepository repo,
        ICacheStore<LayoutResponse> cache, IWebHostEnvironment env, DishSelection? dish = null)
    {
        var html = File.ReadAllText(Path.Combine(env.WebRootPath, "preview.html"));

        // Every request - crawler or real browser - gets this same HTML with a full set of Open
        // Graph tags (title/description/image), rather than special-casing Discord's crawler UA to
        // hand it the raw PNG. The chrome-less "just the image" embed that got is no longer worth
        // it: it meant the seed itself was only readable by opening the link and hand-selecting a
        // substring out of the URL. A normal rich embed costs a title bar but makes the seed, tile
        // dimensions, and table count plain copyable text in the embed itself.
        var (layout, _) = await ResolveLayout(setting, seed, repo, cache, dish);
        if (layout is not null)
        {
            var request = httpContext.Request;
            var normalizedSeed = seed.ToLowerInvariant();
            var dishPath = dish is null ? "" : $"/{Uri.EscapeDataString(dish.Slug)}/{dish.Heat}";
            var imageUrl = $"{request.Scheme}://{request.Host}/preview/{Uri.EscapeDataString(setting)}/{Uri.EscapeDataString(normalizedSeed)}{dishPath}.png";
            var tableCount = layout.Appliances.Count(a => a.ApplianceId == layout.TableApplianceId);

            var title = System.Net.WebUtility.HtmlEncode($"{layout.SettingName} — PlateUp Seed Preview");
            var dishText = layout.Dish is { } d
                ? $" · {d.Name}{(d.Heat > 0 ? $" · heat {d.Heat}" : "")}"
                : "";
            var description = System.Net.WebUtility.HtmlEncode(
                $"Seed: {layout.Seed} · {layout.Width}×{layout.Height} tiles · {tableCount} dining table{(tableCount == 1 ? "" : "s")}{dishText}");

            var ogTags = $"""
                <meta property="og:title" content="{title}" />
                <meta property="og:description" content="{description}" />
                <meta property="og:image" content="{imageUrl}" />
                <meta property="og:type" content="website" />
                <meta property="og:site_name" content="PlateUp Seed Tools" />
                <meta name="twitter:card" content="summary_large_image" />
                """;
            html = html.Replace(OgMetaMarker, ogTags);
        }

        return Results.Content(html, "text/html");
    }

    /// <summary>The starting dish (URL slug - option cards are part of the slug, e.g. sundaes-homemade) and heat level a preview was asked for.</summary>
    internal sealed record DishSelection(string Slug, int Heat);

    internal static async Task<(LayoutResponse? Layout, string? Error)> ResolveLayout(
        string setting, string seed, GameDataRepository repo, ICacheStore<LayoutResponse> cache, DishSelection? dish = null)
    {
        if (!repo.ListSettings().Any(s => s.Slug == setting))
        {
            return (null, $"Unknown setting '{setting}'.");
        }

        if (!ValidSeedPattern().IsMatch(seed))
        {
            return (null, $"Seed must be 1-{Seed.MaxLength} alphanumeric characters.");
        }

        // CORRECTED (was ToUpperInvariant - confirmed wrong via ground-truth capture, see
        // game-domain-knowledge.md's "Seed case normalization" section): the real game's seed text
        // input (Common/Kitchen/TextInputView.cs, `_Value = IsSeedMode ? value.ToLower() : value`)
        // lowercases what the player types before it's ever used to construct a Seed - the uppercase
        // shown on screen is a display style over a lowercase-stored string. Normalized here so
        // "abc"/"ABC"/"AbC" are treated as the same seed (same cache entry, same hash) matching what
        // the game itself actually computes. This is deliberately NOT done inside Engine.Seeding.Seed
        // - that's a faithful, verified port of the real Seed struct, which hashes exactly the bytes
        // it's given with no case transform (see its doc comment); normalizing belongs at this
        // application boundary, not in the port.
        seed = seed.ToLowerInvariant();

        PreviewDish? previewDish = null;
        if (dish is not null)
        {
            if (!repo.HasStartingKitchenRecipes)
            {
                return (null, "Starting dishes are not available on this server.");
            }

            dish = dish with { Slug = dish.Slug.ToLowerInvariant() };
            previewDish = PreviewDishCatalog.Build(repo).FirstOrDefault(d => d.Slug == dish.Slug);
            if (previewDish is null)
            {
                return (null, $"Unknown starting dish '{dish.Slug}'.");
            }

            if (dish.Heat < 0 || dish.Heat > PreviewDishCatalog.MaxHeat)
            {
                return (null, $"Heat must be 0-{PreviewDishCatalog.MaxHeat}.");
            }
        }

        var cacheKey = dish is null ? $"{setting}:{seed}" : $"{setting}:{seed}:{dish.Slug}:{dish.Heat}";
        var cached = await cache.GetAsync(cacheKey);
        if (cached is not null)
        {
            return (cached, null);
        }

        var settingData = repo.GetSetting(setting);
        var seedObj = new Seed(seed);
        var layoutProfileId = settingData.ForceLayoutId ?? LayoutSeed.LayoutIdFromSeed(seedObj);
        var (profile, graph) = repo.ResolveLayout(setting, seedObj);
        var constructionSeed = LayoutSeed.ConstructionSeed(seedObj);
        var constructed = CreateLayoutHelper.ConstructLayout(graph, profile, constructionSeed);

        var response = ToResponse(seedObj.Value, setting, settingData.DisplayName, layoutProfileId, constructed, repo, profile.TableApplianceId, previewDish, dish);
        if (response is null)
        {
            return (null, "No starting-kitchen data for that dish on this layout.");
        }

        await cache.SetAsync(cacheKey, response);
        return (response, null);
    }

    /// <summary>
    /// Every placed appliance the picture needs. Hidden: logic-only appliances (catalog "invisible") and the generic
    /// ingredient-slot placeholders (the starting dish's providers take their place once a dish is chosen). North Pole's
    /// sheds are paired the way ChristmasPlaceSheds links them: the i-th input shed with the i-th output shed, in the
    /// order the decorator placed them.
    /// </summary>
    private static List<ApplianceDto> BuildApplianceDtos(IReadOnlyList<AppliancePlacement> decorations, GameDataRepository repo)
    {
        var placed = decorations
            .Select(d => (Placement: d, Entry: repo.GetApplianceCatalogEntry(d.ApplianceId)))
            .Where(p => p.Entry is not { Invisible: true } && p.Entry?.Role != ApplianceRoles.IngredientSlot)
            .ToList();

        var pairByPlacement = new Dictionary<AppliancePlacement, int>();
        var inputs = placed.Where(p => p.Entry?.Role == ApplianceRoles.ShedInput).Select(p => p.Placement).ToList();
        var outputs = placed.Where(p => p.Entry?.Role == ApplianceRoles.ShedOutput).Select(p => p.Placement).ToList();
        for (var i = 0; i < Math.Min(inputs.Count, outputs.Count); i++)
        {
            pairByPlacement[inputs[i]] = i;
            pairByPlacement[outputs[i]] = i;
        }

        return placed
            .Select(p => new ApplianceDto(
                p.Placement.Position.X, p.Placement.Position.Y, p.Placement.ApplianceId, repo.GetApplianceName(p.Placement.ApplianceId),
                p.Placement.RotationDegrees, p.Entry?.Role ?? ApplianceRoles.Normal, p.Entry?.IconFile,
                pairByPlacement.TryGetValue(p.Placement, out var pair) ? pair : null))
            .ToList();
    }

    private static LayoutResponse? ToResponse(
        string seed, string settingSlug, string settingName, int layoutProfileId, ConstructedLayout layout, GameDataRepository repo, int tableApplianceId,
        PreviewDish? previewDish = null, DishSelection? selection = null)
    {
        var bounds = layout.Blueprint.GetBounds();
        var tiles = layout.Blueprint.Tiles
            .Where(t => t.Value.Type != RoomType.NoRoom)
            .Select(t => new TileDto(t.Key.X, t.Key.Y, t.Value.Type.ToString(), t.Value.Id))
            .ToList();
        List<ApplianceDto> appliances;
        LayoutDishDto? dishDto = null;
        if (previewDish is not null && selection is not null)
        {
            var kitchen = StartingKitchenLayout.Build(repo, layout, previewDish.DishId, previewDish.Sub, selection.Heat);
            if (kitchen is null)
            {
                return null;
            }

            appliances = BuildApplianceDtos(kitchen.Appliances, repo);
            dishDto = new LayoutDishDto(previewDish.Slug, previewDish.Name, selection.Heat, StartingKitchenLayout.UsesWeakStarters(selection.Heat));
        }
        else
        {
            appliances = BuildApplianceDtos(layout.Decorations, repo);
        }

        var features = layout.Blueprint.Features
            .Select(f => new FeatureDto(f.Tile1.X, f.Tile1.Y, f.Tile2.X, f.Tile2.Y, f.Type.ToString()))
            .ToList();

        var mapSizeName = LayoutSeed.TryGetSize(layoutProfileId, out var mapSize) ? mapSize.ToString() : null;

        return new LayoutResponse(
            seed,
            settingSlug,
            settingName,
            layoutProfileId,
            mapSizeName,
            bounds.MaxX - bounds.MinX + 1,
            bounds.MaxY - bounds.MinY + 1,
            tiles,
            appliances,
            features,
            tableApplianceId,
            dishDto);
    }

    private sealed record LayoutRequest(string Setting, string Seed);
}
