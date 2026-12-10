using System.Collections.Concurrent;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Layouts;
using PlateUpSeedTools.Engine.Seeding;

namespace PlateUpSeedTools.Engine.LayoutMatching;

public sealed record LayoutMatchRequest(
    string SettingSlug,
    LayoutShape Target,
    int MaxResults = 20,
    bool StopOnExactMatch = true,
    long MaxSeeds = 1L << 32);

/// <summary>
/// One distinct layout found, with the first seed hash that produced it. RotationDegrees: turn the
/// previewer's image this far clockwise and it's the same way round as the target as drawn.
/// </summary>
public sealed record LayoutMatch(
    int IntValue,
    int ProfileId,
    int Distance,
    int RotationDegrees,
    int SeedsWithThisLayout,
    LayoutShape Shape);

/// <summary>
/// Live, thread-safe state of one running search - the poller reads counters/results while
/// <see cref="LayoutMatchSearcher.Search"/> writes them.
/// </summary>
public sealed class LayoutMatchState
{
    private readonly object _lock = new();
    private readonly Dictionary<string, LayoutMatch> _byKey = new();
    private long _seedsScanned;
    private long _layoutsBuilt;
    private volatile int _threshold = int.MaxValue;

    public long SeedsScanned => Interlocked.Read(ref _seedsScanned);

    public long LayoutsBuilt => Interlocked.Read(ref _layoutsBuilt);

    internal int Threshold => _threshold;

    internal void AddScanned(long n) => Interlocked.Add(ref _seedsScanned, n);

    internal void AddBuilt(long n) => Interlocked.Add(ref _layoutsBuilt, n);

    /// <summary>Best results so far, closest first.</summary>
    public IReadOnlyList<LayoutMatch> Snapshot()
    {
        lock (_lock)
        {
            return _byKey.Values.OrderBy(m => m.Distance).ThenBy(m => m.IntValue).ToList();
        }
    }

    internal void Offer(string key, LayoutMatch match, int maxResults)
    {
        lock (_lock)
        {
            if (_byKey.TryGetValue(key, out var existing))
            {
                _byKey[key] = existing with { SeedsWithThisLayout = existing.SeedsWithThisLayout + 1 };
                return;
            }

            if (_byKey.Count >= maxResults && match.Distance >= _threshold)
            {
                return;
            }

            _byKey[key] = match;
            if (_byKey.Count > maxResults)
            {
                var worst = _byKey.MaxBy(kv => kv.Value.Distance);
                _byKey.Remove(worst.Key);
            }

            if (_byKey.Count >= maxResults)
            {
                _threshold = _byKey.Values.Max(m => m.Distance);
            }
        }
    }
}

/// <summary>
/// Brute-forces the 32-bit seed-hash space (every distinct game a seed string can produce - see
/// Seed.IntValue) for layouts that match a target <see cref="LayoutShape"/>, in any of the four
/// rotations (the HQ blueprint is drawn turned relative to the previewer, and a user tracing a
/// screenshot can't know which way is "up"). Mirror images are deliberately NOT matched - a layout
/// and its mirror are different layouts in game.
///
/// Profiles whose grid size can't equal the target's are skipped before the (expensive) layout is
/// built - picking the profile is one RNG draw, building the layout is the whole graph + decoration.
/// </summary>
public static class LayoutMatchSearcher
{
    public const long HashSpace = 1L << 32;

    private const int SizeSamples = 48;

    private static readonly ConcurrentDictionary<(string Setting, int ProfileId), IReadOnlyList<(int Cols, int Rows)>> SizeCache = new();

    /// <summary>
    /// The grid sizes (cols x rows, previewer orientation) each of a setting's layout profiles
    /// produces, learned by sampling. Every shared profile has produced one fixed size in practice,
    /// but this doesn't assume it.
    /// </summary>
    public static IReadOnlyList<(int ProfileId, int Cols, int Rows)> GetProfileSizes(GameDataRepository repo, string settingSlug)
    {
        var result = new List<(int, int, int)>();
        foreach (var candidate in repo.GetLayoutCandidates(settingSlug))
        {
            var sizes = SizeCache.GetOrAdd((settingSlug, candidate.ProfileId), _ =>
            {
                var set = new HashSet<(int, int)>();
                for (var i = 0; i < SizeSamples; i++)
                {
                    var constructionSeed = LayoutSeed.ConstructionSeed(Seed.FromIntValue(unchecked((int)(uint)IndexShuffler.Permute(i * 7919L, HashSpace))));
                    try
                    {
                        var layout = CreateLayoutHelper.ConstructLayout(candidate.Graph, candidate.Profile, constructionSeed);
                        var shape = LayoutShape.FromBlueprint(layout.Blueprint);
                        set.Add((shape.Cols, shape.Rows));
                    }
                    catch (LayoutFailureException)
                    {
                    }
                }

                return set.OrderBy(s => s.Item1).ThenBy(s => s.Item2).ToList();
            });
            result.AddRange(sizes.Select(s => (candidate.ProfileId, s.Cols, s.Rows)));
        }

        return result;
    }

