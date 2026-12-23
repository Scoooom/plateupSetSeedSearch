using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PlateUpSeedTools.Infrastructure.Cache;
using PlateUpSeedTools.Web.Contracts;

namespace PlateUpSeedTools.Web.Services;

/// <summary>
/// is.gd, with a cache so the same URL is never submitted twice (their rate limit asks for that). Only a SHA-256 of the long
/// URL and the short link are stored - never the long URL, which can be several KB.
/// </summary>
public sealed class UrlShortener(ICacheStore<ShortLink> cache, ILogger<UrlShortener> logger)
{
    private static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>Returns null if is.gd can't be reached or refuses the URL (failures aren't cached).</summary>
    public async Task<string?> ShortenAsync(string url)
    {
        var key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url)));
        if (await cache.GetAsync(key) is { } known)
        {
            return known.Url;
        }

        try
        {
            using var reply = await Client.PostAsync(
                "https://is.gd/create.php", new FormUrlEncodedContent([new("format", "json"), new("url", url)]));
            // Read as bytes: is.gd labels the reply "charset=utf8", which .NET refuses to decode as a string.
            using var json = await JsonDocument.ParseAsync(await reply.Content.ReadAsStreamAsync());
            if (!json.RootElement.TryGetProperty("shorturl", out var shortUrl) || shortUrl.GetString() is not { } result)
            {
                logger.LogWarning("is.gd refused a link: {Reply}", json.RootElement.ToString());
                return null;
            }

            await cache.SetAsync(key, new ShortLink(result));
            return result;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning(ex, "Shortening a link failed.");
            return null;
        }
    }
}
