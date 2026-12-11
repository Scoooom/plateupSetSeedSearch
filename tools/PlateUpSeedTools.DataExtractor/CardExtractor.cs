using System.Text.Json;

namespace PlateUpSeedTools.DataExtractor;

/// <summary>
/// Extracts starting-dish / heat-level / card-draw data (data/cards/*.json) for the seed-search
/// feature - see docs/game-domain-knowledge.md's "Starting dish / heat / card-draw RNG" section for
/// the full mechanics this mirrors, and its "Odin partial-field-read technique" note for why the
/// ModularUnlockPack details below are a hand-curated table rather than generically parsed.
/// </summary>
public static class CardExtractor
{
    // Every Unlock-derived asset (Dish + UnlockCard) shares this exact field signature - same
    // "identify by field signature, not filename or script guid" approach as RestaurantSetting
    // (see game-domain-knowledge.md's "do not trust a shared m_Script guid" note). Confirmed 261
    // matches across the whole asset tree.
    private static readonly string[] UnlockSignatureFields = ["IsUnlockable", "HasSubOptions", "UnlockGroup", "CardType"];

    /// <summary>Extracts every Unlock-derived asset (Dish + UnlockCard) to data/cards/unlocks.json.</summary>
    public static void ExtractUnlocks(GuidResolver resolver, string assetsRoot, string outputRoot)
    {
        var cardsDir = Path.Combine(outputRoot, "cards");
        Directory.CreateDirectory(cardsDir);

        var (graphRequires, graphBlockedBy, graphMenuPhases) = BuildUnlockGraphRelationships(resolver, assetsRoot);

        var unlocks = new List<object>();
        foreach (var assetPath in Directory.EnumerateFiles(assetsRoot, "*.asset", SearchOption.AllDirectories))
        {
            if (!HasUnlockSignature(assetPath))
            {
                continue;
            }

            var guid = TryReadMetaGuid(assetPath);
            if (guid is null)
            {
                continue;
            }

            AssetYamlReader reader;
            try
            {
                reader = AssetYamlReader.Load(assetPath, guid);
            }
            catch
            {
                continue;
            }

            unlocks.Add(ExtractUnlock(resolver, reader, graphRequires, graphBlockedBy, graphMenuPhases));
        }

        var jsonOptions = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(Path.Combine(cardsDir, "unlocks.json"), JsonSerializer.Serialize(unlocks, jsonOptions));
        Console.WriteLine($"  Extracted {unlocks.Count} Unlock-derived asset(s) to cards/unlocks.json");
    }

    private static object ExtractUnlock(
        GuidResolver resolver, AssetYamlReader reader,
        Dictionary<int, List<int>> graphRequires, Dictionary<int, List<int>> graphBlockedBy, Dictionary<int, List<int>> graphMenuPhases)
    {
        var isDish = reader.TryScalar("Difficulty", out _);
        var hasSubOptions = reader.Bool("HasSubOptions");
        var id = reader.Int("ID");

        // Requires/BlockedBy/menu-phase-per-dish are NOT reliably on the Unlock's own asset fields -
        // HardcodedRequirements/HardcodedBlockers/ResultingMenuItems are near-always empty in practice
        // (confirmed: 2026-08-10, a user's real-gameplay report that "family-locked" cards like
        // "Burger Toppings" and DishType.Main dishes were being offered when they shouldn't be led to
        // finding the REAL source - a separate KitchenEditor.UnlockGraph node-graph asset per dish
        // family (Burger Unlock.asset, Steak Unlocks.asset, etc., all referenced from GameData.asset's
        // UnlockGraphs list), populated into Unlock.Requires/BlockedBy/Dish.UnlocksMenuItems at game
        // startup via UnlockGraph.AddData - see game-domain-knowledge.md's "Card draw RNG" section for
        // the full trace). BuildUnlockGraphRelationships extracts that graph data generically (same
        // xNode format as LayoutGraph, no hand-curation needed unlike packs.json). Union'd with the
        // plain per-asset fields since a few base dishes (e.g. those pickable at run start, not needing
        // graph-based prerequisite wiring) DO have ResultingMenuItems populated directly.
        var hardcodedRequires = reader.ReferenceList("HardcodedRequirements").Select(g => ResolveReferencedId(resolver, g));
        var hardcodedBlockedBy = reader.ReferenceList("HardcodedBlockers").Select(g => ResolveReferencedId(resolver, g));
        var plainMenuPhases = isDish ? reader.ScalarListField("ResultingMenuItems", "Phase") : [];

        var requiresIds = hardcodedRequires.Where(x => x is not null).Select(x => x!.Value).Concat(graphRequires.GetValueOrDefault(id, [])).Distinct().ToList();
        var blockedByIds = hardcodedBlockedBy.Where(x => x is not null).Select(x => x!.Value).Concat(graphBlockedBy.GetValueOrDefault(id, [])).Distinct().ToList();
        var menuPhases = plainMenuPhases.Concat(graphMenuPhases.GetValueOrDefault(id, [])).Distinct().ToList();

        return new
        {
            id,
            name = ResolveEnglishDisplayNameOrFallback(resolver, reader),
            kind = isDish ? "Dish" : "UnlockCard",
            unlockGroup = reader.Int("UnlockGroup"),
            cardType = reader.Int("CardType"),
            isUnlockable = reader.Bool("IsUnlockable"),
            hasSubOptions,
            optionCard1Id = hasSubOptions ? ResolveReferencedId(resolver, reader.Reference("OptionCard1")) : null,
            optionCard2Id = hasSubOptions ? ResolveReferencedId(resolver, reader.Reference("OptionCard2")) : null,
            minimumFranchiseTier = reader.Int("MinimumFranchiseTier"),
            isSpecificFranchiseTier = reader.Bool("IsSpecificFranchiseTier"),
            blocksAllOtherFood = reader.Bool("BlocksAllOtherFood"),
            allowedFoodIds = reader.ReferenceList("AllowedFoods").Select(g => ResolveReferencedId(resolver, g)).ToList(),
            requiresIds,
            blockedByIds,
            heatCardDisplayedNumber = reader.Int("HeatCardDisplayedNumber"),
            dishType = isDish ? reader.Int("Type") : (int?)null,
            // MenuPhase values this dish provides (FilterBasic/UnlockSelectorMenuPhase need this - e.g.
            // "is this a Starter/Side dish", "does the player already own a Main dish").
            menuPhases = isDish ? menuPhases : null,
        };
    }

