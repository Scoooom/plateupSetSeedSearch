using System.Numerics;
using PlateUpSeedTools.Engine.Cards;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Layouts;
using PlateUpSeedTools.Engine.Seeding;
using PlateUpSeedTools.Engine.Shop;

namespace PlateUpSeedTools.Cli;

/// <summary>
/// `search` CLI verb - brute-forces seeds (from the game's own generation alphabet, see
/// Seed.FriendlyCharacters/Seed.Generate) for ones where a chosen starting dish + heat level produces
/// specific cards on specific days. The actual seed-space loop lives in
/// PlateUpSeedTools.Engine.Cards.SeedSearcher, shared with the web search job manager - this file is
/// just CLI arg parsing/output around it. The underlying card-draw RNG port is ground-truth-verified
/// for the base schedule (Heat 0) and for Heat 2 + a franchise-tier-1 continuation (see
/// game-domain-knowledge.md's "Ground-truth VERIFIED" section and CardDrawSimulatorGroundTruthTests)
/// - other heat levels, non-Normal settings' packs, and the same-night multi-pack collision case
/// (point 5 below) remain best-effort/untested.
///
/// Matching policy (a real modeling decision, not just an implementation detail - see
/// game-domain-knowledge.md's CardDrawSimulator notes): on a target day, the simulated player accepts
/// the target card if it's offered in EITHER slot (the real game always offers a two-card choice, see
/// "genuinely a choice between TWO cards"); on every other day, the simulated player always accepts
/// whichever card is in the first slot (Unlock1) if anything is offered. This is a deliberate,
/// documented default for a single deterministic simulation path, not a game rule - a different
/// non-target-day policy could theoretically produce different downstream results since accepted
/// cards affect later nights' candidate filtering.
/// </summary>
public static class SearchCommand
{
    public static int Run(string[] args, string dataRoot)
    {
        var options = ParseOptions(args);
        if (options is null)
        {
            return 1;
        }

        var repo = new GameDataRepository(dataRoot);

        RestaurantSettingData setting;
        try
        {
            setting = repo.GetSetting(options.SettingSlug);
        }
        catch (KeyNotFoundException)
        {
            Console.WriteLine($"Unknown setting '{options.SettingSlug}'. Known: {string.Join(", ", repo.ListSettings().Select(s => s.Slug))}");
            return 1;
        }

        var mapSizes = new HashSet<LayoutSeed.LayoutSize>();
        if (options.MapSizeNames.Count > 0)
        {
            if (setting.ForceLayoutId is not null)
            {
                Console.WriteLine($"--map-size doesn't apply to '{setting.DisplayName}' - it always uses its own fixed layout, not the shared size pool.");
                return 1;
            }

            foreach (var name in options.MapSizeNames)
            {
                if (!Enum.TryParse<LayoutSeed.LayoutSize>(name, ignoreCase: true, out var size))
                {
                    Console.WriteLine($"Unknown map size '{name}'. Valid: {string.Join(", ", Enum.GetNames<LayoutSeed.LayoutSize>())}");
                    return 1;
                }

                mapSizes.Add(size);
            }
        }

        AchievementPreset.Entry? achievementPreset = null;
        if (!string.IsNullOrEmpty(options.AchievementPreset))
        {
            achievementPreset = AchievementPreset.TryResolve(options.AchievementPreset);
            if (achievementPreset is null)
            {
                Console.WriteLine($"Unknown achievement preset '{options.AchievementPreset}'. Known: {string.Join(", ", AchievementPreset.All.Select(e => e.Slug))}");
                return 1;
            }
        }

        if (!TryResolveUnlockByName(repo, options.DishName, "dish", out var dish))
        {
            return 1;
        }

        if (dish.HasSubOptions && options.SubOptionChoice is null)
        {
            var opt1 = repo.GetUnlock(dish.OptionCard1Id!.Value).Name;
            var opt2 = repo.GetUnlock(dish.OptionCard2Id!.Value).Name;
            Console.WriteLine($"'{dish.Name}' has sub-options - pass --sub-option 1 or 2. 1) {opt1}   2) {opt2}");
            return 1;
        }

        var targetNames = new List<(int Day, string Name)>();
        var fixedTargets = new List<(int Day, TargetMatcher Matcher)>();
        foreach (var (day, cardName) in options.DayTargets)
        {
            if (!TryResolveUnlockByName(repo, cardName, "card", out var card))
            {
                return 1;
            }

            targetNames.Add((day, card.Name));
            fixedTargets.Add((day, new TargetMatcher.ExactCard(card.Id)));
        }

        foreach (var (day, className) in options.DayClassTargets)
        {
            if (!DishTypeCatalog.TryParseName(className, out var dishType))
            {
                Console.WriteLine($"Unknown dish class '{className}'. Valid: {string.Join(", ", DishTypeCatalog.Names.Values)}");
                return 1;
            }

            targetNames.Add((day, $"Any {DishTypeCatalog.Names[dishType]}"));
            fixedTargets.Add((day, new TargetMatcher.AnyOfClass(dishType)));
        }

        var flexibleTargetNames = new List<string>();
        var flexibleTargets = new List<TargetMatcher>();
        foreach (var cardName in options.AnyDayCardNames)
        {
            if (!TryResolveUnlockByName(repo, cardName, "card", out var card))
            {
                return 1;
            }

            flexibleTargetNames.Add(card.Name);
            flexibleTargets.Add(new TargetMatcher.ExactCard(card.Id));
        }

        foreach (var className in options.AnyDayClassNames)
        {
            if (!DishTypeCatalog.TryParseName(className, out var dishType))
            {
                Console.WriteLine($"Unknown dish class '{className}'. Valid: {string.Join(", ", DishTypeCatalog.Names.Values)}");
                return 1;
            }

            flexibleTargetNames.Add($"Any {DishTypeCatalog.Names[dishType]}");
            flexibleTargets.Add(new TargetMatcher.AnyOfClass(dishType));
        }

        // Class targets can't participate in this check - we don't know in advance which concrete
        // card a class target will resolve to - so only exact-card targets are checked here. See
        // TargetMatcher.cs / UnlockPackEvaluator.HasBlockedByConflict's scope.
        var exactCardIds = new HashSet<int>(fixedTargets.Select(t => t.Matcher).Concat(flexibleTargets).OfType<TargetMatcher.ExactCard>().Select(m => m.CardId));
        if (UnlockPackEvaluator.HasBlockedByConflict(repo, exactCardIds, out var conflict))
        {
            Console.WriteLine($"'{repo.GetUnlock(conflict.CardId).Name}' and '{repo.GetUnlock(conflict.BlockedById).Name}' can never coexist (BlockedBy) - this target set can never be satisfied.");
            return 1;
        }

        var franchiseCarryoverIds = new List<int>();
        foreach (var cardName in options.FranchiseCardNames)
        {
            if (!TryResolveUnlockByName(repo, cardName, "franchise card", out var card))
            {
                return 1;
            }

            franchiseCarryoverIds.Add(card.Id);
        }

        // Same Requires/BlockedBy/cumulative-copy consistency check the web UI's franchise-candidate
        // dropdown and its own StartSearch backstop use - the CLI has no interactive dropdown to
        // filter this during typing, so it needs this explicit check here instead. See
        // UnlockPackEvaluator.IsValidCarryoverPick's doc comment for what "valid" means, including
        // the cumulative lower-copy prerequisite for repeatable cards like "Variety" (independent of
        // --tier - a repeatable card's numbered suffix is an occurrence count, not a franchise tier).
        var franchiseIdSet = new HashSet<int>(franchiseCarryoverIds);
        foreach (var id in franchiseCarryoverIds)
        {
            var otherIds = new HashSet<int>(franchiseIdSet);
            otherIds.Remove(id);
            var candidate = repo.GetUnlock(id);
            if (!UnlockPackEvaluator.IsValidCarryoverPick(repo, candidate, otherIds, options.Tier))
            {
                var missingLowerCopies = UnlockNameResolver.GetRepeatableCardSiblings(repo, candidate)
                    .Where(s => s.MinimumFranchiseTier < candidate.MinimumFranchiseTier && !otherIds.Contains(s.Id))
                    .OrderBy(s => s.MinimumFranchiseTier)
                    .Select(s => $"{s.Name} (copy {s.MinimumFranchiseTier + 1})")
                    .ToList();
                Console.WriteLine(missingLowerCopies.Count > 0
                    ? $"'{candidate.Name} (copy {candidate.MinimumFranchiseTier + 1})' also needs its earlier copies listed: {string.Join(", ", missingLowerCopies)}."
                    : $"'{candidate.Name}' isn't a valid franchise-carryover pick given the rest of the selection and tier {options.Tier}.");
                return 1;
            }
        }

        int settingPackId;
        try
        {
            settingPackId = repo.ResolveCardSchedulePackId(options.CardPack) ?? repo.ResolveUnlockPackId(options.SettingSlug);
        }
        catch (KeyNotFoundException ex)
        {
            Console.WriteLine(ex.Message);
            Console.WriteLine($"Known card schedules: {string.Join(", ", repo.ListCardSchedules().Select(s => s.Slug))}");
            return 1;
        }

        var startingUnlockId = string.IsNullOrEmpty(options.CardPack)
            ? setting.StartingUnlockId
            : repo.ResolveCardScheduleStartingUnlockId(options.CardPack);
        var setup = RunSetup.Resolve(repo, dish.Id, options.SubOptionChoice, options.HeatLevel, startingUnlockId, franchiseCarryoverIds);

        var spaceSize = BigInteger.Pow(options.Alphabet.Length, options.Length);
        var totalToCheck = options.Limit is long l ? Math.Min(l, (long)BigInteger.Min(spaceSize, long.MaxValue)) : (long)BigInteger.Min(spaceSize, long.MaxValue);

        if (!options.MatchesOnly)
        {
            Console.WriteLine($"Setting: {setting.DisplayName}  Dish: {dish.Name}  Heat: {options.HeatLevel}  Tier: {options.Tier}");
            if (franchiseCarryoverIds.Count > 0)
            {
                Console.WriteLine($"Franchise carryover: {string.Join(", ", options.FranchiseCardNames)}");
            }

            var targetSummary = targetNames.OrderBy(t => t.Day).Select(t => $"d{t.Day}={t.Name}")
                .Concat(flexibleTargetNames.Select(n => $"{n} (any day, by day 15)"));
            Console.WriteLine($"Targets: {string.Join(", ", targetSummary)}");
            Console.WriteLine($"Searching {options.Alphabet.Length}^{options.Length} = {spaceSize:N0} seed(s) (checking {totalToCheck:N0})...");
        }

        if (!ShopSeasons.TryParse(options.Season, out var shopSeason))
        {
            Console.WriteLine($"Unknown --season '{options.Season}' - use normal, halloween or christmas.");
            return 1;
        }

        if ((options.OtFriendly || achievementPreset is not null) && options.Season is null)
        {
            Console.WriteLine($"Note: no --season given, assuming normal. The game's shop pool follows the PLAYER's date (today is {ShopSeasons.NameOf(ShopSeasons.FromDate(DateTime.Now))}); pass --season to match.");
        }

        if (!SeedSearcher.TrySplitDayTargets(repo, fixedTargets, setup, settingPackId, options.Tier, out var dayTargets, out var secondaryDayTargets, out var splitError))
        {
            Console.WriteLine(splitError);
            return 1;
        }

        var request = new SeedSearchRequest(
            settingPackId, setup, dayTargets, options.Tier, options.Alphabet, options.Length, totalToCheck, options.ExcludedSeeds, flexibleTargets,
            SecondaryDayTargets: secondaryDayTargets, SettingSlug: options.SettingSlug, OtFriendly: options.OtFriendly, AllowRerollPerDay: options.AllowRerollPerDay,
            MapSizes: mapSizes.Count > 0 ? mapSizes : null, RequiredShopApplianceIds: achievementPreset?.ApplianceIds, ShopSeason: shopSeason);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var matchCount = 0;
        var matchLock = new object();
        var checkedCount = 0L;

        if (!options.MatchesOnly && options.ExcludedSeeds.Count > 0)
        {
            Console.WriteLine($"Excluding {options.ExcludedSeeds.Count:N0} previously-found seed(s).");
        }

        var result = SeedSearcher.Search(
            repo,
            request,
            maxDegreeOfParallelism: -1, // CLI keeps today's unbounded, single-user-machine behavior.
            matchCap: options.MaxResults,
            onMatch: (seedString, otFriendly) =>
            {
                lock (matchLock)
                {
                    matchCount++;
                    if (options.MatchesOnly)
                    {
                        Console.WriteLine(seedString);
                        return;
                    }

                    var sizeTag = SeedSearcher.TryResolveMapSize(repo, new Seed(seedString), options.SettingSlug, out var size) ? $" [{size}]" : "";
                    Console.WriteLine($"MATCH: {seedString}{(otFriendly ? " [OT]" : "")}{sizeTag}");
                }
            },
            onProgress: count => checkedCount = count,
            cancellationToken: CancellationToken.None);

        stopwatch.Stop();
        if (options.MatchesOnly)
        {
            return 0;
        }

        var seedsPerSecond = checkedCount / Math.Max(stopwatch.Elapsed.TotalSeconds, 0.001);
        Console.WriteLine($"Checked {checkedCount:N0} seed(s) in {stopwatch.Elapsed.TotalSeconds:N1}s ({seedsPerSecond:N0} seeds/sec) - {matchCount} distinct match(es).");
        if (result.MatchCapReached)
        {
            Console.WriteLine($"Stopped after reaching the {options.MaxResults:N0}-match cap - raise --max-results (up to {SeedSearcher.MaxMatchCap}), or --exclude-seed the known hits and rerun to find more.");
        }

        PrintEquivalentSeeds(result.EquivalentSeeds);

        return 0;
    }

