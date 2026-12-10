using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.LayoutMatching;
using PlateUpSeedTools.Engine.Layouts;
using PlateUpSeedTools.Web.Services;
using SkiaSharp;

namespace PlateUpSeedTools.Web.Endpoints;

/// <summary>
/// Layout Finder (DEV only - see DevMode): upload a screenshot of an HQ blueprint (or draw the
/// layout by hand), correct what was read, then search for current-version seeds that produce
/// that layout - for layouts whose old seed a game update broke.
/// </summary>
public static class LayoutFinderEndpoints
{
    private const long MaxUploadBytes = 15 * 1024 * 1024;
    private const int MaxImageSide = 1600;
    private const int MaxGridSide = 30;

    public static void MapLayoutFinderEndpoints(this WebApplication app)
    {
        app.MapGet("/layout-finder", ServePage);
        app.MapGet("/layout-finder/{*path}", ServePage);

        var api = app.MapGroup("/api/dev/layout-finder").RequireDev();
        api.MapGet("/sizes", GetSizes);
        api.MapPost("/recognize", Recognize).DisableAntiforgery();
        api.MapPost("/search", StartSearch);
        api.MapGet("/search/{id:guid}", GetSearch);
        api.MapPost("/search/{id:guid}/cancel", CancelSearch);
    }

    // Lives outside wwwroot (DevPages/) so the static-file middleware can't serve it ungated.
    private static IResult ServePage(HttpContext context, IWebHostEnvironment env) =>
        DevMode.IsEnabled(context)
            ? Results.File(Path.Combine(env.ContentRootPath, "DevPages", "layout-finder.html"), "text/html; charset=utf-8")
            : Results.NotFound();

    private static IResult GetSizes(string setting, GameDataRepository repo)
    {
        if (!repo.ListSettings().Any(s => s.Slug == setting))
        {
            return Results.BadRequest(new { error = $"Unknown setting '{setting}'." });
        }

        var displayName = repo.GetSetting(setting).DisplayName;
        return Results.Ok(LayoutMatchSearcher.GetProfileSizes(repo, setting)
            .Select(s => new SizeDto(s.ProfileId, SizeName(s.ProfileId, displayName), s.Cols, s.Rows)));
    }

    private static async Task<IResult> Recognize(HttpRequest request, GameDataRepository repo)
    {
        if (!request.HasFormContentType)
        {
            return Results.BadRequest(new { error = "Expected an image upload." });
        }

        var form = await request.ReadFormAsync();
        var file = form.Files.GetFile("image");
        if (file is null || file.Length == 0)
        {
            return Results.BadRequest(new { error = "No image uploaded." });
        }

        if (file.Length > MaxUploadBytes)
        {
            return Results.BadRequest(new { error = "Image is too big (15 MB max)." });
        }

        var setting = form["setting"].ToString();
        if (!repo.ListSettings().Any(s => s.Slug == setting))
        {
            return Results.BadRequest(new { error = $"Unknown setting '{setting}'." });
        }

        (int, int)? forced = null;
        if (int.TryParse(form["cols"], out var forcedCols) && int.TryParse(form["rows"], out var forcedRows))
        {
            if (forcedCols < 1 || forcedRows < 1 || forcedCols > MaxGridSide || forcedRows > MaxGridSide)
            {
                return Results.BadRequest(new { error = $"Grid size must be 1-{MaxGridSide} each way." });
            }

            forced = (forcedCols, forcedRows);
        }

        using var stream = file.OpenReadStream();
        using var decoded = SKBitmap.Decode(stream);
        if (decoded is null)
        {
            return Results.BadRequest(new { error = "Couldn't read that file as an image." });
        }

        var scale = Math.Min(1.0, (double)MaxImageSide / Math.Max(decoded.Width, decoded.Height));
        var info = new SKImageInfo(
            Math.Max(1, (int)Math.Round(decoded.Width * scale)),
            Math.Max(1, (int)Math.Round(decoded.Height * scale)),
            SKColorType.Rgba8888,
            SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        if (!decoded.ScalePixels(bitmap, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None)))
        {
            return Results.BadRequest(new { error = "Couldn't read that file as an image." });
        }

        var sizes = LayoutMatchSearcher.GetProfileSizes(repo, setting).Select(s => (s.Cols, s.Rows)).Distinct().ToList();
        try
        {
            var result = BlueprintImageRecognizer.Recognize(bitmap.Width, bitmap.Height, bitmap.Bytes, sizes, forced);
            return Results.Ok(new RecognizeResponse(
                bitmap.Width,
                bitmap.Height,
                ToDto(result.Shape),
                result.FloorCorners.Select(c => new[] { c.X, c.Y }).ToArray(),
                result.SizeScores.Take(5).Select(s => new SizeScoreDto(s.Cols, s.Rows, Math.Round(s.Score, 3))).ToList(),
                result.Warnings));
        }
        catch (BlueprintNotFoundException e)
        {
            return Results.BadRequest(new { error = e.Message });
        }
    }

