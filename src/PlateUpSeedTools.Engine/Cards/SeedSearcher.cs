using System.Collections.Concurrent;
using System.Numerics;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;
using PlateUpSeedTools.Engine.Shop;

namespace PlateUpSeedTools.Engine.Cards;

/// <summary>Everything a seed-space brute-force search needs, independent of caller (CLI vs web job).</summary>
public sealed record SeedSearchRequest(
    int SettingPackId,
    ResolvedRunSetup Setup,
    // Day -> what's required that day - either one exact card (TargetMatcher.ExactCard) or any
    // card of a dish class (TargetMatcher.AnyOfClass, e.g. "Any Side" - see TargetMatcher.cs).
    IReadOnlyDictionary<int, TargetMatcher> DayTargets,
    int Tier,
    string Alphabet,
    int Length,
    long TotalToCheck,
    IReadOnlySet<string>? ExcludedSeeds = null,
    // Targets the caller wants satisfied by FlexibleHorizon but doesn't care which day - mixed
    // freely with DayTargets in the same search (e.g. "Ice Cream on day 3, Individual Dining any
    // day"). Empty/null means "fixed-day targets only", reproducing pre-existing behavior exactly.
    // A List, not a Set: two entries can be independently-claimable duplicates (two "Any Side"
    // targets, or even two identical exact-card loose targets), which a HashSet<int> could never
    // represent - either it has no single id to key on (a class target), or it silently dedupes
    // two identical exact-card entries into one. Claiming consumes exactly one matching entry, not
    // every structurally-equal one - see SeedSearcher.Backtrack.
    IReadOnlyList<TargetMatcher>? FlexibleTargets = null,
    int FlexibleHorizon = 15,
    // Restaurant-setting slug (NOT SettingPackId, the card-draw pack - can differ, see the "card
    // schedule" override feature) - only needed to resolve a layout when OtFriendly is set, since
    // OtFriendlyChecker needs the setting's RequiredApplianceIds for its starting-kitchen state.
    string? SettingSlug = null,
    // Additional AND-condition, layered onto whatever DayTargets/FlexibleTargetIds are already
    // configured - see OtFriendlyChecker. Requires SettingSlug to be set (Search throws otherwise).
    bool OtFriendly = false,
    // Models the Bay Leaves plant's "1 reroll per night" mechanic: on any day where the base offer
    // doesn't contain something still wanted (a fixed DayTargets entry or a remaining
    // FlexibleTargetIds card), also try that night's reroll offer (CardDrawSimulator.PeekOffer's
    // skipChoices - a deterministic re-index into the same pre-shuffled pool, not fresh RNG, see
    // UnlockPackEvaluator/UnlockSelector.GetOffsetChoice) and credit a seed as matching if the
    // reroll would have landed it.
    //
    // CORRECTED after a real ground-truth capture (2026-08-20, GroundTruthLogger v1.15.0): the
    // skip_choices value a reroll uses is NOT always 1. RestaurantMode/Kitchen/FindBonusUnlocks.cs's
    // skip_choices = SCardActionDetails.RerollIndex + 1, and RerollIndex is a RUN-WIDE cumulative
    // counter that does NOT reset per night - a real capture with rerolls on both day 3 and day 5
    // showed day 3 at skipChoices=1 but day 5 at skipChoices=2 (not 1), because day 3's reroll usage
    // carried forward. Backtrack threads a running rerollsUsedSoFar count through the
    // day-by-day simulation and use rerollsUsedSoFar+1 for each successive reroll in the same run,
    // not a hardcoded 1 - a search that only ever needs at most one reroll in the whole run is
    // unaffected, but multi-reroll runs previously silently mispredicted every reroll after the
    // first.
    bool AllowRerollPerDay = false,
    // Restricts matches to seeds whose layout resolves to one of these named sizes
    // (LayoutSeed.LayoutSize) - only meaningful for a setting with no ForceLayoutId (today, just
    // "normal"); a setting that forces its own bespoke layout never matches any size, since its
    // ForceLayoutId is never one of the 5 pool IDs LayoutSeed.TryGetSize knows about. Requires
    // SettingSlug (checked the same way OtFriendly needs it, via ArgumentException). Null/empty
    // means "no size filter", reproducing pre-existing behavior exactly.
    IReadOnlySet<Layouts.LayoutSeed.LayoutSize>? MapSizes = null,
    // Shop appliance ids that must each be offered by the shop at some point during days 1-15 (not
    // necessarily the same day, since appliances are kept once bought) - backs the Search page's
    // achievement presets (e.g. Safety Last needs Sharp Knife + Trainers reachable). Checked via
    // Engine.Shop.ShopApplianceReachabilityChecker. The day range is fixed at 1-15 regardless of
    // DayTargets/FlexibleHorizon - this is a separate, independently-day-ranged AND-condition, not
    // tied to the card-draw walk. Requires SettingSlug (same reason as OtFriendly/MapSizes). Null/
    // empty means "no achievement filter", reproducing pre-existing behavior exactly.
    IReadOnlySet<int>? RequiredShopApplianceIds = null,
    // Which shop season (Engine.Shop.ShopSeasons: 0 Normal, 1 Halloween, 2 Christmas) the OtFriendly / achievement shop checks assume. The real
    // game picks it from the player's date, and it changes the shop's option pool, so it changes which seeds match. 0 = what every search
    // before this field existed used.
    int ShopSeason = 0,
    // Extra fixed-day targets on a night that already has one in DayTargets: a night can show more than one card popup (Turbo / Upton
    // Abbey with heat 2+, nights 1-2 - see CardDrawSimulator.SimulateNight), so "Card A and Card B on day 2" is satisfiable. Each entry
    // is satisfied by a different popup of that night. Null/empty = one target per day, exactly as before.
    IReadOnlyDictionary<int, IReadOnlyList<TargetMatcher>>? SecondaryDayTargets = null);