    // How many "<representative> = <equivalents>" lines to print before collapsing the rest into a
    // single "... and N more" line - the full data is still in the search result, this is just to
    // keep a collision-dense search's console output readable.
    private const int MaxEquivalentSummaryLines = 20;

    private static void PrintEquivalentSeeds(IReadOnlyDictionary<string, SeedEquivalents> equivalents)
    {
        if (equivalents.Count == 0)
        {
            return;
        }

        Console.WriteLine();
        Console.WriteLine($"Note: {equivalents.Count} matched seed(s) have equivalent seed strings that hash to the");
        Console.WriteLine("same value (identical game - layout and cards). Only one per group is listed above.");
        var shown = 0;
        foreach (var (representative, eq) in equivalents.OrderBy(e => e.Key, StringComparer.Ordinal))
        {
            if (shown++ == MaxEquivalentSummaryLines)
            {
                Console.WriteLine($"  ... and {equivalents.Count - MaxEquivalentSummaryLines} more");
                break;
            }

            var sample = string.Join(", ", eq.Sample);
            var extra = eq.Count > eq.Sample.Count ? $", +{eq.Count - eq.Sample.Count} more" : "";
            Console.WriteLine($"  {representative}  =  {sample}{extra}");
        }
    }

    private static bool TryResolveUnlockByName(GameDataRepository repo, string name, string label, out UnlockData unlock)
    {
        var lookup = UnlockNameResolver.TryResolveByName(repo, name);
        if (lookup.Unlock is not null)
        {
            unlock = lookup.Unlock;
            return true;
        }

        Console.WriteLine(UnlockNameResolver.BuildAmbiguousOrUnknownErrorMessage(label, name, lookup));
        unlock = null!;
        return false;
    }