    private static IResult StartSearch(SearchStartDto body, GameDataRepository repo, LayoutFinderJobManager jobs)
    {
        if (!repo.ListSettings().Any(s => s.Slug == body.Setting))
        {
            return Results.BadRequest(new { error = $"Unknown setting '{body.Setting}'." });
        }

        var (shape, error) = FromDto(body.Shape);
        if (shape is null)
        {
            return Results.BadRequest(new { error });
        }

        var request = new LayoutMatchRequest(
            body.Setting,
            shape,
            MaxResults: Math.Clamp(body.MaxResults ?? 20, 1, 50),
            StopOnExactMatch: body.StopOnExactMatch ?? true);

        // Fail fast (before queueing) if no layout in this setting is this size.
        var sizes = LayoutMatchSearcher.GetProfileSizes(repo, body.Setting);
        var rotations = shape.AllRotations();
        if (!sizes.Any(s => rotations.Any(r => r.Cols == s.Cols && r.Rows == s.Rows)))
        {
            var available = string.Join(", ", sizes.Select(s => $"{s.Cols}x{s.Rows}").Distinct());
            return Results.BadRequest(new { error = $"No layout in this setting is {shape.Cols}x{shape.Rows}. Sizes that exist: {available}." });
        }

        var (job, startError) = jobs.Start(request, body.MaxMinutes ?? 10);
        return job is null ? Results.Json(new { error = startError }, statusCode: 429) : Results.Ok(new { id = job.Id });
    }

    private static IResult GetSearch(Guid id, GameDataRepository repo, LayoutFinderJobManager jobs)
    {
        var job = jobs.Get(id);
        if (job is null)
        {
            return Results.NotFound(new { error = "That search has expired." });
        }

        job.Touch();
        var displayName = repo.GetSetting(job.Request.SettingSlug).DisplayName;
        var results = job.State.Snapshot().Select(m =>
        {
            var aligned = m.Shape;
            for (var i = 0; i < m.RotationDegrees / 90; i++)
            {
                aligned = aligned.Rotate90();
            }

            return new MatchDto(
                job.TypeableSeed(m.IntValue),
                m.IntValue,
                SizeName(m.ProfileId, displayName),
                m.Distance,
                m.RotationDegrees,
                m.SeedsWithThisLayout,
                ToDto(aligned));
        }).ToList();

        return Results.Ok(new SearchStatusDto(
            job.Status,
            job.Error,
            job.State.SeedsScanned,
            job.State.LayoutsBuilt,
            LayoutMatchSearcher.HashSpace,
            Math.Round(job.Elapsed.Elapsed.TotalSeconds, 1),
            results));
    }

    private static IResult CancelSearch(Guid id, LayoutFinderJobManager jobs)
    {
        var job = jobs.Get(id);
        if (job is null)
        {
            return Results.NotFound(new { error = "That search has expired." });
        }

        jobs.Cancel(job, "cancelled");
        return Results.Ok();
    }

    private static string SizeName(int profileId, string settingDisplayName) =>
        LayoutSeed.TryGetSize(profileId, out var size) ? size.ToString() : settingDisplayName;

    private static ShapeDto ToDto(LayoutShape shape) =>
        new(shape.Cols, shape.Rows, shape.Tiles.Select(b => (int)b).ToArray(),
            shape.HEdges.Select(b => (int)b).ToArray(), shape.VEdges.Select(b => (int)b).ToArray());

    private static (LayoutShape? Shape, string? Error) FromDto(ShapeDto? dto)
    {
        if (dto is null || dto.Tiles is null || dto.HEdges is null || dto.VEdges is null)
        {
            return (null, "Missing layout.");
        }

        if (dto.Cols < 1 || dto.Rows < 1 || dto.Cols > MaxGridSide || dto.Rows > MaxGridSide)
        {
            return (null, $"Grid size must be 1-{MaxGridSide} each way.");
        }

        if (dto.Tiles.Length != dto.Cols * dto.Rows
            || dto.HEdges.Length != (dto.Rows + 1) * dto.Cols
            || dto.VEdges.Length != dto.Rows * (dto.Cols + 1))
        {
            return (null, "Layout arrays don't match the grid size.");
        }

        int[] validTiles = [LayoutShape.TileAbsent, LayoutShape.TileOther, LayoutShape.TileKitchen, LayoutShape.TileDining, LayoutShape.TileUnknownType];
        int[] validEdges = [LayoutShape.EdgeOpen, LayoutShape.EdgeWall, LayoutShape.EdgeDoor, LayoutShape.EdgeHatch, LayoutShape.EdgeFrontDoor, LayoutShape.EdgeUnknown];
        if (dto.Tiles.Any(t => !validTiles.Contains(t)) || dto.HEdges.Concat(dto.VEdges).Any(e => !validEdges.Contains(e)))
        {
            return (null, "Layout contains an invalid value.");
        }

        return (new LayoutShape(
            dto.Cols, dto.Rows,
            dto.Tiles.Select(t => (byte)t).ToArray(),
            dto.HEdges.Select(e => (byte)e).ToArray(),
            dto.VEdges.Select(e => (byte)e).ToArray()), null);
    }

    public sealed record SizeDto(int ProfileId, string Name, int Cols, int Rows);

    public sealed record SizeScoreDto(int Cols, int Rows, double Score);

    public sealed record ShapeDto(int Cols, int Rows, int[] Tiles, int[] HEdges, int[] VEdges);

    public sealed record RecognizeResponse(
        int ImageWidth, int ImageHeight, ShapeDto Shape, double[][] FloorCorners,
        IReadOnlyList<SizeScoreDto> SizeScores, IReadOnlyList<string> Warnings);

    public sealed record SearchStartDto(
        string Setting, ShapeDto? Shape, bool? StopOnExactMatch, int? MaxMinutes, int? MaxResults);

    public sealed record MatchDto(
        string? Seed, int IntValue, string SizeName, int Distance, int RotationDegrees,
        int SeedsWithThisLayout, ShapeDto Shape);

    public sealed record SearchStatusDto(
        string Status, string? Error, long SeedsScanned, long LayoutsBuilt, long SeedSpace,
        double ElapsedSeconds, IReadOnlyList<MatchDto> Results);
}
