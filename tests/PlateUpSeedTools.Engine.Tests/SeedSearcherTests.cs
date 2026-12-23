using PlateUpSeedTools.Engine.Cards;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Layouts;
using PlateUpSeedTools.Engine.Seeding;
using PlateUpSeedTools.Engine.Shop;
using Xunit;

namespace PlateUpSeedTools.Engine.Tests;

/// <summary>
/// Exercises PlateUpSeedTools.Engine.Cards.SeedSearcher - the brute-force seed-space loop extracted
/// out of the CLI's SearchCommand.cs so the web search job manager can reuse it - independently of
/// the CLI. Uses the same GameDataRepository/RunSetup/CardDrawSimulator setup as
/// CardDrawSimulatorGroundTruthTests (Normal setting, starting dish Pies, Heat 0), but over a small
/// synthetic search space (8 candidate seeds) rather than the real ~19^8 game seed space, since
/// exhaustively brute-forcing that isn't practical inside a unit test. Cross-checks SeedSearcher's
/// parallel loop against an independent straightforward sequential simulation of the same space -
/// this is what actually matters for trusting the extraction preserved SearchCommand's original
/// behavior (no seeds silently skipped/double-counted, matches reported for every seed that
/// actually offers the target card, final checked-count accurate).
/// </summary>
public class SeedSearcherTests
{
    private const int PiesId = -133939790;

    // A real card ID that the "bd"-alphabet/length-3 brute-force tests below search for: on the
    // PlateUp 1.6 pool (engine verified against the real game by CardSweep16GroundTruthTests) Vegetable
    // Pies is the day-3 Unlock1 for seeds "bdd", "ddb" and "ddd" (probed directly via CardDrawSimulator).
    private const int TargetCardId = -1802123036;

    // Real 1.6 ground truth (CardSweep16GroundTruthTests' clean 2026-12-17 capture, Normal/Pies/Heat 0): seed
    // "bdghjmqr" day 3 Unlock1Id is Mushroom Pies.
    private const int GroundTruthSeedDay3CardId = -1992316049;
    private const int TargetDay = 3;

    [Fact]
    public void FindsExactlyTheSameMatchesAsAnIndependentSequentialSimulation()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        const string alphabet = "bd";
        const int length = 3;
        var totalToCheck = (long)Math.Pow(alphabet.Length, length);

        var expectedMatches = ComputeMatchesSequentially(repo, settingPackId, setup, alphabet, length, totalToCheck);

        var request = new SeedSearchRequest(settingPackId, setup, new Dictionary<int, TargetMatcher> { [TargetDay] = new TargetMatcher.ExactCard(TargetCardId) }, Tier: 0, alphabet, length, totalToCheck);

        var actualMatches = new HashSet<string>();
        var matchLock = new object();
        var finalCheckedCount = 0L;
        var progressCalls = 0;

        var result = SeedSearcher.Search(
            repo,
            request,
            maxDegreeOfParallelism: -1,
            matchCap: long.MaxValue,
            onMatch: (seed, _) =>
            {
                lock (matchLock)
                {
                    actualMatches.Add(seed);
                }
            },
            onProgress: count =>
            {
                finalCheckedCount = count;
                progressCalls++;
            },
            cancellationToken: CancellationToken.None);