    private sealed class Options
    {
        public required string SettingSlug { get; init; }
        public required string DishName { get; init; }
        public int? SubOptionChoice { get; init; }
        public int HeatLevel { get; init; }
        public int Tier { get; init; }
        public required List<string> FranchiseCardNames { get; init; }
        public required List<(int Day, string Card)> DayTargets { get; init; }
        public required List<(int Day, string Class)> DayClassTargets { get; init; }
        public required List<string> AnyDayCardNames { get; init; }
        public required List<string> AnyDayClassNames { get; init; }
        public required string Alphabet { get; init; }
        public required int Length { get; init; }
        public long? Limit { get; init; }
        public required long MaxResults { get; init; }
        public required IReadOnlySet<string> ExcludedSeeds { get; init; }
        public bool MatchesOnly { get; init; }
        public string? CardPack { get; init; }
        public bool OtFriendly { get; init; }
        public string? Season { get; init; }
        public bool AllowRerollPerDay { get; init; }
        public required List<string> MapSizeNames { get; init; }
        public string? AchievementPreset { get; init; }
    }

    // Same default/bounds the web UI uses (see SeedSearcher.MinMatchCap/MaxMatchCap) - a genuine
    // product rule per the project plan, not a web-only limit. Unlike the web UI, which rejects an
    // out-of-range value, the CLI silently clamps --max-results into [1, 500]: it's a scripting tool
    // where a stray `--max-results 999999` should just run capped, not hard-fail.
    private const long DefaultMaxResults = SeedSearcher.DefaultMatchCap;