/// <summary>
/// Result of a <see cref="SeedSearcher.Search"/> call. <see cref="MatchCapReached"/> distinguishes
/// "stopped early because matchCap was hit" from a genuine full-space completion, since both
/// otherwise look like the loop just finishing. <see cref="EquivalentSeeds"/> maps a reported
/// match's seed string to the OTHER seed strings the search found that hash to the same
/// <see cref="Engine.Seeding.Seed.IntValue"/> - and are therefore byte-identical games (every
/// simulation system consumes only the 32-bit seed hash, so a hash collision is total game-state
/// identity, see FixedString32Hash). Only representatives with at least one such twin appear.
/// Best-effort: a cancelled or match-cap-truncated search hasn't scanned the whole space, so the
/// counts/samples are "found so far". Matches found via the IntValue-space search mode (see
/// <see cref="SeedSearcher.ShouldUseIntValueSpace"/>) never report equivalents even though other
/// equally-valid seed strings may exist for the same game - that mode visits each IntValue
/// exactly once by construction, so there's no natural "found a second string for this hash"
/// signal the way string-space enumeration's redundancy produces one.
/// </summary>
public readonly record struct SeedSearchResult(
    bool MatchCapReached,
    IReadOnlyDictionary<string, SeedEquivalents> EquivalentSeeds);

/// <summary>
/// Other seed strings that produce a byte-identical game to a given match. <see cref="Count"/> is
/// the true total found; <see cref="Sample"/> is capped (see SeedSearcher's MaxEquivalentSample) so
/// a pathologically collision-dense search space can't grow the result without bound.
/// </summary>
public readonly record struct SeedEquivalents(int Count, IReadOnlyList<string> Sample);

/// <summary>
/// Brute-forces the seed space defined by <see cref="SeedSearchRequest.Alphabet"/>/<see
/// cref="SeedSearchRequest.Length"/>, reporting matches (a seed where every target day's card was
/// offered) and periodic progress via callbacks. Shared by the CLI `search` verb and the web
/// search job manager - CLI passes an unbounded degree of parallelism (matching its original
/// single-user-machine behavior), the web host passes a capped value so multiple concurrent
/// visitor searches share the machine instead of each claiming every core (see
/// PlateUpSeedTools.Web.Services.SearchJobManager).
/// </summary>
public static class SeedSearcher
{
    // Progress is reported by time, not by seed count: a search for late targets can be down to a few seeds a second.
    private const long ProgressReportMilliseconds = 1_000;

    /// <summary>The latest day a card can be asked for. Every untargeted night can double the work per seed.</summary>
    public const int MaxTargetDay = 15;

    // Copy Desk Meta reads the shops up to day 4, and night 4's shop already sees that night's pick - so picks up to day 4
    // are tried even when no card target reaches that far (see OtFriendlyChecker).
    private const int OtFriendlyLastShopDay = 4;

    // Upper bound on how many equivalent seed strings we retain per match. Real collision groups are
    // tiny (a handful), but the search alphabet has a structural collision family that grows with
    // seed length, so cap the retained sample and just count the rest.
    private const int MaxEquivalentSample = 64;

    // One match "slot": the first seed string found for a given seed hash, plus any later strings
    // that hash to the same value (identical game). DuplicateSample is guarded by locking on itself.
    private sealed class SeedGroup
    {
        public required string Representative { get; init; }
        public int DuplicateCount;
        public readonly List<string> DuplicateSample = new();
    }

    // Inclusive bounds for a user-supplied match cap - the web UI's "Max results" field and the CLI's
    // --max-results flag. A genuine product rule per the project plan, not a web-only limit, so it
    // lives here rather than being redefined in each caller. Enforcement differs by caller: the web
    // layer rejects an out-of-range value (loud), the CLI silently clamps into range (quiet).
    public const long MinMatchCap = 1;
    public const long MaxMatchCap = 500;

    // Match cap used when the caller doesn't supply one - also the maximum a caller may request.
    public const long DefaultMatchCap = MaxMatchCap;