    /// <summary>
    /// Walks every KitchenEditor.UnlockGraph asset referenced from GameData.asset's UnlockGraphs list
    /// (one per dish family - Burger Unlock.asset, Steak Unlocks.asset, Pie Unlocks.asset, etc., 15 as
    /// of last extraction) and reconstructs the Requires/BlockedBy/menu-phase relationships
    /// UnlockGraph.AddData builds at runtime (RestaurantMode's GameDataConstructor.BuildGameData calls
    /// `unlockGraph.AddData(this)` for each, which does `unlock.Requires.Add(...)` from
    /// UnlockReferenceNode "Prerequisites"/"Blockers" port connections, and
    /// `dish.UnlocksMenuItems.Add(...)` from AddMenuItem nodes connected via their "UnlockedBy" port).
    /// Same xNode graph format as LayoutGraph (AssetYamlReader.Ports() already handles it generically)
    /// - unlike packs.json, this needs no hand-curation, every graph is parsed the same way.
    /// </summary>
    private static (Dictionary<int, List<int>> Requires, Dictionary<int, List<int>> BlockedBy, Dictionary<int, List<int>> MenuPhases)
        BuildUnlockGraphRelationships(GuidResolver resolver, string assetsRoot)
    {
        var requires = new Dictionary<int, List<int>>();
        var blockedBy = new Dictionary<int, List<int>>();
        var menuPhases = new Dictionary<int, List<int>>();

        static void Add(Dictionary<int, List<int>> map, int key, int value)
        {
            if (!map.TryGetValue(key, out var list))
            {
                map[key] = list = [];
            }

            list.Add(value);
        }

        var gameDataPath = FindAssetByName(assetsRoot, "GameData.asset");
        var gameDataGuid = TryReadMetaGuid(gameDataPath) ?? throw new InvalidOperationException($"No guid for {gameDataPath}");
        var gameData = AssetYamlReader.Load(gameDataPath, gameDataGuid);
        var graphGuids = gameData.ReferenceList("UnlockGraphs");

        foreach (var graphGuid in graphGuids)
        {
            if (!resolver.TryResolve(graphGuid, out var graphPath))
            {
                continue;
            }

            var graph = AssetYamlReader.Load(graphPath, graphGuid);
            var nodeGuids = graph.ReferenceList("nodes");

            var nodeReaders = new Dictionary<string, AssetYamlReader>();
            var nodeToUnlockId = new Dictionary<string, int>();

            // Pass 1: load every node, and for UnlockReferenceNodes (identified by having a
            // "Prerequisites" port, per UnlockReferenceNode.cs), resolve Item -> the referenced
            // Unlock's numeric ID.
            foreach (var nodeGuid in nodeGuids)
            {
                if (!resolver.TryResolve(nodeGuid, out var nodePath))
                {
                    continue;
                }

                AssetYamlReader node;
                try
                {
                    node = AssetYamlReader.Load(nodePath, nodeGuid);
                }
                catch
                {
                    continue;
                }

                nodeReaders[nodeGuid] = node;
                var ports = node.Ports();
                if (!ports.ContainsKey("Prerequisites"))
                {
                    continue;
                }

                var itemGuid = node.Reference("Item");
                if (itemGuid is null || !resolver.TryResolve(itemGuid, out var itemPath))
                {
                    continue;
                }

                try
                {
                    nodeToUnlockId[nodeGuid] = AssetYamlReader.Load(itemPath, itemGuid).Int("ID");
                }
                catch
                {
                    // Not every ReferenceNode<T>'s Item resolves to something with a plain ID field
                    // (e.g. a broken/unset reference) - skip, matches SettingExtractor's tolerance for
                    // orphaned graph nodes elsewhere.
                }
            }

            // Pass 2: for each UnlockReferenceNode, its "Prerequisites"/"Blockers" input port
            // connections point at the OTHER UnlockReferenceNodes it requires/is blocked by.
            foreach (var (nodeGuid, unlockId) in nodeToUnlockId)
            {
                var ports = nodeReaders[nodeGuid].Ports();
                if (ports.TryGetValue("Prerequisites", out var prereqConns))
                {
                    foreach (var (_, remoteGuid) in prereqConns)
                    {
                        if (nodeToUnlockId.TryGetValue(remoteGuid, out var reqId))
                        {
                            Add(requires, unlockId, reqId);
                        }
                    }
                }

                if (ports.TryGetValue("Blockers", out var blockConns))
                {
                    foreach (var (_, remoteGuid) in blockConns)
                    {
                        if (nodeToUnlockId.TryGetValue(remoteGuid, out var blockId))
                        {
                            Add(blockedBy, unlockId, blockId);
                        }
                    }
                }
            }

            // Pass 3: AddMenuItem nodes (identified by having an "UnlockedBy" port, per
            // AddMenuItem.cs) record a MenuPhase on whichever UnlockReferenceNode's "Unlocks" output
            // feeds their "UnlockedBy" input - that's the dish this menu item (and phase) belongs to.
            foreach (var (nodeGuid, node) in nodeReaders)
            {
                var ports = node.Ports();
                if (!ports.ContainsKey("UnlockedBy") || !node.TryScalar("Phase", out var phaseStr) || !int.TryParse(phaseStr, out var phase))
                {
                    continue;
                }

                if (!ports.TryGetValue("UnlockedBy", out var sourceConns))
                {
                    continue;
                }

                foreach (var (remotePortName, remoteGuid) in sourceConns)
                {
                    if (remotePortName == "Unlocks" && nodeToUnlockId.TryGetValue(remoteGuid, out var dishUnlockId))
                    {
                        Add(menuPhases, dishUnlockId, phase);
                    }
                }
            }
        }

        return (requires, blockedBy, menuPhases);
    }

