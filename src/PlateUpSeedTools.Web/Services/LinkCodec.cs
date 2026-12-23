using System.Buffers.Text;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using PlateUpSeedTools.Web.Contracts;

namespace PlateUpSeedTools.Web.Services;

/// <summary>
/// Puts a shareable page state into the URL itself: JSON, deflated, then base64url. The leading "1" is the format version.
/// Nothing is stored on the server; decoding treats the input as untrusted.
/// </summary>
public static class LinkCodec
{
    private const char Version = '1';

    /// <summary>is.gd refuses URLs over 5,000 characters; this leaves room for the site address and path.</summary>
    public const int MaxDataLength = 4800;

    /// <summary>How many matches a search link carries.</summary>
    public const int MaxMatches = 50;

    private const int MaxJsonBytes = 1 << 20;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Encode<T>(T value)
    {
        using var buffer = new MemoryStream();
        using (var deflate = new DeflateStream(buffer, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            JsonSerializer.Serialize(deflate, value, Json);
        }

        return Version + Base64Url.EncodeToString(buffer.ToArray());
    }

    public static T? Decode<T>(string data) where T : class
    {
        if (data.Length < 2 || data[0] != Version)
        {
            return null;
        }

        try
        {
            using var deflate = new DeflateStream(
                new MemoryStream(Base64Url.DecodeFromChars(data.AsSpan(1))), CompressionMode.Decompress);
            using var json = new MemoryStream();
            var chunk = new byte[4096];
            int read;
            while ((read = deflate.Read(chunk)) > 0)
            {
                if (json.Length + read > MaxJsonBytes)
                {
                    return null;
                }

                json.Write(chunk, 0, read);
            }

            return JsonSerializer.Deserialize<T>(json.ToArray(), Json);
        }
        catch (Exception ex) when (ex is FormatException or InvalidDataException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The path of a finished search: its settings plus the first <see cref="MaxMatches"/> matches. If that is too long for a
    /// short link, the identical-seed lists are left out, then the exclude list; if it still is, only the settings travel and
    /// opening it searches again.
    /// </summary>
    public static string SearchPath(
        SearchStartRequest request, IReadOnlyList<SearchMatchDto> matches, long totalToCheck, long checkedCount,
        bool matchCapReached, bool timedOut)
    {
        // Opening a link must never subscribe to notifications again.
        var settings = request with { NotifyOnCompletion = null };
        var kept = matches.Take(MaxMatches).ToList();
        var link = new SearchLinkData(settings, kept, totalToCheck, checkedCount, matchCapReached, timedOut, matches.Count);

        var data = Encode(link);
        if (data.Length > MaxDataLength)
        {
            link = link with { Matches = kept.Select(m => m with { EquivalentSeeds = null, EquivalentCount = 0 }).ToList() };
            data = Encode(link);
        }

        // The matches already leave the excluded seeds out, so a huge exclude list goes before the matches do.
        if (data.Length > MaxDataLength)
        {
            link = link with { Request = settings with { ExcludedSeeds = null } };
            data = Encode(link);
        }

        if (data.Length > MaxDataLength)
        {
            data = Encode(link with { Matches = null });
        }

        return $"/search/{data}";
    }
}