    // The fixed size of the Seed.IntValue space (2^32). Expressed as `1L << 32` (long) rather than
    // `1 << 32` (int, which silently overflows to 0) since it's compared against/used as a bound
    // with Parallel.For's long-bound overload.
    private const long IntValueSpaceSize = 1L << 32;

    /// <summary>
    /// Whether searching the fixed 2^32-size Seed.IntValue space directly is cheaper than
    /// enumerating request.Alphabet/request.Length seed strings - true whenever the requested
    /// string space is larger than the hash space it collapses onto (e.g. the product's default
    /// 8-character/19-letter alphabet: 19^8 ≈ 17 billion strings onto only ~4.3 billion possible
    /// hashes). A winning IntValue is turned back into a displayable seed string of the requested
    /// length/alphabet via SeedHashInverter only once a match is found, not per candidate. See
    /// CLAUDE.md's project docs / the "IntValue-space seed search" plan for the full derivation.
    /// </summary>
    internal static bool ShouldUseIntValueSpace(SeedSearchRequest request) => request.TotalToCheck > IntValueSpaceSize;

    /// <param name="matchCap">
    /// Stop once this many <em>distinct</em> matches have been found - matches are de-duplicated by
    /// seed hash (see <see cref="SeedSearchResult.EquivalentSeeds"/>), so two seed strings that
    /// resolve to the same game count as one and only the first fires <paramref name="onMatch"/> and
    /// advances the cap. Both the web UI's 500 cap and its "stop after first match" option (matchCap=1)
    /// and the CLI's --max-results override funnel through here - see SearchCommand.cs/SearchJobManager.cs.
    /// Required, not optional, so every caller has to make a deliberate choice - pass long.MaxValue for
    /// effectively unbounded. Best-effort: a few in-flight parallel iterations may complete just
    /// after the cap is hit, so slightly more than matchCap onMatch calls are possible; callers
    /// that need a hard display limit (e.g. the web UI's match-list rendering) should still cap
    /// independently rather than relying on this being exact.
    /// </param>
    public static SeedSearchResult Search(
        GameDataRepository repo,
        SeedSearchRequest request,
        int maxDegreeOfParallelism,
        long matchCap,
        Action<string, bool> onMatch,
        Action<long> onProgress,
        CancellationToken cancellationToken)
    {
        if (request.OtFriendly && string.IsNullOrEmpty(request.SettingSlug))
        {
            throw new ArgumentException("SettingSlug is required when OtFriendly is set - OtFriendlyChecker needs it to resolve the starting-kitchen layout.", nameof(request));
        }

        if (request.MapSizes is { Count: > 0 } && string.IsNullOrEmpty(request.SettingSlug))
        {
            throw new ArgumentException("SettingSlug is required when MapSizes is set - resolving a seed's layout size needs it.", nameof(request));
        }

        if (request.RequiredShopApplianceIds is { Count: > 0 } && string.IsNullOrEmpty(request.SettingSlug))
        {
            throw new ArgumentException("SettingSlug is required when RequiredShopApplianceIds is set - ShopApplianceReachabilityChecker needs it to resolve the starting-kitchen layout.", nameof(request));
        }

        var hasFlexibleTargets = request.FlexibleTargets is { Count: > 0 };
        var nightTargets = BuildNightTargets(request.DayTargets, request.SecondaryDayTargets);
        var maxDay = Math.Max(
            nightTargets.Count == 0 ? 0 : nightTargets.Keys.Max(),
            hasFlexibleTargets ? request.FlexibleHorizon : 0);
        if (request.OtFriendly)
        {
            maxDay = Math.Max(maxDay, OtFriendlyLastShopDay);
        }

        var flexibleTargets = hasFlexibleTargets ? request.FlexibleTargets! : (IReadOnlyList<TargetMatcher>)Array.Empty<TargetMatcher>();
        long checkedCount = 0;
        long matchCount = 0;
        var matchCapReached = false;

        // De-dup by seed hash: two seed strings with the same Seed.IntValue are the same game in
        // every respect (every RNG stream derives solely from the 32-bit hash - see
        // FixedString32Hash / FixedSeedContext), and the search alphabet has abundant collisions
        // ("v4" and "46" both hash to 5861743). First string found for a hash is the reported
        // representative; later collisions are recorded as its equivalents.
        var groups = new ConcurrentDictionary<int, SeedGroup>();

        // Excluded seeds are matched by hash too, for the same reason - excluding one string
        // excludes every string that resolves to the same game, which is what "don't re-find seeds
        // I've already seen" actually means.
        var excludedHashes = request.ExcludedSeeds is { Count: > 0 }
            ? new HashSet<int>(request.ExcludedSeeds.Select(s => new Seed(s).IntValue))
            : null;

        // A linked CTS lets the cap trigger its own internal cancellation without disturbing the
        // caller's own token - Parallel.For can't distinguish "stop because the cap was hit" from
        // "stop because the caller cancelled" any other way, since both surface as the same
        // OperationCanceledException.
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var parallelOptions = new ParallelOptions
        {
            CancellationToken = linkedCts.Token,
            MaxDegreeOfParallelism = maxDegreeOfParallelism,
        };

        var lastReport = Environment.TickCount64;
        void ReportProgress()
        {
            var count = Interlocked.Increment(ref checkedCount);
            var now = Environment.TickCount64;
            var last = Interlocked.Read(ref lastReport);
            // The exchange lets exactly one thread report per interval.
            if (now - last >= ProgressReportMilliseconds && Interlocked.CompareExchange(ref lastReport, now, last) == last)
            {
                onProgress(count);
            }
        }

        try
        {
            if (ShouldUseIntValueSpace(request))
            {
                // Search the fixed 2^32 IntValue space directly instead of enumerating seed
                // strings - see ShouldUseIntValueSpace's doc comment. Every IntValue is visited
                // exactly once by construction, so a "duplicate" (another string hashing to the
                // same value) can never occur within this loop - groups.TryAdd always succeeds on
                // first encounter, and there is no equivalents-tracking else-branch to mirror the
                // string-mode loop below.
                Parallel.For(0L, IntValueSpaceSize, parallelOptions, i =>
                {
                    // Shuffled so an early-cancelled/capped run samples spread across the whole
                    // IntValue space rather than starting from IntValue 0 upward - see
                    // IndexShuffler's doc comment for why raw index order is a real problem, not
                    // just a cosmetic one.
                    var shuffled = IndexShuffler.Permute(i, IntValueSpaceSize);
                    var seed = Seed.FromIntValue(unchecked((int)(uint)shuffled));
                    if (excludedHashes?.Contains(seed.IntValue) != true)
                    {
                        var (isMatch, otFriendly) = Matches(
                            repo, seed, request.SettingPackId, request.Setup, nightTargets,
                            flexibleTargets, maxDay, request.Tier, request.OtFriendly, request.SettingSlug,
                            request.AllowRerollPerDay, request.MapSizes, request.RequiredShopApplianceIds, request.ShopSeason, linkedCts.Token);
                        if (isMatch)
                        {
                            // Resolve a displayable seed string only now, not per-candidate. A null
                            // result means a real matching game exists but no seed string of the
                            // requested length/alphabet reaches it - not actionable (nothing a user
                            // could type), so skip it without counting it as a match.
                            var seedString = SeedHashInverter.FindPreimage(seed.IntValue, request.Length, request.Alphabet);
                            if (seedString is not null && groups.TryAdd(seed.IntValue, new SeedGroup { Representative = seedString }))
                            {
                                onMatch(seedString, otFriendly);
                                if (Interlocked.Increment(ref matchCount) >= matchCap)
                                {
                                    matchCapReached = true;
                                    linkedCts.Cancel();
                                }
                            }
                        }
                    }

                    ReportProgress();
                });
            }
            else
            {
                // The full alphabet/length space (NOT request.TotalToCheck, which may be a much
                // smaller user-configured limit) - the shuffle must be keyed on the whole space so a
                // bounded run samples spread across all of it, rather than reshuffling within the
                // same small prefix it would otherwise be stuck in. See IndexShuffler's doc comment.
                var stringSpaceSize = ComputeStringSpaceSize(request.Alphabet, request.Length);
                Parallel.For(0L, request.TotalToCheck, parallelOptions, i =>
                {
                    var shuffled = IndexShuffler.Permute(i, stringSpaceSize);
                    var seedString = IndexToSeedString(shuffled, request.Alphabet, request.Length);
                    var seed = new Seed(seedString);
                    if (excludedHashes?.Contains(seed.IntValue) != true)
                    {
                        var (isMatch, otFriendly) = Matches(
                            repo, seed, request.SettingPackId, request.Setup, nightTargets,
                            flexibleTargets, maxDay, request.Tier, request.OtFriendly, request.SettingSlug,
                            request.AllowRerollPerDay, request.MapSizes, request.RequiredShopApplianceIds, request.ShopSeason, linkedCts.Token);
                        if (isMatch)
                        {
                            if (groups.TryAdd(seed.IntValue, new SeedGroup { Representative = seedString }))
                            {
                                onMatch(seedString, otFriendly);
                                if (Interlocked.Increment(ref matchCount) >= matchCap)
                                {
                                    matchCapReached = true;
                                    linkedCts.Cancel();
                                }
                            }
                            else
                            {
                                var group = groups[seed.IntValue];
                                lock (group.DuplicateSample)
                                {
                                    group.DuplicateCount++;
                                    if (group.DuplicateSample.Count < MaxEquivalentSample)
                                    {
                                        group.DuplicateSample.Add(seedString);
                                    }
                                }
                            }
                        }
                    }

                    ReportProgress();
                });
            }
        }
        catch (OperationCanceledException) when (matchCapReached && !cancellationToken.IsCancellationRequested)
        {
            // Our own cap-triggered cancellation, not the caller's - swallow it and report via the
            // return value instead of surfacing it as a cancellation to the caller.
        }
        finally
        {
            // Always report the final tally, even on cancellation, so callers don't need to
            // separately track "how far did we actually get" themselves.
            onProgress(Interlocked.Read(ref checkedCount));
        }

        var equivalents = new Dictionary<string, SeedEquivalents>();
        foreach (var group in groups.Values)
        {
            if (group.DuplicateCount > 0)
            {
                lock (group.DuplicateSample)
                {
                    equivalents[group.Representative] = new SeedEquivalents(
                        group.DuplicateCount,
                        group.DuplicateSample.OrderBy(s => s, StringComparer.Ordinal).ToList());
                }
            }
        }

        return new SeedSearchResult(matchCapReached, equivalents);
    }