    /// <summary>Extracts the default 15 heat + 3 chill card ladder to data/cards/heat-levels.json.</summary>
    public static void ExtractHeatLevels(GuidResolver resolver, string assetsRoot, string outputRoot)
    {
        var path = FindAssetByName(assetsRoot, "Heat Levels - Default.asset");
        var guid = TryReadMetaGuid(path) ?? throw new InvalidOperationException($"No guid for {path}");
        var reader = AssetYamlReader.Load(path, guid);

        // Cards[0..14] then ChillCards[0..2], in that order, via ReferencedUnityObjects - see
        // game-domain-knowledge.md's Heat Levels table for how this index layout was confirmed.
        var refGuids = reader.ReferencedUnityObjectGuids();
        var heatCardIds = refGuids.Take(15).Select(g => ResolveReferencedId(resolver, g)).ToList();
        var chillCardIds = refGuids.Skip(15).Take(3).Select(g => ResolveReferencedId(resolver, g)).ToList();

        var data = new { heatCardIds, chillCardIds };
        var jsonOptions = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(Path.Combine(outputRoot, "cards", "heat-levels.json"), JsonSerializer.Serialize(data, jsonOptions));
        Console.WriteLine($"  Extracted heat ladder ({heatCardIds.Count} heat + {chillCardIds.Count} chill) to cards/heat-levels.json");
    }