    /// <summary>Builds the layout a seed hash produces in this setting, as a shape (null if generation fails).</summary>
    public static (int ProfileId, LayoutShape Shape)? BuildShape(GameDataRepository repo, string settingSlug, int intValue)
    {
        var setting = repo.GetSetting(settingSlug);
        var candidates = repo.GetLayoutCandidates(settingSlug);
        var seed = Seed.FromIntValue(intValue);
        var profileId = setting.ForceLayoutId ?? LayoutSeed.LayoutIdFromSeed(seed);
        var candidate = candidates.First(c => c.ProfileId == profileId);
        try
        {
            var layout = CreateLayoutHelper.ConstructLayout(candidate.Graph, candidate.Profile, LayoutSeed.ConstructionSeed(seed));
            return (profileId, LayoutShape.FromBlueprint(layout.Blueprint));
        }
        catch (LayoutFailureException)
        {
            return null;
        }
    }

    /// <summary>
    /// Runs until the hash space (or <see cref="LayoutMatchRequest.MaxSeeds"/>) is exhausted, an
    /// exact match is found (when <see cref="LayoutMatchRequest.StopOnExactMatch"/>), or
    /// <paramref name="cancellationToken"/> fires. Results accumulate in <paramref name="state"/>.
    /// Throws <see cref="ArgumentException"/> when no profile in the setting produces the target's size.
    /// </summary>
    public static void Search(GameDataRepository repo, LayoutMatchRequest request, LayoutMatchState state, CancellationToken cancellationToken)
    {
        var setting = repo.GetSetting(request.SettingSlug);
        var rotations = request.Target.AllRotations();
        var sizes = GetProfileSizes(repo, request.SettingSlug);
        var allowed = repo.GetLayoutCandidates(request.SettingSlug)
            .Where(c => sizes.Any(s => s.ProfileId == c.ProfileId
                && rotations.Any(rot => rot.Cols == s.Cols && rot.Rows == s.Rows)))
            .ToDictionary(c => c.ProfileId);

        if (allowed.Count == 0)
        {
            var available = string.Join(", ", sizes.Select(s => $"{s.Cols}x{s.Rows}").Distinct());
            throw new ArgumentException(
                $"No layout in this setting is {request.Target.Cols}x{request.Target.Rows} (in any rotation). Sizes that exist: {available}.");
        }

        using var stopSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var stop = stopSource.Token;
        var total = Math.Min(request.MaxSeeds, HashSpace);
        const long chunk = 4096;
        var chunks = (total + chunk - 1) / chunk;
        var options = new ParallelOptions { CancellationToken = stop };

        try
        {
            Parallel.For(0L, chunks, options, chunkIndex =>
            {
                var start = chunkIndex * chunk;
                var end = Math.Min(start + chunk, total);
                long scanned = 0;
                long built = 0;
                for (var i = start; i < end; i++)
                {
                    if ((i & 255) == 0 && stop.IsCancellationRequested)
                    {
                        break;
                    }

                    scanned++;
                    var intValue = unchecked((int)(uint)IndexShuffler.Permute(i, HashSpace));
                    var seed = Seed.FromIntValue(intValue);
                    var profileId = setting.ForceLayoutId ?? LayoutSeed.LayoutIdFromSeed(seed);
                    if (!allowed.TryGetValue(profileId, out var candidate))
                    {
                        continue;
                    }

                    LayoutShape shape;
                    try
                    {
                        var layout = CreateLayoutHelper.ConstructLayout(candidate.Graph, candidate.Profile, LayoutSeed.ConstructionSeed(seed));
                        shape = LayoutShape.FromBlueprint(layout.Blueprint);
                    }
                    catch (LayoutFailureException)
                    {
                        continue;
                    }

                    built++;
                    var threshold = state.Threshold;
                    var best = int.MaxValue;
                    var bestRotation = 0;
                    for (var r = 0; r < rotations.Count; r++)
                    {
                        // rotations[r] is the TARGET turned r*90 degrees clockwise, so the candidate
                        // matches the target as drawn when the candidate is turned the other way.
                        var d = rotations[r].Distance(shape, Math.Min(threshold, best));
                        if (d is { } dist && dist < best)
                        {
                            best = dist;
                            bestRotation = r;
                        }
                    }

                    if (best == int.MaxValue || best > threshold)
                    {
                        continue;
                    }

                    state.Offer(shape.Key(), new LayoutMatch(intValue, profileId, best, ((4 - bestRotation) % 4) * 90, 1, shape), request.MaxResults);
                    if (best == 0 && request.StopOnExactMatch)
                    {
                        stopSource.Cancel();
                    }
                }

                state.AddScanned(scanned);
                state.AddBuilt(built);
            });
        }
        catch (OperationCanceledException)
        {
            // Normal stop (exact match, caller cancel, timeout) - results are already in state.
        }
    }

    /// <summary>
    /// A seed string a player can actually type that produces the given hash. Tries the game's own
    /// seed alphabet first, then the full set of characters the game's seed box accepts.
    /// </summary>
    public static string? TypeableSeedFor(int intValue)
    {
        return SeedHashInverter.FindPreimage(intValue, Seed.MaxLength)
            ?? SeedHashInverter.FindPreimage(intValue, Seed.MaxLength, TypeableCharacters);
    }

    /// <summary>Kitchen.Seed.Characters - every character the in-game seed input accepts (no zero).</summary>
    public const string TypeableCharacters = "abcdefghijklmnopqrstuvwxyz123456789";
}