    /// <summary>
    /// Returns whether the seed matches, plus its OtFriendly status - computed for every genuine
    /// match (once the cheaper card-target filters below have already been passed) regardless of
    /// whether <paramref name="otFriendly"/> gating was requested, so callers can tag every match
    /// with it rather than only seeds that were explicitly searched for it. IsMatch is false (and
    /// OtFriendly meaningless/false) for anything that fails the card-target filters.
    /// </summary>
    // Fixed day range for RequiredShopApplianceIds - independent of DayTargets/FlexibleHorizon, see
    // SeedSearchRequest.RequiredShopApplianceIds's doc comment.
    private const int AchievementApplianceMaxDay = 15;

    private static (bool IsMatch, bool OtFriendly) Matches(
        GameDataRepository repo, Seed seed, int settingPackId, ResolvedRunSetup setup,
        IReadOnlyDictionary<int, TargetMatcher[]> dayTargets, IReadOnlyList<TargetMatcher> flexibleTargets, int maxDay, int tier,
        bool otFriendly, string? settingSlug, bool allowRerollPerDay, IReadOnlySet<Layouts.LayoutSeed.LayoutSize>? mapSizes,
        IReadOnlySet<int>? requiredShopApplianceIds, int shopSeason, CancellationToken cancellationToken)
    {
        // Cheapest possible rejection - a single RNG call, no card-draw simulation at all - so this
        // runs before everything else in this method. A setting with its own ForceLayoutId never
        // matches any requested size (see MapSizes' doc comment).
        if (mapSizes is { Count: > 0 } && !MatchesMapSize(repo, seed, settingSlug!, mapSizes))
        {
            return (false, false);
        }

        if (requiredShopApplianceIds is { Count: > 0 } &&
            !ShopApplianceReachabilityChecker.AllReachableByDay(repo, seed, settingSlug!, requiredShopApplianceIds, AchievementApplianceMaxDay, shopSeason, ownedCardIds: setup.InitiallyOwnedIds))
        {
            return (false, false);
        }

        // Night N's shop already sees the card picked on night N (verified against a real run), so the owned set on a given night is the
        // starting cards plus every pick up to and including that night. Nights past the searched range (maxDay) simply keep the last known set.
        bool IsOtFriendly(IReadOnlyList<(int Day, int? CardId, bool Rerolled)> path) =>
            !string.IsNullOrEmpty(settingSlug) && OtFriendlyChecker.Matches(
                repo, seed, settingSlug!, shopSeason, ownedCardIds: setup.InitiallyOwnedIds,
                ownedCardsByDay: day => [.. setup.InitiallyOwnedIds, .. path.Where(p => p.Day <= day && p.CardId is not null).Select(p => p.CardId!.Value)]);

        var paths = FindPaths(
            repo, seed, settingPackId, setup, dayTargets, flexibleTargets, maxDay, tier, allowRerollPerDay, maxPaths: 1,
            otFriendly ? IsOtFriendly : null, cancellationToken);
        if (paths.Count == 0)
        {
            return (false, false);
        }

        // Tagged on every match, gated or not - from the same pick sequence the preview shows first.
        return (true, otFriendly || IsOtFriendly(paths[0]));
    }

