namespace PlateUpSeedTools.Web;

/// <summary>
/// The "DEV" feature flag: on for a request that carries the cookie <c>scooomDev=cuddle</c>. Nothing
/// on the site sets this cookie - it's made by hand in the browser's dev tools, so dev-only
/// features stay invisible to everyone else. Server-side checks (pages + API) are the real gate;
/// the client-side check in nav.js only decides whether to show the nav link.
/// </summary>
public static class DevMode
{
    public const string CookieName = "scooomDev";
    public const string CookieValue = "cuddle";

    public static bool IsEnabled(HttpContext context) =>
        context.Request.Cookies.TryGetValue(CookieName, out var value) && value == CookieValue;

    /// <summary>Makes every endpoint in the group answer 404 (as if it didn't exist) unless DEV is on.</summary>
    public static TBuilder RequireDev<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
            IsEnabled(context.HttpContext) ? await next(context) : Results.NotFound());
}