        Assert.Equal(expectedMatches, actualMatches);
        Assert.Equal(totalToCheck, finalCheckedCount);
        // Search always reports a final tally even for a space too small to hit the periodic
        // progress interval, so onProgress must have fired at least once.
        Assert.True(progressCalls >= 1);
        Assert.False(result.MatchCapReached);
    }

    // Uses an empty DayTargets dictionary - Matches() trivially returns true for every seed when
    // there are no day targets (the day loop just never runs), which makes the match count exactly
    // controllable without depending on real card-draw outcomes. maxDegreeOfParallelism: 1 (rather
    // than the CLI/web's usual unbounded/capped values) makes the cap deterministic - no in-flight
    // parallel iterations can complete just after the cap is hit, so the counts below are exact,
    // not just "close to."
    [Fact]
    public void StopsEarlyOnceMatchCapIsReached()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        const string alphabet = "bdgh";
        const int length = 4;
        var totalToCheck = (long)Math.Pow(alphabet.Length, length); // 256
        const long matchCap = 10;

        var request = new SeedSearchRequest(settingPackId, setup, new Dictionary<int, TargetMatcher>(), Tier: 0, alphabet, length, totalToCheck);

        var matchCount = 0;
        var finalCheckedCount = 0L;

        var result = SeedSearcher.Search(
            repo,
            request,
            maxDegreeOfParallelism: 1,
            matchCap: matchCap,
            onMatch: (_, _) => matchCount++,
            onProgress: count => finalCheckedCount = count,
            cancellationToken: CancellationToken.None);

        Assert.True(result.MatchCapReached);
        Assert.Equal(matchCap, matchCount);
        Assert.True(finalCheckedCount < totalToCheck);
    }

    [Fact]
    public void DoesNotReportMatchCapReachedWhenTheCapIsNeverHit()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        const string alphabet = "bdgh";
        const int length = 4;
        var totalToCheck = (long)Math.Pow(alphabet.Length, length); // 256

        var request = new SeedSearchRequest(settingPackId, setup, new Dictionary<int, TargetMatcher>(), Tier: 0, alphabet, length, totalToCheck);

        var matchCount = 0;
        var finalCheckedCount = 0L;

        var result = SeedSearcher.Search(
            repo,
            request,
            maxDegreeOfParallelism: 1,
            matchCap: 1000, // above totalToCheck, so every trivially-matching seed fits under it
            onMatch: (_, _) => matchCount++,
            onProgress: count => finalCheckedCount = count,
            cancellationToken: CancellationToken.None);

        Assert.False(result.MatchCapReached);
        Assert.Equal(totalToCheck, matchCount);
        Assert.Equal(totalToCheck, finalCheckedCount);
    }

    // "v4" and "46" both hash to Seed.IntValue 5861743 - and every RNG stream derives solely from
    // that 32-bit hash, so they are the byte-identical game. The searcher must report only one of
    // them and record the other as an equivalent. Alphabet "v46" length 2 is 9 candidate strings,
    // exactly one colliding pair, so 8 distinct games. Doesn't assert WHICH of "v4"/"46" wins -
    // SeedSearcher.Search enumerates via IndexShuffler now (deliberately decorrelating visiting
    // order from raw lexicographic index, see that class's doc comment), so "first encountered" is
    // no longer simple ascending index order - only that the collapsing behavior itself is correct.
    [Fact]
    public void CollapsesSeedStringsThatHashToTheSameValue()
    {
        Assert.Equal(new Seed("v4").IntValue, new Seed("46").IntValue); // guard: the collision this test relies on

        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        const string alphabet = "v46";
        const int length = 2;
        var totalToCheck = (long)Math.Pow(alphabet.Length, length); // 9

        var request = new SeedSearchRequest(settingPackId, setup, new Dictionary<int, TargetMatcher>(), Tier: 0, alphabet, length, totalToCheck);

        var reported = new List<string>();
        var result = SeedSearcher.Search(
            repo, request, maxDegreeOfParallelism: 1, matchCap: long.MaxValue,
            onMatch: (seed, _) => reported.Add(seed),
            onProgress: _ => { },
            cancellationToken: CancellationToken.None);

        Assert.Equal(8, reported.Count); // 9 strings, one colliding pair collapsed
        var winner = reported.Contains("v4") ? "v4" : "46";
        var loser = winner == "v4" ? "46" : "v4";
        Assert.DoesNotContain(loser, reported);

        var equivalent = Assert.Single(result.EquivalentSeeds);
        Assert.Equal(winner, equivalent.Key);
        Assert.Equal(1, equivalent.Value.Count);
        Assert.Equal(new[] { loser }, equivalent.Value.Sample);
    }

    // With 9 candidate strings but 8 distinct games, a cap of 9 is never reached (proving the cap
    // counts distinct matches, not raw matching strings), while a cap of 8 is reached exactly and a
    // cap of 7 stops early.
    [Theory]
    [InlineData(9, false)]
    [InlineData(8, true)]
    [InlineData(7, true)]
    public void MatchCapCountsDistinctSeeds(long matchCap, bool expectedCapReached)
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        var request = new SeedSearchRequest(settingPackId, setup, new Dictionary<int, TargetMatcher>(), Tier: 0, "v46", 2, 9);

        var matchCount = 0;
        var result = SeedSearcher.Search(
            repo, request, maxDegreeOfParallelism: 1, matchCap: matchCap,
            onMatch: (_, _) => matchCount++,
            onProgress: _ => { },
            cancellationToken: CancellationToken.None);

        Assert.Equal(expectedCapReached, result.MatchCapReached);
        Assert.Equal(Math.Min(matchCap, 8), matchCount);
    }

    // Excluded seeds are matched by hash, so excluding "v4" also drops its identical twin "46".
    [Fact]
    public void ExcludedSeedIsMatchedByHash()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        var request = new SeedSearchRequest(
            settingPackId, setup, new Dictionary<int, TargetMatcher>(), Tier: 0, "v46", 2, 9,
            ExcludedSeeds: new HashSet<string> { "v4" });

        var reported = new List<string>();
        SeedSearcher.Search(
            repo, request, maxDegreeOfParallelism: 1, matchCap: long.MaxValue,
            onMatch: (seed, _) => reported.Add(seed),
            onProgress: _ => { },
            cancellationToken: CancellationToken.None);

        Assert.DoesNotContain("v4", reported);
        Assert.DoesNotContain("46", reported); // same hash as the excluded "v4"
        Assert.Equal(7, reported.Count);        // 9 strings - 1 colliding pair (both excluded)
    }

    [Fact]
    public void EmptyFlexibleTargetsReproducesFixedDayOnlyBehavior()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        const string alphabet = "bd";
        const int length = 3;
        var totalToCheck = (long)Math.Pow(alphabet.Length, length);

        var expectedMatches = ComputeMatchesSequentially(repo, settingPackId, setup, alphabet, length, totalToCheck);

        // FlexibleTargets explicitly set to an empty list (rather than left null) - should be a
        // total no-op, reproducing exactly today's fixed-day-only results.
        var request = new SeedSearchRequest(
            settingPackId, setup, new Dictionary<int, TargetMatcher> { [TargetDay] = new TargetMatcher.ExactCard(TargetCardId) }, Tier: 0, alphabet, length, totalToCheck,
            FlexibleTargets: new List<TargetMatcher>());

        var actualMatches = RunSearch(repo, request);

        Assert.Equal(expectedMatches, actualMatches);
    }

    // "Mushroom Pies" - ground-truth-pinned by CardDrawSimulatorGroundTruthTests.
    // MatchesRealCapturedCardSequence as seed "bdghjmqr"'s real day-6 Unlock1Id under this exact
    // setup (Normal/Pies/Heat 0) - reused here as a second real card ID distinct from TargetCardId.
    private const int SecondCardId = -1992316049; // Mushroom Pies: day-6 Unlock1 for 1.6 seeds "bbd"/"bdd"/"dbd"/"ddb"

    [Fact]
    public void FlexibleTargetMatchesEveryDayItCouldBeObtainedByTheHorizon()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        const string alphabet = "bd";
        const int length = 3;
        var totalToCheck = (long)Math.Pow(alphabet.Length, length);
        const int horizon = TargetDay;

        var expectedMatches = ComputeFlexibleMatchesSequentially(
            repo, settingPackId, setup, alphabet, length, totalToCheck,
            new Dictionary<int, TargetMatcher>(), new List<TargetMatcher> { new TargetMatcher.ExactCard(TargetCardId) }, horizon);

        var request = new SeedSearchRequest(
            settingPackId, setup, new Dictionary<int, TargetMatcher>(), Tier: 0, alphabet, length, totalToCheck,
            FlexibleTargets: new List<TargetMatcher> { new TargetMatcher.ExactCard(TargetCardId) }, FlexibleHorizon: horizon);

        var actualMatches = RunSearch(repo, request);

        Assert.Equal(expectedMatches, actualMatches);

        // Every seed that matches the fixed-day-3 form of the same target must also match the
        // flexible form with a horizon >= 3 - obtaining it on day 3 certainly counts as "obtained
        // by day 3".
        var fixedMatches = ComputeMatchesSequentially(repo, settingPackId, setup, alphabet, length, totalToCheck);
        Assert.Subset(actualMatches, fixedMatches);
    }

    [Fact]
    public void MixesAFixedDayTargetAndAFlexibleTargetInTheSameSearch()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        const string alphabet = "bd";
        const int length = 3;
        var totalToCheck = (long)Math.Pow(alphabet.Length, length);
        const int horizon = 6; // covers SecondCardId's real day-6 offer for the ground-truth seed

        var dayTargets = new Dictionary<int, TargetMatcher> { [TargetDay] = new TargetMatcher.ExactCard(TargetCardId) };
        var flexibleTargets = new List<TargetMatcher> { new TargetMatcher.ExactCard(SecondCardId) };

        var expectedMatches = ComputeFlexibleMatchesSequentially(
            repo, settingPackId, setup, alphabet, length, totalToCheck, dayTargets, flexibleTargets, horizon);

        var request = new SeedSearchRequest(
            settingPackId, setup, dayTargets, Tier: 0, alphabet, length, totalToCheck,
            FlexibleTargets: flexibleTargets, FlexibleHorizon: horizon);

        var actualMatches = RunSearch(repo, request);

        Assert.Equal(expectedMatches, actualMatches);
    }

    [Fact]
    public void ResolveCardPathsReportsTheDayAFlexibleTargetActuallyLandedOn()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        var flexibleTargets = new List<TargetMatcher> { new TargetMatcher.ExactCard(GroundTruthSeedDay3CardId) };
        const int horizon = TargetDay;

        // "bdghjmqr" is the ground-truth-pinned seed itself, not a member of the tiny brute-force
        // alphabet used elsewhere in this file - real 1.6 Unlock1Id on day 3 is Mushroom Pies
        // (CardSweep16GroundTruthTests' capture, Normal/Pies/Heat 0), so a flexible
        // search for Mushroom Pies with a day-3 horizon must resolve to exactly day 3.
        var paths = SeedSearcher.ResolveCardPaths(
            repo, new Seed("bdghjmqr"), settingPackId, setup, new Dictionary<int, TargetMatcher>(), flexibleTargets, horizon,
            tier: 0, allowRerollPerDay: false, maxPaths: 3);

        Assert.NotEmpty(paths);
        var path = paths[0];
        var targetEntry = Assert.Single(path, entry => entry.CardId == GroundTruthSeedDay3CardId);
        Assert.Equal(TargetDay, targetEntry.Day);
    }

    /// <summary>
    /// Proves OtFriendly is a real AND-condition, not silently ignored - a search with no day
    /// targets and OtFriendly:false trivially matches every seed in the space (same as
    /// DoesNotReportMatchCapReachedWhenTheCapIsNeverHit), while the exact same space with
    /// OtFriendly:true narrows to a strict subset that still includes the one seed
    /// (OtFriendlyCheckerTests confirms "vqrj" is ground-truth-confirmed OtFriendly) known to satisfy it.
    /// </summary>
    [Fact]
    public void OtFriendlyNarrowsMatchesToASubsetIncludingAKnownGoodSeed()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        const string alphabet = "vqrj";
        const int length = 4;
        var totalToCheck = (long)Math.Pow(alphabet.Length, length); // 256, includes "vqrj" itself

        var withoutFilter = new SeedSearchRequest(settingPackId, setup, new Dictionary<int, TargetMatcher>(), Tier: 0, alphabet, length, totalToCheck);
        var withFilter = withoutFilter with { OtFriendly = true, SettingSlug = "normal" };

        var allMatches = RunSearch(repo, withoutFilter);
        var otFriendlyMatches = RunSearch(repo, withFilter);

        Assert.Equal(totalToCheck, allMatches.Count); // no day targets - everyone matches trivially
        Assert.True(otFriendlyMatches.Count < allMatches.Count);
        Assert.Subset(allMatches, otFriendlyMatches);
        Assert.Contains("vqrj", otFriendlyMatches);
    }

    /// <summary>
    /// The shop pool depends on the (player's) date, so which seeds are OT friendly depends on SeedSearchRequest.ShopSeason: the
    /// real 1.6 run on seed "test" was OT friendly in Christmas but not in Normal (see OtFriendlyCheckerTests), and the search must
    /// reflect that - same space, same filter, only the season differs.
    /// </summary>
    [Fact]
    public void OtFriendlySearchResultsDependOnShopSeason()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        const string alphabet = "tes";
        const int length = 4; // includes "test"
        var totalToCheck = (long)Math.Pow(alphabet.Length, length);
        var normal = new SeedSearchRequest(
            settingPackId, setup, new Dictionary<int, TargetMatcher>(), Tier: 0, alphabet, length, totalToCheck,
            SettingSlug: "normal", OtFriendly: true);

        var inNormal = RunSearch(repo, normal);
        var inChristmas = RunSearch(repo, normal with { ShopSeason = Engine.Shop.ShopSeasons.Christmas });

        Assert.DoesNotContain("test", inNormal);
        Assert.Contains("test", inChristmas);
        Assert.NotEqual(inNormal.OrderBy(x => x), inChristmas.OrderBy(x => x));
    }

    /// <summary>
    /// Proves OtFriendly is tagged on every match regardless of gating, not just when the search
    /// itself was OtFriendly-gated (OtFriendlyNarrowsMatchesToASubsetIncludingAKnownGoodSeed proves
    /// the gating side separately) - same "vqrj"-alphabet ground truth (OtFriendlyCheckerTests
    /// confirms "vqrj" is OtFriendly, "gggg" is not, both members of this alphabet).
    /// </summary>
    [Fact]
    public void OtFriendlyIsTaggedOnEveryMatchRegardlessOfGating()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        const string alphabet = "vqrjg";
        const int length = 4;
        var totalToCheck = (long)Math.Pow(alphabet.Length, length);

        // No OtFriendly gating - every seed in the space matches trivially (no day targets).
        var request = new SeedSearchRequest(
            settingPackId, setup, new Dictionary<int, TargetMatcher>(), Tier: 0, alphabet, length, totalToCheck,
            SettingSlug: "normal", OtFriendly: false);

        var tags = RunSearchWithOtFriendlyTags(repo, request);

        Assert.Equal(totalToCheck, tags.Count);
        Assert.True(tags["vqrj"]);
        Assert.False(tags["gggg"]);
    }

    /// <summary>
    /// Proves AllowRerollPerDay is a real superset-widening AND-condition: seed "bbbb" only offers
    /// "Roast Potato" on day 3 via a reroll (PeekOffer(day: 3, skipChoices: 1)), not the base offer -
    /// discovered by brute-force probing PeekOffer against this exact Normal/Pies/Heat 0 setup, not
    /// hand-picked. Without the flag it must NOT match; with it, it must.
    /// </summary>
    [Fact(Skip = "Reroll search is disabled on the site (abandoned); expectations were derived on the pre-1.6 card pool and have not been re-derived.")]
    public void AllowRerollPerDayFindsAMatchOnlyReachableByRerolling()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);
        const int rerollDay = 3;
        const int rerollOnlyCardId = -1289628495; // "Roast Potato"

        var requestNoReroll = new SeedSearchRequest(
            settingPackId, setup, new Dictionary<int, TargetMatcher> { [rerollDay] = new TargetMatcher.ExactCard(rerollOnlyCardId) }, Tier: 0,
            Alphabet: "b", Length: 4, TotalToCheck: 1);
        var requestWithReroll = requestNoReroll with { AllowRerollPerDay = true };

        Assert.Empty(RunSearch(repo, requestNoReroll));
        Assert.Equal(new HashSet<string> { "bbbb" }, RunSearch(repo, requestWithReroll));
    }

    /// <summary>
    /// ResolveCardPaths' equivalent of the test above - the reroll day comes back Rerolled: true and
    /// every other day in the path Rerolled: false.
    /// </summary>
    [Fact(Skip = "Reroll search is disabled on the site (abandoned); expectations were derived on the pre-1.6 card pool and have not been re-derived.")]
    public void ResolveCardPathsReportsWhichDayWasRerolled()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);
        const int rerollDay = 3;
        const int rerollOnlyCardId = -1289628495; // "Roast Potato"

        var paths = SeedSearcher.ResolveCardPaths(
            repo, new Seed("bbbb"), settingPackId, setup, new Dictionary<int, TargetMatcher> { [rerollDay] = new TargetMatcher.ExactCard(rerollOnlyCardId) },
            new List<TargetMatcher>(), rerollDay, tier: 0, allowRerollPerDay: true, maxPaths: 3);

        Assert.NotEmpty(paths);
        var path = paths[0];
        var rerollEntry = Assert.Single(path, entry => entry.CardId == rerollOnlyCardId);
        Assert.Equal(rerollDay, rerollEntry.Day);
        Assert.True(rerollEntry.Rerolled);
        Assert.All(path.Where(e => e.Day != rerollDay), entry => Assert.False(entry.Rerolled));
    }

    /// <summary>
    /// Regression test for the run-wide-cumulative-RerollIndex bug (see
    /// CardDrawSimulatorGroundTruthTests.MatchesRealMultiRerollCapture and SeedSearchRequest's
    /// AllowRerollPerDay doc comment): before the fix, Walk/Backtrack hardcoded skipChoices: 1 for
    /// every reroll, so a search for a card only offered by the WRONG skip_choices=1 on day 5 (real
    /// day-5 reroll is skip_choices=2, since seed "bbbbvw7" banquet-hall/Pies/Heat1 already used a
    /// reroll on day 3) would have false-positive matched. "Exclusive" is exactly that card - real
    /// skip_choices=2 offers Affordable/Charming (same as the base offer) on day 5, never Exclusive.
    /// </summary>
    [Fact(Skip = "Reroll search is disabled on the site (abandoned); expectations were derived on the pre-1.6 card pool and have not been re-derived.")]
    public void MultiRerollDoesNotFalsePositiveOnStaleSkipChoices()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("banquet-hall");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 1, startingUnlockId: 1989028383);
        const int allYouCanEatId = -347199069;
        const int exclusiveId = -1323758054; // only offered by the WRONG (pre-fix) skip_choices=1
        const int charmingId = 1293847744; // genuinely offered on day 5 (base offer, and real reroll)

        var falsePositiveTargets = new Dictionary<int, TargetMatcher> { [3] = new TargetMatcher.ExactCard(allYouCanEatId), [5] = new TargetMatcher.ExactCard(exclusiveId) };
        var realTargets = new Dictionary<int, TargetMatcher> { [3] = new TargetMatcher.ExactCard(allYouCanEatId), [5] = new TargetMatcher.ExactCard(charmingId) };

        var falsePositivePaths = SeedSearcher.ResolveCardPaths(
            repo, new Seed("bbbbvw7"), settingPackId, setup, falsePositiveTargets,
            new List<TargetMatcher>(), maxDay: 5, tier: 0, allowRerollPerDay: true, maxPaths: 3);
        Assert.Empty(falsePositivePaths);

        var realPaths = SeedSearcher.ResolveCardPaths(
            repo, new Seed("bbbbvw7"), settingPackId, setup, realTargets,
            new List<TargetMatcher>(), maxDay: 5, tier: 0, allowRerollPerDay: true, maxPaths: 3);
        Assert.NotEmpty(realPaths);
    }

    // DishType 3 = Side (see Engine.Data.DishTypeCatalog). Over the "bd"-alphabet/length-3 space (Normal/
    // Pies/Heat 0, PlateUp 1.6 pool, asset-order composite packs - engine verified against the clean game
    // capture), directly probing each seed's offers via CardDrawSimulator (always taking Unlock1) found:
    // only "bbb" (Corn on the Cob) and "bdb" (Broccoli) offer a Side card on day 6; across days 0-15 "bbb",
    // "bdb", "bdd" (Mashed Potato d12), "dbb" (Brussel Sprouts d12), "dbd" (Onion Rings d9) and "ddd"
    // (Roast Potato d9) each offer at least one Side card; "bbd" and "ddb" never do.
    private const int SideDishType = 3;
    private const int SideDay = 6;

    [Fact]
    public void FixedDayClassTarget_MatchesAnyCardOfThatClass()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        const string alphabet = "bd";
        const int length = 3;
        var totalToCheck = (long)Math.Pow(alphabet.Length, length);

        var request = new SeedSearchRequest(
            settingPackId, setup, new Dictionary<int, TargetMatcher> { [SideDay] = new TargetMatcher.AnyOfClass(SideDishType) },
            Tier: 0, alphabet, length, totalToCheck);

        var actualMatches = RunSearch(repo, request);

        var expected = MatchesByTryingEveryPick(repo, settingPackId, setup, alphabet, length, SideDay, picks =>
            picks.Any(p => p.Day == SideDay && IsSide(repo, p.CardId)));
        Assert.NotEmpty(expected);
        Assert.Equal(expected, actualMatches);
    }

    [Fact]
    public void LooseClassTarget_MatchesEverySeedWhereAnyMatchingCardIsObtainedByTheHorizon()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        const string alphabet = "bd";
        const int length = 3;
        var totalToCheck = (long)Math.Pow(alphabet.Length, length);
        const int horizon = 15;

        var request = new SeedSearchRequest(
            settingPackId, setup, new Dictionary<int, TargetMatcher>(), Tier: 0, alphabet, length, totalToCheck,
            FlexibleTargets: new List<TargetMatcher> { new TargetMatcher.AnyOfClass(SideDishType) }, FlexibleHorizon: horizon);

        var actualMatches = RunSearch(repo, request);

        var expected = MatchesByTryingEveryPick(repo, settingPackId, setup, alphabet, length, horizon, picks =>
            picks.Any(p => IsSide(repo, p.CardId)));
        Assert.NotEmpty(expected);
        Assert.Equal(expected, actualMatches);
    }

    // The test that actually exercises the List-not-HashSet structural fix (see
    // SeedSearchRequest.FlexibleTargets' doc comment): two identical AnyOfClass(Side) entries must
    // require TWO distinct Side cards to be obtained, not collapse into one requirement the way a
    // HashSet<TargetMatcher> would if two equal-by-value records deduped. The expectation comes from an
    // independent sequential simulation (ComputeFlexibleMatchesSequentially) over "bd"^5, not hand-picked;
    // the test also asserts that set is non-empty AND strictly smaller than the single-Side match set,
    // so it can't pass vacuously.
    [Fact]
    public void LooseClassTargetRepeats_RequireDistinctMatchingCardsEach()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        const string alphabet = "bd";
        const int length = 5;
        var totalToCheck = (long)Math.Pow(alphabet.Length, length);
        const int horizon = 15;
        var noDayTargets = new Dictionary<int, TargetMatcher>();
        var twoSides = new List<TargetMatcher> { new TargetMatcher.AnyOfClass(SideDishType), new TargetMatcher.AnyOfClass(SideDishType) };

        var expectedOne = MatchesByTryingEveryPick(repo, settingPackId, setup, alphabet, length, horizon, picks =>
            picks.Count(p => IsSide(repo, p.CardId)) >= 1);
        var expectedTwo = MatchesByTryingEveryPick(repo, settingPackId, setup, alphabet, length, horizon, picks =>
            picks.Count(p => IsSide(repo, p.CardId)) >= 2);
        Assert.NotEmpty(expectedTwo);
        Assert.True(expectedTwo.Count < expectedOne.Count, "two-Side requirement must be strictly narrower than one-Side");

        var actualTwo = RunSearch(repo, new SeedSearchRequest(
            settingPackId, setup, noDayTargets, Tier: 0, alphabet, length, totalToCheck, FlexibleTargets: twoSides, FlexibleHorizon: horizon));

        Assert.Equal(expectedTwo, actualTwo);
    }

    [Fact]
    public void MixesAFixedExactCardTargetAndALooseClassTargetInTheSameSearch()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        const string alphabet = "bd";
        const int length = 3;
        var totalToCheck = (long)Math.Pow(alphabet.Length, length);
        const int horizon = 15;

        // TargetCardId ("Vegetable Pies") on day 3 alone matches only "dbb" (1.6 pool; see
        // FindsExactlyTheSameMatchesAsAnIndependentSequentialSimulation's ComputeMatchesSequentially
        // for the exact-card baseline), and "dbb" also obtains a Side card by day 15 (Brussel Sprouts d12).
        var request = new SeedSearchRequest(
            settingPackId, setup, new Dictionary<int, TargetMatcher> { [TargetDay] = new TargetMatcher.ExactCard(TargetCardId) },
            Tier: 0, alphabet, length, totalToCheck,
            FlexibleTargets: new List<TargetMatcher> { new TargetMatcher.AnyOfClass(SideDishType) }, FlexibleHorizon: horizon);

        var actualMatches = RunSearch(repo, request);

        Assert.Equal(new HashSet<string> { "dbb" }, actualMatches);
    }

    [Fact]
    public void ResolveCardPathsReportsTheConcreteCardAClassTargetActuallyResolvedTo()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        // "bbb" offers a Side card on day 6 (Corn on the Cob), see the probe notes above.
        var dayTargets = new Dictionary<int, TargetMatcher> { [SideDay] = new TargetMatcher.AnyOfClass(SideDishType) };

        var paths = SeedSearcher.ResolveCardPaths(
            repo, new Seed("bbb"), settingPackId, setup, dayTargets, new List<TargetMatcher>(), SideDay,
            tier: 0, allowRerollPerDay: false, maxPaths: 3);

        Assert.NotEmpty(paths);
        var path = paths[0];
        var targetEntry = Assert.Single(path, entry => entry.Day == SideDay);
        Assert.NotNull(targetEntry.CardId);
        Assert.Equal(SideDishType, repo.GetUnlock(targetEntry.CardId!.Value).DishType);
    }

    // Guards the exact int/long overflow pitfall IntValue-space search depends on: `1 << 32` (int)
    // silently wraps to 0, so the crossover threshold must be computed as a `long`.
    [Theory]
    [InlineData(4294967295L, false)] // 2^32 - 1: string space still cheaper (or equal)
    [InlineData(4294967296L, false)] // exactly 2^32: equal cost, not strictly cheaper - stays in string mode
    [InlineData(4294967297L, true)]  // 2^32 + 1: string space is now the larger one
    public void ShouldUseIntValueSpace_CrossesOverExactlyAtTheFixedIntValueSpaceSize(long totalToCheck, bool expected)
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);
        var request = new SeedSearchRequest(settingPackId, setup, new Dictionary<int, TargetMatcher>(), Tier: 0, Seed.FriendlyCharacters, Length: 8, totalToCheck);

        Assert.Equal(expected, SeedSearcher.ShouldUseIntValueSpace(request));
    }

    // The actual risk IntValue-space search mode introduces: does a Seed built via the raw-int fast
    // path (Seed.FromIntValue, used inside the IntValue-mode sweep) behave identically, for every
    // downstream consumer, to an ordinary string-backed Seed with the same hash? Everything in the
    // engine only ever reads .IntValue off a Seed (confirmed by inspection), so this exercises the
    // real consumer (CardDrawSimulator) across a full multi-day walk rather than just comparing the
    // two Seeds' IntValue properties in isolation.
    [Fact]
    public void SeedFromIntValue_ProducesIdenticalCardDrawsToAStringBackedSeedWithTheSameHash()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        var stringSeed = new Seed("bdghjmqr");
        var intSeed = Seed.FromIntValue(stringSeed.IntValue);
        Assert.Equal(stringSeed.IntValue, intSeed.IntValue);

        var stringSim = new CardDrawSimulator(repo, stringSeed, settingPackId, new ResolvedRunSetup(new HashSet<int>(setup.InitiallyOwnedIds), setup.BonusPackIds));
        var intSim = new CardDrawSimulator(repo, intSeed, settingPackId, new ResolvedRunSetup(new HashSet<int>(setup.InitiallyOwnedIds), setup.BonusPackIds));

        for (var day = 1; day <= 15; day++)
        {
            var fromString = stringSim.SimulateDay(day, offered => offered.Unlock1Id);
            var fromInt = intSim.SimulateDay(day, offered => offered.Unlock1Id);
            Assert.Equal(fromString.Unlock1Id, fromInt.Unlock1Id);
            Assert.Equal(fromString.Unlock2Id, fromInt.Unlock2Id);
        }
    }

    /// <summary>
    /// Proves MapSizes is a real AND-condition, not silently ignored - mirrors
    /// OtFriendlyNarrowsMatchesToASubsetIncludingAKnownGoodSeed's structure. Doesn't hardcode which
    /// size "vqrj" resolves to (that's an implementation detail of the real pool/RNG) - instead reads
    /// it directly via LayoutSeed and filters on whatever it turns out to be, then independently
    /// re-derives every surviving match's size the same way to confirm the filter is exact, not just
    /// "narrower".
    /// </summary>
    [Fact]
    public void MapSizeNarrowsMatchesToASubsetSharingTheSameResolvedSize()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);

        const string alphabet = "vqrjg";
        const int length = 4;
        var totalToCheck = (long)Math.Pow(alphabet.Length, length);

        Assert.True(LayoutSeed.TryGetSize(LayoutSeed.LayoutIdFromSeed(new Seed("vqrj")), out var targetSize));

        var withoutFilter = new SeedSearchRequest(settingPackId, setup, new Dictionary<int, TargetMatcher>(), Tier: 0, alphabet, length, totalToCheck);
        var withFilter = withoutFilter with { SettingSlug = "normal", MapSizes = new HashSet<LayoutSeed.LayoutSize> { targetSize } };

        var allMatches = RunSearch(repo, withoutFilter);
        var sizeMatches = RunSearch(repo, withFilter);

        Assert.Equal(totalToCheck, allMatches.Count); // no day targets - everyone matches trivially
        Assert.True(sizeMatches.Count < allMatches.Count);
        Assert.Subset(allMatches, sizeMatches);
        Assert.Contains("vqrj", sizeMatches);
        Assert.All(sizeMatches, seed =>
        {
            Assert.True(LayoutSeed.TryGetSize(LayoutSeed.LayoutIdFromSeed(new Seed(seed)), out var actualSize));
            Assert.Equal(targetSize, actualSize);
        });
    }

    /// <summary>
    /// A setting with its own ForceLayoutId (banquet-hall) never matches any requested size - its
    /// layout is never one of the 5 pool IDs LayoutSeed.TryGetSize knows about. Requesting every
    /// known size still finds nothing, proving this isn't just "the wrong size was picked."
    /// </summary>
    [Fact]
    public void MapSizeNeverMatchesASettingThatForcesItsOwnLayout()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);
        var allSizes = new HashSet<LayoutSeed.LayoutSize>(Enum.GetValues<LayoutSeed.LayoutSize>());

        const string alphabet = "vqrjg";
        const int length = 4;
        var totalToCheck = (long)Math.Pow(alphabet.Length, length);

        var request = new SeedSearchRequest(
            settingPackId, setup, new Dictionary<int, TargetMatcher>(), Tier: 0, alphabet, length, totalToCheck,
            SettingSlug: "banquet-hall", MapSizes: allSizes);

        Assert.Empty(RunSearch(repo, request));
    }

    [Fact]
    public void Search_MapSizesWithoutSettingSlug_Throws()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);
        var request = new SeedSearchRequest(
            repo.ResolveUnlockPackId("normal"), setup, new Dictionary<int, TargetMatcher>(), Tier: 0,
            Alphabet: "vqrj", Length: 1, TotalToCheck: 4,
            MapSizes: new HashSet<LayoutSeed.LayoutSize> { LayoutSeed.LayoutSize.Diner }, SettingSlug: null);

        Assert.Throws<ArgumentException>(() => SeedSearcher.Search(
            repo, request, maxDegreeOfParallelism: 1, matchCap: 1,
            onMatch: (_, _) => { }, onProgress: _ => { }, cancellationToken: CancellationToken.None));
    }

    /// <summary>TryResolveMapSize is the shared primitive both the filter and SearchJobManager's per-match display tag rely on.</summary>
    [Fact]
    public void TryResolveMapSize_MatchesLayoutSeedDirectlyAndFailsForAForcedLayoutSetting()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));

        foreach (var seedString in new[] { "vqrj", "gggg", "bbbb" })
        {
            var seed = new Seed(seedString);
            var expectedResolved = LayoutSeed.TryGetSize(LayoutSeed.LayoutIdFromSeed(seed), out var expectedSize);
            var actualResolved = SeedSearcher.TryResolveMapSize(repo, seed, "normal", out var actualSize);

            Assert.Equal(expectedResolved, actualResolved);
            if (expectedResolved)
            {
                Assert.Equal(expectedSize, actualSize);
            }
        }

        Assert.False(SeedSearcher.TryResolveMapSize(repo, new Seed("vqrj"), "banquet-hall", out _));
    }

    private static HashSet<string> RunSearch(GameDataRepository repo, SeedSearchRequest request) =>
        RunSearchWithOtFriendlyTags(repo, request).Keys.ToHashSet();

    private static Dictionary<string, bool> RunSearchWithOtFriendlyTags(GameDataRepository repo, SeedSearchRequest request)
    {
        var actualMatches = new Dictionary<string, bool>();
        var matchLock = new object();

        SeedSearcher.Search(
            repo,
            request,
            maxDegreeOfParallelism: -1,
            matchCap: long.MaxValue,
            onMatch: (seed, otFriendly) =>
            {
                lock (matchLock)
                {
                    actualMatches[seed] = otFriendly;
                }
            },
            onProgress: _ => { },
            cancellationToken: CancellationToken.None);

        return actualMatches;
    }

    // Mirrors SeedSearcher's private Walk/Matches greedy flexible-target policy independently (days
    // 0..horizon, fixed targets take priority, then whichever offered slot still needs picking up -
    // Unlock1Id preferred - else the same Unlock1Id filler fallback) - pins the intended matching
    // behavior explicitly so a future refactor of the engine's own implementation can't silently
    // drift without a test noticing.
    private static HashSet<string> ComputeFlexibleMatchesSequentially(
        GameDataRepository repo, int settingPackId, ResolvedRunSetup setup, string alphabet, int length, long totalToCheck,
        IReadOnlyDictionary<int, TargetMatcher> dayTargets, IReadOnlyList<TargetMatcher> flexibleTargets, int horizon)
    {
        var matches = new HashSet<string>();
        for (var i = 0L; i < totalToCheck; i++)
        {
            var seedString = IndexToSeedString(i, alphabet, length);
            var freshSetup = new ResolvedRunSetup(new HashSet<int>(setup.InitiallyOwnedIds), setup.BonusPackIds);
            var sim = new CardDrawSimulator(repo, new Seed(seedString), settingPackId, freshSetup);
            var remaining = new List<TargetMatcher>(flexibleTargets);
            var fixedMismatch = false;

            for (var day = 0; day <= horizon; day++)
            {
                var fixedTarget = dayTargets.TryGetValue(day, out var t) ? t : (TargetMatcher?)null;
                var result = sim.SimulateDay(day, offered =>
                {
                    if (fixedTarget is { } ft)
                    {
                        if (offered.Unlock1Id is int fid1 && ft.Matches(repo.GetUnlock(fid1)))
                        {
                            return offered.Unlock1Id;
                        }

                        return offered.Unlock2Id is int fid2 && ft.Matches(repo.GetUnlock(fid2)) ? offered.Unlock2Id : offered.Unlock1Id;
                    }

                    if (offered.Unlock1Id is int u1)
                    {
                        var idx1 = remaining.FindIndex(m => m.Matches(repo.GetUnlock(u1)));
                        if (idx1 >= 0)
                        {
                            remaining.RemoveAt(idx1);
                            return u1;
                        }
                    }

                    if (offered.Unlock2Id is int u2)
                    {
                        var idx2 = remaining.FindIndex(m => m.Matches(repo.GetUnlock(u2)));
                        if (idx2 >= 0)
                        {
                            remaining.RemoveAt(idx2);
                            return u2;
                        }
                    }

                    return offered.Unlock1Id;
                });

                if (fixedTarget is { } f &&
                    !(result.Unlock1Id is int rid1 && f.Matches(repo.GetUnlock(rid1))) &&
                    !(result.Unlock2Id is int rid2 && f.Matches(repo.GetUnlock(rid2))))
                {
                    fixedMismatch = true;
                    break;
                }
            }

            if (!fixedMismatch && remaining.Count == 0)
            {
                matches.Add(seedString);
            }
        }

        return matches;
    }

    private static HashSet<string> ComputeMatchesSequentially(
        GameDataRepository repo, int settingPackId, ResolvedRunSetup setup, string alphabet, int length, long totalToCheck)
    {
        var matches = new HashSet<string>();
        for (var i = 0L; i < totalToCheck; i++)
        {
            var seedString = IndexToSeedString(i, alphabet, length);
            var freshSetup = new ResolvedRunSetup(new HashSet<int>(setup.InitiallyOwnedIds), setup.BonusPackIds);
            var sim = new CardDrawSimulator(repo, new Seed(seedString), settingPackId, freshSetup);

            CardDayResult? targetResult = null;
            for (var day = 1; day <= TargetDay; day++)
            {
                var result = sim.SimulateDay(day, offered =>
                    day == TargetDay && (offered.Unlock1Id == TargetCardId || offered.Unlock2Id == TargetCardId)
                        ? TargetCardId
                        : offered.Unlock1Id);
                if (day == TargetDay)
                {
                    targetResult = result;
                }
            }

            if (targetResult is { } r && (r.Unlock1Id == TargetCardId || r.Unlock2Id == TargetCardId))
            {
                matches.Add(seedString);
            }
        }

        return matches;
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

    // ---- Two card popups on one night (Turbo / Upton Abbey with heat 2+, nights 1-2) ----

    private const int StrawberryTrifleId = 284612652;
    private const int VegetablePiesId = -1802123036;

    [Fact]
    public void TwoTargetsOnOneNightMatchTheSeedsWhereBothPopupsOfferThem()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveCardSchedulePackId("turbo")!.Value;
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 2, startingUnlockId: repo.ResolveCardScheduleStartingUnlockId("turbo"));
        const string alphabet = "bdghjmqr";
        const int length = 4;
        var total = (long)Math.Pow(alphabet.Length, length);

        var expected = MatchesByTryingEveryPick(repo, settingPackId, setup, alphabet, length, 2, picks =>
            picks.Any(p => p == (2, StrawberryTrifleId)) && picks.Any(p => p == (2, VegetablePiesId)));

        Assert.NotEmpty(expected);

        var request = new SeedSearchRequest(
            settingPackId, setup, new Dictionary<int, TargetMatcher> { [2] = new TargetMatcher.ExactCard(StrawberryTrifleId) }, Tier: 0, alphabet, length, total,
            SecondaryDayTargets: new Dictionary<int, IReadOnlyList<TargetMatcher>> { [2] = [new TargetMatcher.ExactCard(VegetablePiesId)] });
        var actual = RunSearch(repo, request);

        // The searcher dedups seeds that hash identically, so compare by hash.
        var eh = expected.Select(x => new Seed(x).IntValue).ToHashSet(); var ah = actual.Select(x => new Seed(x).IntValue).ToHashSet();
        Assert.True(eh.SetEquals(ah), $"onlyExpected={string.Join(",", expected.Where(x => !ah.Contains(new Seed(x).IntValue)).Take(5))} onlyActual={string.Join(",", actual.Where(x => !eh.Contains(new Seed(x).IntValue)).Take(5))} counts {eh.Count}/{ah.Count}");
    }

    [Fact]
    public void ResolveCardPathsReportsBothCardsOfATwoPopupNight()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveCardSchedulePackId("turbo")!.Value;
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 2, startingUnlockId: repo.ResolveCardScheduleStartingUnlockId("turbo"));

        // Find a seed that satisfies both pins, then ask for its card path.
        var targets = new Dictionary<int, TargetMatcher> { [2] = new TargetMatcher.ExactCard(StrawberryTrifleId) };
        var secondary = new Dictionary<int, IReadOnlyList<TargetMatcher>> { [2] = [new TargetMatcher.ExactCard(VegetablePiesId)] };
        var found = RunSearch(repo, new SeedSearchRequest(settingPackId, setup, targets, Tier: 0, "bdgh", 4, 256, SecondaryDayTargets: secondary));
        Assert.NotEmpty(found);

        var paths = SeedSearcher.ResolveCardPaths(
            repo, new Seed(found.First()), settingPackId, setup, targets, new List<TargetMatcher>(), maxDay: 2, tier: 0,
            allowRerollPerDay: false, maxPaths: 3, secondaryDayTargets: secondary);

        Assert.NotEmpty(paths);
        var day2 = paths[0].Where(e => e.Day == 2).Select(e => e.CardId!.Value).ToList();
        Assert.Equal(2, day2.Count); // one entry per popup of the night
        Assert.Equal(new[] { StrawberryTrifleId, VegetablePiesId }.OrderBy(x => x), day2.OrderBy(x => x));
    }

    [Fact]
    public void ASecondTargetOnTheSameNightIsRejectedWhereOnlyOnePopupCanHappen()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveUnlockPackId("normal");
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: null);
        var ok = SeedSearcher.TrySplitDayTargets(
            repo, [(3, new TargetMatcher.ExactCard(1)), (3, new TargetMatcher.ExactCard(2))], setup, settingPackId, 0, out _, out _, out var error);
        Assert.False(ok);
        Assert.Contains("only offers one card", error);
    }

    // Copy Desk Meta with no card targets: the shops of days 1, 2 and 4 still see whatever was picked those nights.
    [Fact]
    public void CopyDeskMetaWithNoTargetsTriesPicksUpToDayFour()
    {
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var settingPackId = repo.ResolveCardSchedulePackId("autumn-rush")!.Value;
        var setup = RunSetup.Resolve(repo, PiesId, subOptionChoice: null, heatLevel: 0, startingUnlockId: repo.ResolveCardScheduleStartingUnlockId("autumn-rush"));
        const string alphabet = "bdgh";
        const int length = 4;

        var expected = new HashSet<string>();
        for (var i = 0L; i < 256; i++)
        {
            var seed = IndexToSeedString(i, alphabet, length);
            var friendly = MatchesByTryingEveryPick(repo, settingPackId, setup, alphabet, length, 4, picks => OtFriendlyChecker.Matches(
                repo, new Seed(seed), "normal", ownedCardIds: setup.InitiallyOwnedIds,
                ownedCardsByDay: day => [.. setup.InitiallyOwnedIds, .. picks.Where(p => p.Day <= day).Select(p => p.CardId)]), onlySeed: seed);
            expected.UnionWith(friendly);
        }

        var request = new SeedSearchRequest(
            settingPackId, setup, new Dictionary<int, TargetMatcher>(), Tier: 0, alphabet, length, 256, OtFriendly: true, SettingSlug: "normal");
        var actual = RunSearch(repo, request);

        Assert.NotEmpty(expected);
        Assert.Equal(expected.Select(x => new Seed(x).IntValue).ToHashSet(), actual.Select(x => new Seed(x).IntValue).ToHashSet());

        foreach (var seed in actual)
        {
            var path = SeedSearcher.ResolveCardPaths(
                repo, new Seed(seed), settingPackId, setup, new Dictionary<int, TargetMatcher>(), [], 0, 0, false, 1,
                otFriendly: true, settingSlug: "normal").Single();
            Assert.Equal(4, path.Max(p => p.Day));
        }
    }

    private static bool IsSide(GameDataRepository repo, int cardId) => repo.GetUnlock(cardId).DishType == SideDishType;

    /// <summary>
    /// Independent reference for the search: runs the simulator once for every combination of first/second card up to
    /// <paramref name="lastDay"/> and keeps the seeds where any one combination's picks satisfy <paramref name="wanted"/>.
    /// </summary>
    private static HashSet<string> MatchesByTryingEveryPick(
        GameDataRepository repo, int settingPackId, ResolvedRunSetup setup, string alphabet, int length, int lastDay,
        Func<List<(int Day, int CardId)>, bool> wanted, string? onlySeed = null)
    {
        var result = new HashSet<string>();
        for (var i = 0L; i < (long)Math.Pow(alphabet.Length, length); i++)
        {
            var seed = IndexToSeedString(i, alphabet, length);
            if (onlySeed is not null && seed != onlySeed)
            {
                continue;
            }

            var choices = new List<int>(); // 0 = first card, 1 = second, one entry per two-card popup
            while (true)
            {
                var sim = new CardDrawSimulator(repo, new Seed(seed), settingPackId, new ResolvedRunSetup([.. setup.InitiallyOwnedIds], setup.BonusPackIds));
                var picks = new List<(int Day, int CardId)>();
                var used = 0;
                for (var day = 0; day <= lastDay; day++)
                {
                    sim.SimulateNight(day, (_, offered) =>
                    {
                        var pick = offered.Unlock1Id!.Value;
                        if (offered.Unlock2Id is int second && second != pick)
                        {
                            if (used == choices.Count)
                            {
                                choices.Add(0);
                            }

                            pick = choices[used++] == 0 ? pick : second;
                        }

                        picks.Add((day, pick));
                        return pick;
                    });
                }

                if (wanted(picks))
                {
                    result.Add(seed);
                    break;
                }

                // Next combination, like counting in binary; a later popup list is rebuilt from the changed pick on.
                choices.RemoveRange(used, choices.Count - used);
                while (choices.Count > 0 && choices[^1] == 1)
                {
                    choices.RemoveAt(choices.Count - 1);
                }

                if (choices.Count == 0)
                {
                    break;
                }

                choices[^1] = 1;
            }
        }

        return result;
    }
}