    /// <summary>
    /// Finds up to <paramref name="maxPaths"/> distinct complete day-by-day card-pick sequences that reach every target. Every
    /// offered card is tried on every night without a pinned target, depth-first, so a seed has no path only when no sequence
    /// of picks works (there is no cap - the cost roughly doubles per untargeted two-card night). Unlock1Id is tried before
    /// Unlock2Id (a still-wanted "any day" card first), so the first result is the one <see cref="Matches"/> found. With
    /// <paramref name="otFriendly"/> only sequences that also satisfy Copy Desk Meta count. See SearchEndpoints' POST
    /// /api/search/path.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<(int Day, int? CardId, bool Rerolled)>> ResolveCardPaths(
        GameDataRepository repo, Seed seed, int settingPackId, ResolvedRunSetup setup,
        IReadOnlyDictionary<int, TargetMatcher> dayTargets, IReadOnlyList<TargetMatcher> flexibleTargets, int maxDay, int tier,
        bool allowRerollPerDay, int maxPaths,
        IReadOnlyDictionary<int, IReadOnlyList<TargetMatcher>>? secondaryDayTargets = null,
        bool otFriendly = false, string? settingSlug = null, int shopSeason = 0, CancellationToken cancellationToken = default)
    {
        Func<IReadOnlyList<(int Day, int? CardId, bool Rerolled)>, bool>? accept = otFriendly
            ? path => OtFriendlyChecker.Matches(
                repo, seed, settingSlug!, shopSeason, ownedCardIds: setup.InitiallyOwnedIds,
                ownedCardsByDay: day => [.. setup.InitiallyOwnedIds, .. path.Where(p => p.Day <= day && p.CardId is not null).Select(p => p.CardId!.Value)])
            : null;
        return FindPaths(
            repo, seed, settingPackId, setup, BuildNightTargets(dayTargets, secondaryDayTargets), flexibleTargets,
            otFriendly ? Math.Max(maxDay, OtFriendlyLastShopDay) : maxDay, tier,
            allowRerollPerDay, maxPaths, accept, cancellationToken);
    }

    private static List<IReadOnlyList<(int Day, int? CardId, bool Rerolled)>> FindPaths(
        GameDataRepository repo, Seed seed, int settingPackId, ResolvedRunSetup setup,
        IReadOnlyDictionary<int, TargetMatcher[]> nightTargets, IReadOnlyList<TargetMatcher> flexibleTargets, int maxDay, int tier,
        bool allowRerollPerDay, int maxPaths, Func<IReadOnlyList<(int Day, int? CardId, bool Rerolled)>, bool>? accept,
        CancellationToken cancellationToken)
    {
        var results = new List<IReadOnlyList<(int Day, int? CardId, bool Rerolled)>>();
        Backtrack(
            repo, seed, settingPackId, setup, nightTargets, maxDay, tier, allowRerollPerDay,
            day: 0, packCursor: 0, pending: null, ownedIds: new HashSet<int>(setup.InitiallyOwnedIds), remainingFlexible: new List<TargetMatcher>(flexibleTargets),
            rerollsUsedSoFar: 0, new List<(int Day, int? CardId, bool Rerolled)>(), results, maxPaths, accept, cancellationToken);
        return results;
    }

    // One step = one POPUP (a night can have several - see CardDrawSimulator.SimulateNight). packCursor is the first active pack still
    // to be tried tonight; pending is the night's still-unmet pinned targets (null at the start of a night). A path entry is added per popup,
    // so a multi-popup night yields several entries with the same Day, in popup order.
    private static void Backtrack(
        GameDataRepository repo, Seed seed, int settingPackId, ResolvedRunSetup setup,
        IReadOnlyDictionary<int, TargetMatcher[]> dayTargets, int maxDay, int tier, bool allowRerollPerDay, int day, int packCursor,
        List<TargetMatcher>? pending,
        HashSet<int> ownedIds, List<TargetMatcher> remainingFlexible, int rerollsUsedSoFar,
        List<(int Day, int? CardId, bool Rerolled)> current, List<IReadOnlyList<(int Day, int? CardId, bool Rerolled)>> results,
        int maxPaths, Func<IReadOnlyList<(int Day, int? CardId, bool Rerolled)>, bool>? accept, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (results.Count >= maxPaths)
        {
            return;
        }

        if (day > maxDay)
        {
            // A complete day-by-day trace only counts as a real path if every flexible target was
            // actually picked up somewhere along the way, not just "we reached the horizon" - a
            // trace that never offered one of them is a dead end for this purpose, same as any
            // other branch that fails to reproduce the match.
            if (remainingFlexible.Count == 0 && (accept is null || accept(current)))
            {
                results.Add(current.ToList());
            }

            return;
        }

        pending ??= dayTargets.TryGetValue(day, out var nightTargets) ? new List<TargetMatcher>(nightTargets) : new List<TargetMatcher>();

        // A fresh, single-use simulator just to read the next popup for the current branch's owned set - peeking never mutates
        // anything we keep.
        var peekSetup = new ResolvedRunSetup(new HashSet<int>(ownedIds), setup.BonusPackIds);
        var sim = new CardDrawSimulator(repo, seed, settingPackId, peekSetup, tier);
        TargetMatcher? targetMatcher = pending.Count > 0 ? pending[0] : null;

        var popup = sim.PeekPopup(day, packCursor, skipChoices: 0);
        var rerolled = false;
        // RestaurantMode/Kitchen/FindBonusUnlocks.cs's skip_choices = SCardActionDetails.RerollIndex + 1 - RerollIndex is a
        // run-wide cumulative counter, not reset per night (ground truth: rerolls on days 3 and 5 used skip_choices 1 then 2) - rerollsUsedSoFar carries forward through the recursion so a later day's reroll
        // uses the correct (possibly >1) skip_choices if an earlier day in this same branch also
        // rerolled. Only a night's FIRST popup can be rerolled.
        var nextRerollsUsedSoFar = rerollsUsedSoFar;
        if (allowRerollPerDay && packCursor == 0 && !OfferSatisfiesWanted(repo, popup?.Options ?? default, targetMatcher, remainingFlexible))
        {
            var rerollPopup = sim.PeekPopup(day, 0, rerollsUsedSoFar + 1);
            if (rerollPopup is not null && OfferSatisfiesWanted(repo, rerollPopup.Value.Options, targetMatcher, remainingFlexible))
            {
                popup = rerollPopup;
                rerolled = true;
                nextRerollsUsedSoFar = rerollsUsedSoFar + 1;
            }
        }

        if (popup is null)
        {
            // The night is over. Anything pinned that no popup offered makes this branch a dead end.
            if (pending.Count > 0)
            {
                return;
            }

            if (packCursor == 0)
            {
                current.Add((day, null, false)); // nothing at all was offered tonight
            }

            Backtrack(repo, seed, settingPackId, setup, dayTargets, maxDay, tier, allowRerollPerDay, day + 1, 0, null, ownedIds, remainingFlexible, nextRerollsUsedSoFar, current, results, maxPaths, accept, cancellationToken);
            if (packCursor == 0)
            {
                current.RemoveAt(current.Count - 1);
            }

            return;
        }

        var (offered, _, packIndex) = popup.Value;
        List<int> candidates;
        if (pending.Count > 0)
        {
            // Either offered slot may satisfy a pinned target (e.g. two Side dishes offered the same night both satisfy
            // "Any Side") - explore each as a distinct path. With no match this is a filler popup and a later popup may still
            // meet the target (a dead end is detected when the night runs out of popups).
            var matching = new List<int>();
            foreach (var id in new[] { offered.Unlock1Id, offered.Unlock2Id })
            {
                if (id is int cid && !matching.Contains(cid) && pending.Exists(m => OfferedMatches(repo, cid, m)))
                {
                    matching.Add(cid);
                }
            }

            candidates = matching.Count > 0
                ? matching
                : OfferedIds(offered);
        }
        else
        {
            // Prefer whichever offered option satisfies a still-remaining flexible target first
            // (so the common case is found quickly) - but still explore the
            // "leave it as filler" branch too, same as today's multi-option filler days, since a
            // flexible target left for a later day is just as valid a path as picking it now.
            candidates = OfferedIds(offered).OrderByDescending(id => remainingFlexible.Exists(m => m.Matches(repo.GetUnlock(id)))).ToList();
        }

        foreach (var candidate in candidates)
        {
            if (results.Count >= maxPaths)
            {
                return;
            }

            current.Add((day, candidate, rerolled));
            var nextOwned = new HashSet<int>(ownedIds) { candidate };
            var candidateCard = repo.GetUnlock(candidate);
            var nextPending = new List<TargetMatcher>(pending);
            var pendingIdx = nextPending.FindIndex(m => m.Matches(candidateCard));
            if (pendingIdx >= 0)
            {
                nextPending.RemoveAt(pendingIdx);
            }

            var claimedIdx = remainingFlexible.FindIndex(m => m.Matches(candidateCard));
            var nextRemainingFlexible = claimedIdx < 0
                ? remainingFlexible
                : remainingFlexible.Where((_, i) => i != claimedIdx).ToList();
            Backtrack(repo, seed, settingPackId, setup, dayTargets, maxDay, tier, allowRerollPerDay, day, packIndex + 1, nextPending, nextOwned, nextRemainingFlexible, nextRerollsUsedSoFar, current, results, maxPaths, accept, cancellationToken);
            current.RemoveAt(current.Count - 1);
        }
    }

    private static List<int> OfferedIds(UnlockOptions offered) =>
        offered.Unlock2Id is int u2 && u2 != offered.Unlock1Id
            ? [offered.Unlock1Id!.Value, u2]
            : [offered.Unlock1Id!.Value];

    /// <summary>
    /// Resolves this seed's named map size for the given setting - false if the setting forces its own
    /// bespoke layout (ForceLayoutId is never one of the 5 pool IDs LayoutSeed.TryGetSize knows about),
    /// in which case size isn't a meaningful concept at all. Shared by MatchesMapSize's filtering and
    /// by callers (e.g. SearchEndpoints) that just want to display a match's resolved size.
    /// </summary>
    public static bool TryResolveMapSize(GameDataRepository repo, Seed seed, string settingSlug, out Layouts.LayoutSeed.LayoutSize size)
    {
        var setting = repo.GetSetting(settingSlug);
        if (setting.ForceLayoutId is not null)
        {
            size = default;
            return false;
        }

        return Layouts.LayoutSeed.TryGetSize(Layouts.LayoutSeed.LayoutIdFromSeed(seed), out size);
    }

    /// <summary>Whether this seed's layout resolves to one of the requested sizes - see TryResolveMapSize.</summary>
    private static bool MatchesMapSize(GameDataRepository repo, Seed seed, string settingSlug, IReadOnlySet<Layouts.LayoutSeed.LayoutSize> mapSizes) =>
        TryResolveMapSize(repo, seed, settingSlug, out var size) && mapSizes.Contains(size);

    private static bool OfferedMatches(GameDataRepository repo, int? offeredId, TargetMatcher matcher) =>
        offeredId is int id && matcher.Matches(repo.GetUnlock(id));

    /// <summary>Whether an offer contains something still wanted - a fixed day target, or (when
    /// targetMatcher is null, i.e. a filler day) any card still in remainingFlexible.</summary>
    private static bool OfferSatisfiesWanted(GameDataRepository repo, UnlockOptions offered, TargetMatcher? targetMatcher, List<TargetMatcher> remainingFlexible)
    {
        if (targetMatcher is { } tm)
        {
            return OfferedMatches(repo, offered.Unlock1Id, tm) || OfferedMatches(repo, offered.Unlock2Id, tm);
        }

        return (offered.Unlock1Id is int u1 && remainingFlexible.Exists(m => m.Matches(repo.GetUnlock(u1)))) ||
               (offered.Unlock2Id is int u2 && remainingFlexible.Exists(m => m.Matches(repo.GetUnlock(u2))));
    }

    /// <summary>
    /// Splits the fixed-day targets into one primary target per day plus extra pins on the same night. A night can show more
    /// than one card popup only when several active packs can offer that night (Turbo / Upton Abbey with heat 2+, nights 1-2 -
    /// see CardDrawSimulator.SimulateNight), so a second target on one day is rejected everywhere else, as is any target past
    /// the number of popups that night can have.
    /// </summary>
    public static bool TrySplitDayTargets(
        GameDataRepository repo, IEnumerable<(int Day, TargetMatcher Matcher)> fixedTargets, ResolvedRunSetup setup, int settingPackId, int tier,
        out Dictionary<int, TargetMatcher> primary, out Dictionary<int, IReadOnlyList<TargetMatcher>> secondary, out string? error)
    {
        primary = new Dictionary<int, TargetMatcher>();
        secondary = new Dictionary<int, IReadOnlyList<TargetMatcher>>();
        error = null;
        List<int> activePackIds = [settingPackId, .. setup.BonusPackIds];
        foreach (var group in fixedTargets.GroupBy(t => t.Day))
        {
            var matchers = group.Select(t => t.Matcher).ToList();
            if (matchers.Count > 1)
            {
                var popups = UnlockPackEvaluator.CountPacksThatCanOffer(repo, activePackIds, setup.InitiallyOwnedIds, group.Key, tier);
                if (matchers.Count > Math.Max(popups, 1))
                {
                    error = popups > 1
                        ? $"Day {group.Key} can show at most {popups} cards with this setup, but {matchers.Count} targets were set for it."
                        : $"Day {group.Key} only offers one card with this setup. Two cards on the same night need heat 2+ on a card schedule that also offers on that day (Turbo or Upton Abbey, nights 1-2).";
                    return false;
                }
            }

            primary[group.Key] = matchers[0];
            if (matchers.Count > 1)
            {
                secondary[group.Key] = matchers.Skip(1).ToList();
            }
        }

        return true;
    }

    /// <summary>
    /// Merges DayTargets (one per day) with SecondaryDayTargets (extra pins on the same night) into one list per day. Exact-card
    /// targets sort before class targets so a popup that offers both "Card X" and "any Side" spends its pick on X first (the
    /// class target can still be met by another popup) - a greedy order, not a full assignment search.
    /// </summary>
    internal static Dictionary<int, TargetMatcher[]> BuildNightTargets(
        IReadOnlyDictionary<int, TargetMatcher> primary, IReadOnlyDictionary<int, IReadOnlyList<TargetMatcher>>? secondary)
    {
        var result = new Dictionary<int, TargetMatcher[]>();
        foreach (var (day, matcher) in primary)
        {
            var list = new List<TargetMatcher> { matcher };
            if (secondary is not null && secondary.TryGetValue(day, out var extra))
            {
                list.AddRange(extra);
            }

            result[day] = list.OrderBy(m => m is TargetMatcher.ExactCard ? 0 : 1).ToArray();
        }

        if (secondary is not null)
        {
            foreach (var (day, extra) in secondary)
            {
                if (!primary.ContainsKey(day) && extra.Count > 0)
                {
                    result[day] = extra.OrderBy(m => m is TargetMatcher.ExactCard ? 0 : 1).ToArray();
                }
            }
        }

        return result;
    }

    // Full alphabet.Length^length space, clamped to long.MaxValue - mirrors the BigInteger.Pow
    // calculation CLI/web callers already do to produce request.TotalToCheck, recomputed here since
    // TotalToCheck itself may be a smaller user-configured limit (see its call site's comment).
    private static long ComputeStringSpaceSize(string alphabet, int length)
    {
        var spaceSize = BigInteger.Pow(alphabet.Length, length);
        return spaceSize > long.MaxValue ? long.MaxValue : (long)spaceSize;
    }

    private static string IndexToSeedString(long index, string alphabet, int length)
    {
        var chars = new char[length];
        var radix = alphabet.Length;
        for (var pos = length - 1; pos >= 0; pos--)
        {
            chars[pos] = alphabet[(int)(index % radix)];
            index /= radix;
        }

        return new string(chars);
    }
}