    /// <summary>
    /// Writes data/cards/packs.json - the UnlockPack graph (Default Composite Pack, March/June/
    /// Halloween/Autumn/January/Christmas/February Packs, and their sub-packs, plus the two known
    /// heat-bonus packs). Composite packs' Packs list is plain YAML (extracted generically below);
    /// ModularUnlockPack internals (Filter/Sorters/ConditionalOptions) live inside an Odin-serialized
    /// blob with no object references to walk, so this is a hand-curated table decoded via the Odin
    /// partial-field-read technique documented in game-domain-knowledge.md, not a generic parse -
    /// extend this table (not a generic decoder) if a new setting needs a pack not listed here.
    ///
    /// `santa-workshop`'s Christmas Pack and `february`'s February Pack (real in-game name
    /// "Romantic") are both decoded and wired up - each has a "forced special card" sub-pack
    /// (`Christmas Special Card`/`February Special Card`, both `UnlockSelectorForcedCard`+
    /// `UnlockSetFixed` forced-single-card selectors - see UnlockPackEvaluator.CandidateSource).
    /// The two are byte-identical in shape (empty Sorters, Day=0 condition, same Filter flags) but
    /// NOT in sub-pack try-order: Christmas Special Card is tried FIRST in its composite, February
    /// Special Card LAST - confirmed from each asset directly, not assumed symmetric.
    /// </summary>
    public static void WritePacksFile(GuidResolver resolver, string assetsRoot, string outputRoot)
    {
        int FindId(string assetName)
        {
            var path = FindAssetByName(assetsRoot, assetName);
            var guid = TryReadMetaGuid(path) ?? throw new InvalidOperationException($"No guid for {path}");
            return AssetYamlReader.Load(path, guid).Int("ID");
        }

        var franchiseId = FindId("Franchise Cards Pack.asset");
        var normalId = FindId("Normal Cards Pack.asset");
        var themeId = FindId("Theme Cards Pack.asset");
        var marchCardsId = FindId("March Cards.asset");
        var defaultCompositeId = FindId("Default Composite Pack.asset");
        var marchPackId = FindId("March Pack.asset");
        var heat2PackId = FindId("Heat - Food Card After Day 2 Pack.asset");
        var heat10PackId = FindId("Heat - Starter Or Dessert Pack.asset");

        // Session (card-pack coverage): decoded by cross-checking the Odin partial-read technique
        // against the 6 already-known packs above byte-for-byte before trusting it on new ones (see
        // game-domain-knowledge.md's card-pack-coverage section for the full writeup, including the
        // Heat10 filter fix below).
        var junePackId = FindId("June Pack.asset");
        var juneCardsId = FindId("June Cards.asset");
        var halloweenPackId = FindId("Halloween Pack.asset");
        var halloweenCardsId = FindId("Halloween Cards.asset");
        var autumnPackId = FindId("Autumn Pack.asset");
        var autumnDishCardsId = FindId("Autumn Dish Cards.asset");
        var januaryPackId = FindId("January Pack.asset");
        var januaryCardsId = FindId("January Cards.asset");

        // EncourageCard.Cards targets for Autumn Dish Cards / January Cards - see
        // StandardEncourageCard's doc comment. Resolved from ReferencedUnityObjects the same way as
        // every other cross-asset reference here, not a new technique.
        var turkeyBaseId = FindId("Turkey Base_0.asset");
        var nutRoastBaseId = FindId("Nut Roast Base_0.asset");
        var dumplingsId = FindId("Dumplings_0.asset");
        var mandarinId = FindId("Mandarin.asset");
        var bambooId = FindId("Bamboo.asset");
        // January Cards' asset references FOUR cards, not three (Dumplings_0, Mandarin, Bamboo AND
        // "Stir Fry - Base_1"); the first decode missed the fourth. Found from a real 1.6 sweep: a Lake
        // run (Salad start) only matched once Stir Fry was added to the encourage list.
        var stirFryBaseId = FindId("Stir Fry - Base_1.asset");

        // santa-workshop's Christmas Pack, decoded (previously URGENT/blocking - see
        // project-history.md and game-domain-knowledge.md's "Christmas Special Card" notes for the
        // full byte-level decode writeup, including validating the field-read technique against
        // three already-known Day values first). Christmas Special Card is a "forcedCard" selector
        // (a new selector kind, see UnlockPackEvaluator.CandidateSource) whose Sets is a
        // UnlockSetFixed pointing at exactly one card, "Christmas - Conveyors" - resolved the same
        // way pack IDs are (Unlock assets have a plain top-level ID field too).
        var christmasPackId = FindId("Christmas Pack.asset");
        var christmasSpecialCardId = FindId("Christmas Special Card.asset");
        var christmasConveyorsId = FindId("Christmas - Conveyors.asset");

        // February Pack, decoded the same way immediately after (same "forcedCard" selector shape,
        // byte-identical Filter/empty-Sorters/Day=0 structure to Christmas Special Card - see
        // February Special Card's own doc comment below for the one real difference: its sub-pack
        // TRY ORDER in the composite is different, confirmed by reading the asset directly rather
        // than assumed from Christmas's pattern).
        var februaryPackId = FindId("February Pack.asset");
        var februarySpecialCardId = FindId("February Special Card.asset");
        var couplesId = FindId("Couples.asset");

        // Upton Abbey's pack (PlateUp 1.6), decoded the same way (UTF-16LE field scan of the Odin
        // blobs). Composite try-order read from the asset's Packs list: Franchise, Theme-on-Day-5,
        // Sides, Mains. Sides/Mains are byte-identical siblings (selector groupChoice 1/1, regular,
        // DayInterval=2, DayMin=1, DayMax/TierRequired=-1, Sorters=[Shuffle, Priority(0.5,
        // requirements=true, groups [6], dishTypes [1,2])] - i.e. StandardPriority(0.5) - and
        // FilterBasic with AllowBaseDishes=true) differing only in DayOffset (Sides 1, Mains 0 -
        // so they alternate) and their new-in-1.6 FilterByDish AllowIfOnList=true type list:
        // Sides = [Extra 2, Side 3, Starter 4, Dessert 5], Mains = [Main 1, Base 0]. Theme-on-Day-5
        // is a forcedCard (UnlockSetFixed -> "Upton Theme - Refined") on Once Day=5 with EMPTY Filter
        // and Sorters lists (no FilterBasic class name appears in its blob at all), modeled as an
        // all-ignore filter + omitted sorterPriority (no RNG draws), same as Christmas Special Card.
        // PlateUp 1.6: Theme Cards Pack's Sets changed from UnlockSetAutomatic (every unlock) to an
        // UnlockSetFixed of exactly these four theme cards (byte-verified; the 1.5 blob had no
        // referenced objects). See UnlockPackData.FixedCandidateIds.
        var themeFixedIds = new[] { FindId("Affordable.asset"), FindId("Charming.asset"), FindId("Exclusive.asset"), FindId("Formal.asset") };
        var uptonPackId = FindId("Upton Card Pack.asset");
        var uptonDay5Id = FindId("Upton Theme on Day 5.asset");
        var uptonSidesId = FindId("Upton Cards - Sides.asset");
        var uptonMainsId = FindId("Upton Cards - Mains.asset");
        var uptonRefinedId = FindId("Upton Theme - Refined.asset");

        // Default UnlockSorterPriority config shared by most packs: PriorityProbability=0.5,
        // PrioritiseRequirements=true, Groups=[6], DishTypes=[1,2] - byte-verified directly from the
        // raw Odin blob (session 2026-09-28, chasing a real day-9 Autumn/Turkey/franchise-tier-1
        // divergence). Groups/DishTypes were PREVIOUSLY assumed empty ("pending ground-truth
        // confirmation") - a real bug, since Groups=[6]/DishTypes=[1,2] are NOT empty for
        // Franchise/Normal/Theme/Autumn Dish Cards/January Cards/Halloween Cards (confirmed
        // byte-identical across all six) - IsPriority's Groups/DishTypes checks were silently
        // no-ops for every pack, when in reality a night where the Priority roll succeeds
        // (`Random.value < Probability`) pushes UnlockGroup==6 candidates and DishType 1/2 dish
        // candidates (a Main-ish/Side-ish pair, e.g. dish-family upgrade cards like "Turkey -
        // Cranberry Sauce") to the front - this exact mechanism was the actual root cause of the
        // day-9 divergence, not the RNG float precision or missing-sorter fixes that were tried
        // first (both real, both kept, neither sufficient alone). March Cards/June Cards/the two
        // Heat bonus packs are the genuine exception - byte-verified empty for those four, passed
        // explicitly below rather than defaulting.
        object StandardPriority(double probability, bool prioritiseRequirements = true, int[]? groups = null, int[]? dishTypes = null) =>
            new { probability, prioritiseRequirements, groups = groups ?? [6], dishTypes = dishTypes ?? [1, 2] };

        // UnlockSorterEncourageCard - a THIRD sorter only "Autumn Dish Cards"/"January Cards" have
        // (found via a real ground-truth capture: a real day-9 Autumn/Turkey/franchise-tier-1 offer
        // didn't match the port's prediction even though the pre-shuffle candidate list matched
        // byte-for-byte - the raw Odin blob for these two packs' Sorters list byte-decodes to
        // [Shuffle, Priority, EncourageCard], not the [Shuffle, Priority] pair every other
        // currently-decoded pack has). CardIds is the OTHER dish option(s) the player didn't pick for
        // that setting - Autumn's is [Turkey Base, Nut Roast Base], January's is [Dumplings, Mandarin
        // (Starter), Bamboo]. Probability=0.25 for both, byte-decoded the same way as Priority's.
        object StandardEncourageCard(params int[] cardIds) => new { probability = 0.25, cardIds };

        // FilterBasic with every Ignore*/Allow* flag at its class default (all false) - the shared
        // shape for most packs, but NOT actually uniform: byte-verified during the card-pack-coverage
        // session that `Heat - Starter Or Dessert Pack` has `ignoreFilterByHasMain: true` (differs
        // from every other pack, corrected below) and `Autumn Dish Cards`/`January Cards` have
        // `allowBaseDishes: true` - always pass explicit overrides rather than assuming this default
        // applies to a newly-decoded pack without checking.
        object DefaultFilter(bool allowBaseDishes = false, bool ignoreFilterByHasMain = false) => new
        {
            ignoreUnlockability = false,
            ignoreFranchiseTier = false,
            ignoreDuplicateFilter = false,
            ignoreRequirements = false,
            allowBaseDishes,
            ignoreBlocksOtherFood = false,
            ignoreFilterByHasMain,
        };

        // PlateUp 1.6 RUNTIME ORDER (ground truth, GTL v1.14.1 sweep 2026-12-10): in every composite the
        // Theme Cards Pack is tried directly after the Franchise pack, even though the exported 1.6
        // assets still list it later (Default: Franchise,Normal,Theme in the asset, Franchise,Theme,
        // Normal at runtime). The cause isn't in the decompiled game code; the order below is taken from
        // the real per-pack call sequence, not the asset. Pre-1.6 the asset order was the real order.
        var packs = new Dictionary<string, object>
        {
            [defaultCompositeId.ToString()] = new { name = "Default Composite Pack", type = "composite", subPackIds = new[] { franchiseId, themeId, normalId } },
            [marchPackId.ToString()] = new { name = "March Pack", type = "composite", subPackIds = new[] { franchiseId, themeId, marchCardsId } },
            [junePackId.ToString()] = new { name = "June Pack", type = "composite", subPackIds = new[] { franchiseId, themeId, juneCardsId } },
            [halloweenPackId.ToString()] = new { name = "Halloween Pack", type = "composite", subPackIds = new[] { franchiseId, themeId, halloweenCardsId, normalId } },
            [autumnPackId.ToString()] = new { name = "Autumn Pack", type = "composite", subPackIds = new[] { franchiseId, themeId, autumnDishCardsId, normalId } },
            [januaryPackId.ToString()] = new { name = "January Pack", type = "composite", subPackIds = new[] { franchiseId, themeId, januaryCardsId } },
            [christmasPackId.ToString()] = new { name = "Christmas Pack", type = "composite", subPackIds = new[] { christmasSpecialCardId, franchiseId, themeId, normalId } },
            // Order confirmed from the asset directly (Packs list): Franchise/Normal/Theme come
            // FIRST here, February Special Card LAST - the opposite try-order from Christmas Pack,
            // where its special card is first. Don't assume symmetry between the two.
            [februaryPackId.ToString()] = new { name = "February Pack", type = "composite", subPackIds = new[] { franchiseId, themeId, normalId, februarySpecialCardId } },
            [uptonPackId.ToString()] = new { name = "Upton Card Pack", type = "composite", subPackIds = new[] { franchiseId, uptonDay5Id, uptonSidesId, uptonMainsId } },
            [franchiseId.ToString()] = new
            {
                name = "Franchise Cards Pack", type = "modular",
                selector = new { kind = "groupChoice", group1 = 5, group2 = 5 },
                condition = new { kind = "once", day = 15 },
                sorterPriority = StandardPriority(0.5),
                filter = DefaultFilter(),
            },
            [normalId.ToString()] = new
            {
                name = "Normal Cards Pack", type = "modular",
                selector = new { kind = "groupChoice", group1 = 1, group2 = 0 },
                condition = new { kind = "regular", dayInterval = 3, dayOffset = 0, dayMin = 1, dayMax = -1, tierRequired = -1 },
                sorterPriority = StandardPriority(0.5),
                filter = DefaultFilter(),
            },
            [themeId.ToString()] = new
            {
                name = "Theme Cards Pack", type = "modular",
                selector = new { kind = "groupChoice", group1 = 3, group2 = 3 },
                condition = new { kind = "guarantee", minDay = 5, minTier = -1, guaranteedGroup = 3 },
                sorterPriority = StandardPriority(0.5),
                filter = DefaultFilter(),
                fixedCandidateIds = themeFixedIds,
            },
            [marchCardsId.ToString()] = new
            {
                name = "March Cards", type = "modular",
                selector = new { kind = "groupChoice", group1 = 1, group2 = 0 },
                condition = new { kind = "regular", dayInterval = 1, dayOffset = 0, dayMin = 1, dayMax = -1, tierRequired = -1 },
                // Genuine exception to StandardPriority's [6]/[1,2] default - byte-verified empty here.
                sorterPriority = StandardPriority(0.10000000149011612, groups: [], dishTypes: []),
                filter = DefaultFilter(),
            },
            [heat2PackId.ToString()] = new
            {
                name = "Heat - Food Card After Day 2 Pack", type = "modular",
                selector = new { kind = "anyFromGroup", groups = new[] { 1 } },
                condition = new { kind = "once", day = 2 },
                // Genuine exception to StandardPriority's [6]/[1,2] default - byte-verified empty here.
                sorterPriority = StandardPriority(0.8999999761581421, groups: [], dishTypes: []),
                filter = DefaultFilter(),
            },
            [heat10PackId.ToString()] = new
            {
                name = "Heat - Starter Or Dessert Pack", type = "modular",
                selector = new { kind = "menuPhase", phase1 = 0, phase2 = 2 },
                condition = new { kind = "once", day = 1 },
                // Genuine exception to StandardPriority's [6]/[1,2] default - byte-verified empty here.
                sorterPriority = StandardPriority(0.8999999761581421, groups: [], dishTypes: []),
                // Bug fix (card-pack-coverage session): byte-verified this pack really does have
                // ignoreFilterByHasMain=true (every other currently-known pack has it false) -
                // previously wrongly using DefaultFilter()'s all-false shape. Makes sense: this
                // pack's whole purpose is granting a Starter/Dessert dish before a Main is owned, so
                // the "don't offer a Starter until you own a Main" filter would be self-defeating here.
                filter = DefaultFilter(ignoreFilterByHasMain: true),
            },
            [juneCardsId.ToString()] = new
            {
                name = "June Cards", type = "modular",
                // Sets = [UnlockSetGroup(Dish=1), UnlockSetGroup(Generic=0)] - NOT every unlock.
                candidateSets = new object[] { new { kind = "group", group = 1 }, new { kind = "group", group = 0 } },
                selector = new { kind = "groupChoice", group1 = 1, group2 = 0 },
                condition = new { kind = "regular", dayInterval = 3, dayOffset = 0, dayMin = 1, dayMax = -1, tierRequired = -1 },
                // Genuine exception to StandardPriority's [6]/[1,2] default - byte-verified empty here.
                sorterPriority = StandardPriority(0.5, groups: [], dishTypes: []),
                filter = DefaultFilter(),
            },
            [halloweenCardsId.ToString()] = new
            {
                name = "Halloween Cards", type = "modular",
                // Sets = [UnlockSetHalloween] = UnlockGroup.Special + CardType.HalloweenTrick only.
                candidateSets = new object[] { new { kind = "halloween" } },
                selector = new { kind = "groupChoice", group1 = 6, group2 = 6 },
                condition = new { kind = "regular", dayInterval = 7, dayOffset = 0, dayMin = 0, dayMax = -1, tierRequired = -1 },
                sorterPriority = StandardPriority(0.5, prioritiseRequirements: false),
                filter = DefaultFilter(),
            },
            [autumnDishCardsId.ToString()] = new
            {
                name = "Autumn Dish Cards", type = "modular",
                selector = new { kind = "groupChoice", group1 = 1, group2 = 1 },
                condition = new { kind = "regular", dayInterval = 3, dayOffset = 0, dayMin = 1, dayMax = -1, tierRequired = -1 },
                sorterPriority = StandardPriority(0.5, prioritiseRequirements: false),
                sorterEncourageCard = StandardEncourageCard(turkeyBaseId, nutRoastBaseId),
                filter = DefaultFilter(allowBaseDishes: true),
            },
            [januaryCardsId.ToString()] = new
            {
                name = "January Cards", type = "modular",
                selector = new { kind = "groupChoice", group1 = 1, group2 = 1 },
                condition = new { kind = "regular", dayInterval = 3, dayOffset = 0, dayMin = 1, dayMax = -1, tierRequired = -1 },
                sorterPriority = StandardPriority(0.5, prioritiseRequirements: false),
                sorterEncourageCard = StandardEncourageCard(dumplingsId, mandarinId, bambooId, stirFryBaseId),
                filter = DefaultFilter(allowBaseDishes: true),
            },
            [christmasSpecialCardId.ToString()] = new
            {
                name = "Christmas Special Card", type = "modular",
                selector = new { kind = "forcedCard", fixedCardIds = new[] { christmasConveyorsId } },
                // Day 0 = the prep day before day 1, not "never fires" - confirmed against the
                // player-reported real behavior (Christmas - Conveyors is granted the moment a
                // santa-workshop run starts). See SeedSearcher/ExplorerEndpoints for the matching
                // day-range floor change (0 instead of 1) that makes this actually reachable.
                condition = new { kind = "once", day = 0 },
                // sorterPriority intentionally omitted (null) - byte-verified this pack's Sorters
                // list is genuinely empty, unlike every other pack here (all have [Shuffle,
                // Priority]). See UnlockPackEvaluator.GetModularOptions: a null SorterPriority skips
                // both RNG draws entirely rather than assuming the shared default applies.
                filter = new
                {
                    ignoreUnlockability = true,
                    ignoreFranchiseTier = true,
                    ignoreDuplicateFilter = false,
                    ignoreRequirements = true,
                    allowBaseDishes = false,
                    ignoreBlocksOtherFood = false,
                    ignoreFilterByHasMain = false,
                },
            },
            [uptonDay5Id.ToString()] = new
            {
                name = "Upton Theme on Day 5", type = "modular",
                selector = new { kind = "forcedCard", fixedCardIds = new[] { uptonRefinedId } },
                condition = new { kind = "once", day = 5 },
                filter = new
                {
                    ignoreUnlockability = true,
                    ignoreFranchiseTier = true,
                    ignoreDuplicateFilter = true,
                    ignoreRequirements = true,
                    allowBaseDishes = true,
                    ignoreBlocksOtherFood = true,
                    ignoreFilterByHasMain = true,
                },
            },
            [uptonSidesId.ToString()] = new
            {
                name = "Upton Cards - Sides", type = "modular",
                selector = new { kind = "groupChoice", group1 = 1, group2 = 1 },
                condition = new { kind = "regular", dayInterval = 2, dayOffset = 1, dayMin = 1, dayMax = -1, tierRequired = -1 },
                sorterPriority = StandardPriority(0.5),
                filter = new
                {
                    ignoreUnlockability = false,
                    ignoreFranchiseTier = false,
                    ignoreDuplicateFilter = false,
                    ignoreRequirements = false,
                    allowBaseDishes = true,
                    ignoreBlocksOtherFood = false,
                    ignoreFilterByHasMain = false,
                    allowedDishTypes = new[] { 2, 3, 4, 5 },
                },
            },
            [uptonMainsId.ToString()] = new
            {
                name = "Upton Cards - Mains", type = "modular",
                selector = new { kind = "groupChoice", group1 = 1, group2 = 1 },
                condition = new { kind = "regular", dayInterval = 2, dayOffset = 0, dayMin = 1, dayMax = -1, tierRequired = -1 },
                sorterPriority = StandardPriority(0.5),
                filter = new
                {
                    ignoreUnlockability = false,
                    ignoreFranchiseTier = false,
                    ignoreDuplicateFilter = false,
                    ignoreRequirements = false,
                    allowBaseDishes = true,
                    ignoreBlocksOtherFood = false,
                    ignoreFilterByHasMain = false,
                    allowedDishTypes = new[] { 1, 0 },
                },
            },
            [februarySpecialCardId.ToString()] = new
            {
                name = "February Special Card", type = "modular",
                // Forces "Couples" (Unlock ID -2106646073, real display name matches the asset
                // filename here) - byte-identical Selector/Condition/empty-Sorters shape to
                // Christmas Special Card, decoded the same way (see that entry's comments for the
                // technique). Day 0 = the prep day before day 1; not independently re-confirmed for
                // February specifically (the Christmas Day=0 reading WAS player-confirmed), but the
                // byte structure is identical, so treated as the same mechanic pending contradiction.
                selector = new { kind = "forcedCard", fixedCardIds = new[] { couplesId } },
                condition = new { kind = "once", day = 0 },
                filter = new
                {
                    ignoreUnlockability = true,
                    ignoreFranchiseTier = true,
                    ignoreDuplicateFilter = false,
                    ignoreRequirements = true,
                    allowBaseDishes = false,
                    ignoreBlocksOtherFood = false,
                    ignoreFilterByHasMain = false,
                },
            },
        };

        var jsonOptions = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(Path.Combine(outputRoot, "cards", "packs.json"), JsonSerializer.Serialize(packs, jsonOptions));
        Console.WriteLine($"  Wrote {packs.Count} pack(s) to cards/packs.json");

        // Card-pack coverage session: which top-level composite packs are actually offered as a
        // selectable "card schedule" independent of the restaurant-setting/layout picker (session 6
        // collapsed 10 settings into one synthetic "normal" purely on layout identity, before this
        // feature existed - several of those settings turned out to have their OWN distinct card
        // pack, discarded by that merge; this restores them as a separate axis rather than
        // reintroducing near-duplicate settings into the picker). `Bakery`/`City`/`Alpine`/`Country`
        // are deliberately omitted - confirmed byte-identical to Default Composite Pack (Bakery) or
        // UnlockPack unset entirely (City/Alpine/Country), so "normal" already covers them.
        // displayName values below are the setting's real in-game English name (resolved via the
        // same per-locale localization-asset lookup SettingExtractor.ResolveEnglishDisplayName
        // uses, not the internal dev/asset filename) - verified against every locale for each one,
        // not just assumed from the slug. "january"/"coffeeshop"/"february" are internal dev names
        // ONLY; real in-game names are "Lake"/"Coffee Shop"/"Romantic" respectively (user-reported:
        // the January schedule was showing as "Lake" in a real playthrough, prompting a re-check of
        // every entry here, not just the one reported). "turbo"/"halloween"/"autumn" genuinely do
        // match their real in-game names (also verified), so those stay as-is.
        // startingUnlockId = the setting's RestaurantSetting.StartingUnlock (the bonus card it grants at run
        // start). Hardcoded from the previously committed values (not derived from the setting assets).
        var schedules = new object[]
        {
            new { slug = "normal", displayName = "Normal", packId = defaultCompositeId, startingUnlockId = (int?)null },
            new { slug = "turbo", displayName = "Turbo (card every day)", packId = marchPackId, startingUnlockId = (int?)1958825350 },
            new { slug = "coffeeshop", displayName = "Coffee Shop", packId = junePackId, startingUnlockId = (int?)746549422 },
            new { slug = "halloween", displayName = "Halloween", packId = halloweenPackId, startingUnlockId = (int?)null },
            new { slug = "autumn", displayName = "Autumn", packId = autumnPackId, startingUnlockId = (int?)319209671 },
            new { slug = "january", displayName = "Lake", packId = januaryPackId, startingUnlockId = (int?)null },
            new { slug = "february", displayName = "Romantic", packId = februaryPackId, startingUnlockId = (int?)1491215862 },
        };
        File.WriteAllText(Path.Combine(outputRoot, "cards", "card-schedules.json"), JsonSerializer.Serialize(schedules, jsonOptions));
        Console.WriteLine($"  Wrote {schedules.Length} card schedule(s) to cards/card-schedules.json");
    }

