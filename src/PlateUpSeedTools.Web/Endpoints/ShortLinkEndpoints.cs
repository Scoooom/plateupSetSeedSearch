using PlateUpSeedTools.Web.Contracts;
using PlateUpSeedTools.Web.Services;

namespace PlateUpSeedTools.Web.Endpoints;

public static class ShortLinkEndpoints
{
    private static readonly string[] Pages = ["/preview", "/explorer", "/search"];

    public static void MapShortLinkEndpoints(this WebApplication app) => app.MapPost("/api/shorten", Shorten);

    /// <summary>The short link for one of this site's pages. Called only when someone clicks Copy link.</summary>
    private static async Task<IResult> Shorten(ShortenRequest request, HttpContext http, UrlShortener shortener)
    {
        // The browser's Origin header is the address the visitor really used (the server itself may sit behind a proxy).
        if (!Uri.TryCreate(http.Request.Headers.Origin.FirstOrDefault(), UriKind.Absolute, out var origin)
            || (origin.Scheme != Uri.UriSchemeHttp && origin.Scheme != Uri.UriSchemeHttps)
            || request.Path is null
            || !Pages.Any(page => request.Path.StartsWith(page + "/", StringComparison.Ordinal) || request.Path == page
                || request.Path.StartsWith(page + "?", StringComparison.Ordinal)))
        {
            return Results.BadRequest(new { error = "Only this site's pages can be shortened." });
        }

        var shortUrl = await shortener.ShortenAsync(origin.GetLeftPart(UriPartial.Authority) + request.Path);
        return Results.Ok(new ShortenResponse(shortUrl));
    }
}