    private static Options? ParseOptions(string[] args)
    {
        string? settingSlug = null;
        string? dishName = null;
        int? subOption = null;
        var heat = 0;
        var tier = 0;
        var franchiseCardNames = new List<string>();
        var dayTargets = new List<(int Day, string Card)>();
        var dayClassTargets = new List<(int Day, string Class)>();
        var anyDayCardNames = new List<string>();
        var anyDayClassNames = new List<string>();
        var alphabet = Seed.FriendlyCharacters;
        var length = 4;
        long? limit = null;
        var maxResults = DefaultMaxResults;
        var excludedSeeds = new HashSet<string>(StringComparer.Ordinal);
        var matchesOnly = false;
        string? cardPack = null;
        var otFriendly = false;
        string? season = null;
        var allowRerollPerDay = false;
        var mapSizeNames = new List<string>();
        string? achievementPreset = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--setting" when i + 1 < args.Length:
                    settingSlug = args[++i];
                    break;
                case "--dish" when i + 1 < args.Length:
                    dishName = args[++i];
                    break;
                case "--sub-option" when i + 1 < args.Length:
                    subOption = int.Parse(args[++i]);
                    break;
                case "--heat" when i + 1 < args.Length:
                    heat = int.Parse(args[++i]);
                    break;
                case "--tier" when i + 1 < args.Length:
                    tier = int.Parse(args[++i]);
                    break;
                case "--franchise-card" when i + 1 < args.Length:
                    franchiseCardNames.Add(args[++i]);
                    break;
                case "--day" when i + 1 < args.Length:
                    var raw = args[++i];
                    var parts = raw.Split('=', 2);
                    if (parts.Length != 2 || !int.TryParse(parts[0], out var day) || day > SeedSearcher.MaxTargetDay)
                    {
                        Console.WriteLine($"Invalid --day value '{raw}' - expected <day>=<card name> (day 15 at most), e.g. --day 3=\"Second Bite\"");
                        return null;
                    }

                    dayTargets.Add((day, parts[1]));
                    break;
                case "--day-class" when i + 1 < args.Length:
                    var rawClass = args[++i];
                    var classParts = rawClass.Split('=', 2);
                    if (classParts.Length != 2 || !int.TryParse(classParts[0], out var classDay) || classDay > SeedSearcher.MaxTargetDay)
                    {
                        Console.WriteLine($"Invalid --day-class value '{rawClass}' - expected <day>=<class name> (day 15 at most), e.g. --day-class 3=Side");
                        return null;
                    }

                    dayClassTargets.Add((classDay, classParts[1]));
                    break;
                case "--any-day-card" when i + 1 < args.Length:
                    anyDayCardNames.Add(args[++i]);
                    break;
                case "--any-day-class" when i + 1 < args.Length:
                    anyDayClassNames.Add(args[++i]);
                    break;
                case "--alphabet" when i + 1 < args.Length:
                    alphabet = args[++i];
                    break;
                case "--length" when i + 1 < args.Length:
                    length = int.Parse(args[++i]);
                    break;
                case "--limit" when i + 1 < args.Length:
                    limit = long.Parse(args[++i]);
                    break;
                case "--max-results" when i + 1 < args.Length:
                    maxResults = Math.Clamp(long.Parse(args[++i]), SeedSearcher.MinMatchCap, SeedSearcher.MaxMatchCap);
                    break;
                case "--exclude-seed" when i + 1 < args.Length:
                    excludedSeeds.Add(args[++i].ToLowerInvariant());
                    break;
                case "--exclude-seeds-file" when i + 1 < args.Length:
                    var excludeFilePath = args[++i];
                    foreach (var line in File.ReadAllLines(excludeFilePath))
                    {
                        var trimmed = line.Trim();
                        if (trimmed.Length > 0)
                        {
                            excludedSeeds.Add(trimmed.ToLowerInvariant());
                        }
                    }

                    break;
                case "--matches-only":
                    matchesOnly = true;
                    break;
                case "--card-pack" when i + 1 < args.Length:
                    cardPack = args[++i];
                    break;
                case "--ot-friendly":
                    otFriendly = true;
                    break;
                case "--season" when i + 1 < args.Length:
                    season = args[++i];
                    break;
                case "--map-size" when i + 1 < args.Length:
                    mapSizeNames.Add(args[++i]);
                    break;
                case "--achievement" when i + 1 < args.Length:
                    achievementPreset = args[++i];
                    break;
                case "--reroll-per-day":
                    // Reroll temporarily disabled (known-buggy skipChoices mechanic) - see
                    // SearchEndpoints. Accepted but inert so existing scripts don't hard-fail.
                    Console.Error.WriteLine("--reroll-per-day is temporarily disabled (known-buggy) - ignoring.");
                    break;
                default:
                    Console.WriteLine($"Unknown or incomplete argument '{args[i]}'");
                    return null;
            }
        }

        if (settingSlug is null || dishName is null ||
            (dayTargets.Count == 0 && dayClassTargets.Count == 0 && anyDayCardNames.Count == 0 && anyDayClassNames.Count == 0 && !otFriendly && mapSizeNames.Count == 0 && achievementPreset is null))
        {
            Console.WriteLine("Usage: search --setting <slug> --dish <name> [--sub-option 1|2] [--heat <n>]");
            Console.WriteLine("              [--tier <n>] [--franchise-card <name> ...]");
            Console.WriteLine("              [--day <n>=<card name> ...] [--any-day-card <card name> ...]");
            Console.WriteLine("              [--day-class <n>=<class name> ...] [--any-day-class <class name> ...] [--ot-friendly]");
            Console.WriteLine("              [--map-size <name> ...] [--achievement <slug>] [--season normal|halloween|christmas]");
            Console.WriteLine("              [--reroll-per-day (temporarily disabled)]");
            Console.WriteLine("              [--alphabet <chars>] [--length <n>] [--limit <n>] [--max-results <n>]");
            Console.WriteLine();
            Console.WriteLine("--day pins a card to an exact day; --any-day-card (repeatable) only requires the card be");
            Console.WriteLine("obtained by day 15, in any order - combine both freely in the same search. --day-class/");
            Console.WriteLine("--any-day-class are the same but match ANY card of a dish class instead of one exact card");
            Console.WriteLine($"(e.g. --day-class 3=Side matches whichever Side dish is offered day 3). Valid classes:");
            Console.WriteLine($"{string.Join(", ", DishTypeCatalog.Names.Values)}. Repeatable, including duplicates of the");
            Console.WriteLine("same class (e.g. two --any-day-class Side). A day can't have both --day and --day-class.");
            Console.WriteLine("At least one of --day/--day-class/--any-day-card/--any-day-class/--ot-friendly/--map-size/--achievement is required.");
            Console.WriteLine($"--achievement <slug> restricts to seeds where the named achievement's enabling shop appliances");
            Console.WriteLine("are each reachable by day 15 (not necessarily the same day) - an additional AND-condition, or");
            Console.WriteLine("usable alone. This only checks the appliances are obtainable, not the in-game action itself.");
            Console.WriteLine($"Known: {string.Join(", ", AchievementPreset.All.Select(e => $"{e.Slug} ({e.DisplayName})"))}");
            Console.WriteLine("--ot-friendly restricts to seeds where days 1, 2, and 4 offer Research Desks - an");
            Console.WriteLine("additional AND-condition layered onto any --day/--any-day-card targets, or usable alone.");
            Console.WriteLine("--map-size <name> (repeatable) restricts to seeds whose layout resolves to one of the named");
            Console.WriteLine($"sizes ({string.Join(", ", Enum.GetNames<LayoutSeed.LayoutSize>())}) - only applies to a setting with");
            Console.WriteLine("no forced layout (currently just 'normal'); an additional AND-condition, or usable alone.");
            Console.WriteLine("Matched seeds gain a [<Size>] suffix in MATCH output showing their resolved layout size.");
            Console.WriteLine("--reroll-per-day (Bay Leaves 1-reroll-per-night mechanic) is TEMPORARILY DISABLED - a");
            Console.WriteLine("known-buggy skipChoices mechanic; the flag is accepted but ignored for now.");
            Console.WriteLine("Matched seeds gain a [OT] suffix in MATCH output when they're also OT-Friendly");
            Console.WriteLine("(tagged on every match, independent of --ot-friendly).");
            Console.WriteLine($"--max-results caps how many matches are found before stopping early (default {DefaultMaxResults},");
            Console.WriteLine($"same as the web UI's cap) - silently clamped into {SeedSearcher.MinMatchCap}..{SeedSearcher.MaxMatchCap}.");
            Console.WriteLine("--tier/--franchise-card model continuing an existing franchise save into this run");
            Console.WriteLine("(BeginRestaurant.cs copies the prior run's cards onto the new one) - --tier is the");
            Console.WriteLine("franchise tier of that prior save (0 for a fresh, non-franchise run), and each");
            Console.WriteLine("--franchise-card names one card already owned from it. See");
            Console.WriteLine("CardDrawSimulatorGroundTruthTests.MatchesRealFranchiseCapture for a real example.");
            Console.WriteLine("Some franchise cards can be taken more than once across separate franchise cycles (e.g.");
            Console.WriteLine("\"Variety\") - qualify which occurrence with \"Name (copy N)\", e.g. --franchise-card");
            Console.WriteLine("\"Variety (copy 2)\"; the copy number is unrelated to --tier (it's just the Nth time you've");
            Console.WriteLine("taken that specific card). Each copy also requires every earlier copy of the same card to");
            Console.WriteLine("be listed too (copies are taken in order).");
            Console.WriteLine("--exclude-seed <seed> (repeatable) / --exclude-seeds-file <path> skip already-found seeds");
            Console.WriteLine("so a rerun surfaces new matches instead of the same ones. Exclusion is by seed hash, so");
            Console.WriteLine("excluding any one seed also excludes every other seed string that resolves to the same");
            Console.WriteLine("game. --matches-only prints just the MATCH seed strings (no header/summary lines, one per");
            Console.WriteLine("distinct game), suitable for piping into a future --exclude-seeds-file.");
            Console.WriteLine("--card-pack <slug> overrides which pack drives card draws, independent of --setting (e.g.");
            Console.WriteLine("'turbo' for Turbo's every-day schedule) - see the 'card-packs' list below. Defaults to the");
            Console.WriteLine("chosen setting's own pack (normal schedule for every currently-extracted setting).");
            return null;
        }

        return new Options
        {
            SettingSlug = settingSlug,
            DishName = dishName,
            SubOptionChoice = subOption,
            HeatLevel = heat,
            Tier = tier,
            FranchiseCardNames = franchiseCardNames,
            DayTargets = dayTargets,
            DayClassTargets = dayClassTargets,
            AnyDayCardNames = anyDayCardNames,
            AnyDayClassNames = anyDayClassNames,
            Alphabet = alphabet,
            Length = length,
            Limit = limit,
            MaxResults = maxResults,
            ExcludedSeeds = excludedSeeds,
            MatchesOnly = matchesOnly,
            CardPack = cardPack,
            OtFriendly = otFriendly,
            Season = season,
            AllowRerollPerDay = allowRerollPerDay,
            MapSizeNames = mapSizeNames,
            AchievementPreset = achievementPreset,
        };
    }
}
