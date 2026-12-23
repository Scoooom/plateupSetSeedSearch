using Microsoft.Extensions.Options;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Infrastructure.Cache;
using PlateUpSeedTools.Web.Contracts;
using PlateUpSeedTools.Web.Endpoints;
using PlateUpSeedTools.Web.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.Configure<CacheOptions>(builder.Configuration.GetSection(CacheOptions.SectionName));
builder.Services.AddSingleton<ICacheStore<LayoutResponse>, SqliteCacheStore<LayoutResponse>>();
builder.Services.AddSingleton<ICacheStore<FinishedSearchLink>, SqliteCacheStore<FinishedSearchLink>>();
builder.Services.AddSingleton<ICacheStore<ShortLink>, SqliteCacheStore<ShortLink>>();
builder.Services.AddSingleton<UrlShortener>();
builder.Services.AddSingleton(sp => new CacheAdmin(sp.GetRequiredService<IOptions<CacheOptions>>().Value));
builder.Services.AddHostedService<SearchLinkExpiryMonitor>();

builder.Services.Configure<WebPushOptions>(builder.Configuration.GetSection(WebPushOptions.SectionName));
builder.Services.AddSingleton<PushNotificationSender>();

var dataRoot = builder.Configuration["DataRoot"] ?? Path.Combine(AppContext.BaseDirectory, "data", "settings");
builder.Services.AddSingleton(new GameDataRepository(dataRoot));
builder.Services.AddSingleton<SearchJobManager>();
builder.Services.AddHostedService<SearchJobHeartbeatMonitor>();
builder.Services.AddSingleton<LayoutFinderJobManager>();
builder.Services.AddHostedService<LayoutFinderSweeper>();

var app = builder.Build();

// No UseDefaultFiles: "/" is served by SocialEndpoints (index.html with a date-stamped Open Graph image URL).
app.UseStaticFiles();

app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));
app.MapSocialEndpoints();
app.MapLayoutEndpoints();
app.MapSearchEndpoints();
app.MapExplorerEndpoints();
app.MapPushEndpoints();
app.MapShortLinkEndpoints();
app.MapLayoutFinderEndpoints(); // DEV only - see DevMode

// Clean-URL routing for the previewer: /preview, /preview/{setting}, and /preview/{setting}/{seed}
// all serve the same static preview.html - it reads setting/seed out of the path client-side (see
// wwwroot/js/app.js). Fallback endpoints only kick in when no static file/API route already
// matched, so this doesn't shadow /preview.html, /api/*, etc.
app.MapFallbackToFile("/preview/{*path}", "preview.html");

// Same pattern for the search page: /search/{data} carries a finished search in the URL (see LinkCodec), and
// /search/live/{jobId} is the temporary link of a background search. search.js reads both from the path.
app.MapFallbackToFile("/search/{*path}", "search.html");

// Same pattern for the explorer page: /explorer/{setting}/{seed} prefills those two, and a further {data} segment carries
// the whole dish/heat/tier/franchise setup plus the explored path.
app.MapFallbackToFile("/explorer/{*path}", "explorer.html");

app.Run();