    private static bool HasUnlockSignature(string assetPath)
    {
        // Cheap pre-filter before a full YAML parse: every Unlock-derived asset has all four fields
        // as plain top-level (2-space-indented) scalars.
        string text;
        try
        {
            text = File.ReadAllText(assetPath);
        }
        catch
        {
            return false;
        }

        return UnlockSignatureFields.All(f => text.Contains($"\n  {f}:"));
    }

    private static int? ResolveReferencedId(GuidResolver resolver, string? guid)
    {
        if (guid is null || !resolver.TryResolve(guid, out var path))
        {
            return null;
        }

        try
        {
            return AssetYamlReader.Load(path, guid).Int("ID");
        }
        catch
        {
            return null;
        }
    }

    private static string ResolveEnglishDisplayNameOrFallback(GuidResolver resolver, AssetYamlReader reader)
    {
        const int englishLocale = 1;
        foreach (var guid in reader.ReferencedUnityObjectGuids())
        {
            if (!resolver.TryResolve(guid, out var path))
            {
                continue;
            }

            AssetYamlReader child;
            try
            {
                child = AssetYamlReader.Load(path, guid);
            }
            catch
            {
                continue;
            }

            if (child.TryScalar("Locale", out var localeStr)
                && int.TryParse(localeStr, out var locale)
                && locale == englishLocale
                && child.TryScalar("Name", out var name)
                && !string.IsNullOrWhiteSpace(name))
            {
                return name;
            }
        }

        return reader.GetName();
    }

    private static string FindAssetByName(string assetsRoot, string assetName)
    {
        var matches = Directory.GetFiles(assetsRoot, assetName, SearchOption.AllDirectories);
        return matches.Length switch
        {
            0 => throw new FileNotFoundException($"Could not find asset '{assetName}' under {assetsRoot}"),
            1 => matches[0],
            _ => throw new InvalidOperationException($"Multiple assets named '{assetName}' found: {string.Join(", ", matches)}"),
        };
    }

    private static string? TryReadMetaGuid(string assetPath)
    {
        var metaPath = assetPath + ".meta";
        if (!File.Exists(metaPath))
        {
            return null;
        }

        var match = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(metaPath), @"guid:\s*([0-9a-f]{32})");
        return match.Success ? match.Groups[1].Value : null;
    }
}
