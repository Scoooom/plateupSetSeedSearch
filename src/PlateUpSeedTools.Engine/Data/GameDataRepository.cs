using PlateUpSeedTools.Engine.Seeding;
using System.Collections.Concurrent;
using System.Text.Json;
using PlateUpSeedTools.Engine.Layouts;
using PlateUpSeedTools.Engine.Layouts.Decorators;
using PlateUpSeedTools.Engine.Seeding;

namespace PlateUpSeedTools.Engine.Data;

/// <summary>Loads the extracted data/settings/&lt;slug&gt;/*.json files and hands back ready-to-use Engine objects.</summary>
public sealed class GameDataRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly string _root;
    private readonly Dictionary<string, RestaurantSettingData> _settingsBySlug;
    private readonly Dictionary<int, ApplianceCatalogEntry> _applianceCatalog;
    private readonly Dictionary<(int Dish, int Sub, bool Weak, int Slots), StartingKitchenRecipe> _startingKitchenRecipes = [];
    private readonly Dictionary<int, UnlockData> _unlocksById;
    private readonly HeatLevelsData _heatLevels;
    private readonly Dictionary<int, UnlockPackData> _packsById;
    private readonly Dictionary<string, CardScheduleData> _cardSchedulesBySlug;
    private readonly Dictionary<int, ShopApplianceData> _shopAppliancesById;
    private readonly List<ShopApplianceData> _shopAppliancesInGameDataOrder;
    private readonly ShopMenuData _shopMenu;
    private readonly Dictionary<int, DishShopData> _dishShopDataById;
    private readonly ConcurrentDictionary<string, LayoutProfileInfo> _layoutProfileCache = new();
    private readonly ConcurrentDictionary<string, IReadOnlyList<LayoutCandidate>> _layoutCandidateCache = new();

    public GameDataRepository(string dataRoot)
    {
        _root = dataRoot;
        var indexPath = Path.Combine(_root, "index.json");
        var index = JsonSerializer.Deserialize<List<SettingIndexEntry>>(File.ReadAllText(indexPath), JsonOptions) ?? [];
        _settingsBySlug = index.ToDictionary(
            e => e.Slug,
            e => JsonSerializer.Deserialize<RestaurantSettingData>(File.ReadAllText(Path.Combine(_root, e.Slug, "setting.json")), JsonOptions)!);

        var catalogPath = Path.Combine(_root, "appliance-catalog.json");
        _applianceCatalog = JsonSerializer.Deserialize<Dictionary<int, ApplianceCatalogEntry>>(File.ReadAllText(catalogPath), JsonOptions) ?? [];

        // Optional like the shop data: an older data/settings without the starting-kitchen recipes still loads (the dish view is then unavailable).
        var kitchenPath = Path.Combine(_root, "starting-kitchen.json");
        if (File.Exists(kitchenPath))
        {
            var kitchen = JsonSerializer.Deserialize<StartingKitchenFile>(File.ReadAllText(kitchenPath), JsonOptions)!;
            _startingKitchenRecipes = kitchen.Recipes.ToDictionary(r => (r.DishId, r.Sub, r.Weak, r.Slots));
        }

        var cardsDir = Path.Combine(_root, "cards");
        var unlocks = JsonSerializer.Deserialize<List<UnlockData>>(File.ReadAllText(Path.Combine(cardsDir, "unlocks.json")), JsonOptions) ?? [];
        _unlocksById = unlocks.ToDictionary(u => u.Id);
        _heatLevels = JsonSerializer.Deserialize<HeatLevelsData>(File.ReadAllText(Path.Combine(cardsDir, "heat-levels.json")), JsonOptions)!;
        var packsRaw = JsonSerializer.Deserialize<Dictionary<string, UnlockPackData>>(File.ReadAllText(Path.Combine(cardsDir, "packs.json")), JsonOptions) ?? [];
        _packsById = packsRaw.ToDictionary(kv => int.Parse(kv.Key), kv => kv.Value);

        var schedules = JsonSerializer.Deserialize<List<CardScheduleData>>(File.ReadAllText(Path.Combine(cardsDir, "card-schedules.json")), JsonOptions) ?? [];
        _cardSchedulesBySlug = schedules.ToDictionary(s => s.Slug);

        var shopDir = Path.Combine(_root, "shop");
        var shopAppliances = JsonSerializer.Deserialize<List<ShopApplianceData>>(File.ReadAllText(Path.Combine(shopDir, "appliances.json")), JsonOptions) ?? [];
        _shopAppliancesById = shopAppliances.ToDictionary(a => a.Id);
        // Deliberately a separate ordered List, not _shopAppliancesById.Values.ToList() - Dictionary
        // enumeration order isn't a documented guarantee, and this order is load-bearing (see
        // AllShopAppliances' doc comment): it must exactly match shop/appliances.json's own array
        // order, which ApplianceExtractor writes in GameData.asset's GameDataObjects order.
        _shopAppliancesInGameDataOrder = shopAppliances;

        // Optional so an older data/settings without shop/dishes.json still loads (the menu-dependent shop filters then no-op).
        var dishesPath = Path.Combine(shopDir, "dishes.json");
        _shopMenu = File.Exists(dishesPath)
            ? JsonSerializer.Deserialize<ShopMenuData>(File.ReadAllText(dishesPath), JsonOptions) ?? new ShopMenuData()
            : new ShopMenuData();
        _dishShopDataById = _shopMenu.Dishes.GroupBy(d => d.Id).ToDictionary(g => g.Key, g => g.First());

        var seededPath = Path.Combine(dataRoot, "seeded-runs.json");
        _seededRuns = File.Exists(seededPath)
            ? JsonSerializer.Deserialize<SeededRunData>(File.ReadAllText(seededPath), JsonOptions) ?? new SeededRunData()
            : new SeededRunData();
    }

    private readonly SeededRunData _seededRuns;

    /// <summary>RestaurantSetting list in GameData order + the FixedRunSetting pool (GTL "Run seeded-run dump"); see <see cref="Seeding.SeededRuns"/>.</summary>
    public SeededRunData SeededRunData => _seededRuns;

    /// <summary>Menu/process/ingredient/provider data used by the shop's course, process-or-ingredient and theme filters.</summary>
    public ShopMenuData ShopMenu => _shopMenu;

    public bool TryGetDishShopData(int dishId, out DishShopData dish) => _dishShopDataById.TryGetValue(dishId, out dish!);

    /// <summary>
    /// Resolves an appliance's real display name from data/settings/appliance-catalog.json. Falls back to a synthesized
    /// label for an ID missing from the catalog, so a stale data/settings shows an unlabeled appliance instead of crashing.
    /// </summary>
    public string GetApplianceName(int applianceId) =>
        _applianceCatalog.TryGetValue(applianceId, out var entry) ? entry.Name : $"Appliance {applianceId}";

    /// <summary>The catalog entry for an appliance (role, icon file, weak variant), or null for an unknown ID.</summary>
    public bool TryGetStartingKitchenRecipe(int dishId, int sub, bool weak, int slots, out StartingKitchenRecipe recipe) =>
        _startingKitchenRecipes.TryGetValue((dishId, sub, weak, slots), out recipe!);

    public bool HasStartingKitchenRecipes => _startingKitchenRecipes.Count > 0;

    /// <summary>True when the dish's two option cards lead to different starting kitchens (Sundaes); false when they are identical (Spaghetti).</summary>
    public bool StartingKitchenOptionsDiffer(int dishId) =>
        _startingKitchenRecipes.Where(kv => kv.Key.Dish == dishId && kv.Key.Sub == 1).Any(kv =>
            !_startingKitchenRecipes.TryGetValue((dishId, 2, kv.Key.Weak, kv.Key.Slots), out var other)
            || !SameKitchen(kv.Value, other));

    private static bool SameKitchen(StartingKitchenRecipe a, StartingKitchenRecipe b) =>
        a.Creates.Select(c => (c.Id, c.Slot, c.Destroyed)).SequenceEqual(b.Creates.Select(c => (c.Id, c.Slot, c.Destroyed)))
        && a.ApplianceParcels.SequenceEqual(b.ApplianceParcels)
        && a.IngredientParcels.Select(i => (i.Item, i.Provider)).SequenceEqual(b.IngredientParcels.Select(i => (i.Item, i.Provider)));

    /// <summary>Every dish ID the starting-kitchen sweep has a recipe for (any sub-option, heat or slot count).</summary>
    public IReadOnlySet<int> StartingKitchenDishIds => _startingKitchenRecipes.Keys.Select(k => k.Dish).ToHashSet();

    public ApplianceCatalogEntry? GetApplianceCatalogEntry(int applianceId) =>
        _applianceCatalog.TryGetValue(applianceId, out var entry) ? entry : null;

    public IReadOnlyList<SettingIndexEntry> ListSettings() =>
        _settingsBySlug.Values.Select(s => new SettingIndexEntry(s.Slug, s.DisplayName, s.Id)).ToList();

    public RestaurantSettingData GetSetting(string slug) =>
        _settingsBySlug.TryGetValue(slug, out var setting) ? setting : throw new KeyNotFoundException($"Unknown restaurant setting slug '{slug}'");

    /// <summary>
    /// Resolves which LayoutProfile a run uses for this setting and seed - the setting's ForceLayout
    /// always wins when set, otherwise it's the seed-random pick from the shared standard-layout pool
    /// (LayoutSeed.LayoutIdFromSeed, port of AssetReference.FixedRunLayout resolution) - and loads it.
    /// </summary>
    public (LayoutProfileInfo Profile, LayoutGraphDefinition Graph) ResolveLayout(string settingSlug, Seed seed)
    {
        var dir = ResolveLayoutDirectory(settingSlug, seed);
        var graphData = JsonSerializer.Deserialize<LayoutGraphData>(File.ReadAllText(Path.Combine(dir, "graph.json")), JsonOptions)!;
        return (ResolveLayoutProfile(settingSlug, seed), LayoutGraphFactory.Create(graphData));
    }

    /// <summary>
    /// Same resolution as <see cref="ResolveLayout"/> but only loads profile.json, not graph.json -
    /// for callers that only need e.g. RequiredApplianceIds (the shop simulator's starting-kitchen
    /// state, see Engine.Shop.OtFriendlyChecker) and don't need the layout graph at all. Cached
    /// (ConcurrentDictionary - called once per candidate seed from SeedSearcher's parallel brute-force
    /// loop, so must be cheap and thread-safe) - only a handful of distinct shared-layout/ForceLayoutId
    /// directories exist across the whole game, so no eviction is needed.
    /// </summary>
    public LayoutProfileInfo ResolveLayoutProfile(string settingSlug, Seed seed)
    {
        var dir = ResolveLayoutDirectory(settingSlug, seed);
        return _layoutProfileCache.GetOrAdd(dir, static (d, jsonOptions) =>
        {
            var profileData = JsonSerializer.Deserialize<LayoutProfileData>(File.ReadAllText(Path.Combine(d, "profile.json")), jsonOptions)!;
            return new LayoutProfileInfo
            {
                TableApplianceId = profileData.TableApplianceId,
                CounterApplianceId = profileData.CounterApplianceId,
                MaximumTables = profileData.MaximumTables,
                RequiredApplianceIds = profileData.RequiredApplianceIds,
                Decorators = profileData.Decorators,
            };
        }, JsonOptions);
    }

    /// <summary>
    /// Every layout profile a run in this setting can use, with its graph and profile loaded and
    /// cached - one entry for a ForceLayoutId setting, otherwise the distinct members of the shared
    /// pool (LayoutSeed.DistinctPoolLayoutIds). Built for the layout-match search's hot loop, which
    /// can't afford ResolveLayout's per-call disk read + JSON parse. Graphs/profiles are immutable
    /// and graph execution keeps all per-run state local, so entries are safe to share across threads.
    /// </summary>
    public IReadOnlyList<LayoutCandidate> GetLayoutCandidates(string settingSlug)
    {
        var setting = GetSetting(settingSlug);
        return _layoutCandidateCache.GetOrAdd(settingSlug, _ =>
        {
            if (setting.ForceLayoutId is { } forced)
            {
                return [LoadCandidate(forced, Path.Combine(_root, settingSlug))];
            }

            return LayoutSeed.DistinctPoolLayoutIds
                .Select(id => LoadCandidate(id, Path.Combine(_root, "_shared-layouts", id.ToString())))
                .ToList();
        });
    }

    private static LayoutCandidate LoadCandidate(int profileId, string dir)
    {
        var graphData = JsonSerializer.Deserialize<LayoutGraphData>(File.ReadAllText(Path.Combine(dir, "graph.json")), JsonOptions)!;
        var profileData = JsonSerializer.Deserialize<LayoutProfileData>(File.ReadAllText(Path.Combine(dir, "profile.json")), JsonOptions)!;
        var profile = new LayoutProfileInfo
        {
            TableApplianceId = profileData.TableApplianceId,
            CounterApplianceId = profileData.CounterApplianceId,
            MaximumTables = profileData.MaximumTables,
            RequiredApplianceIds = profileData.RequiredApplianceIds,
            Decorators = profileData.Decorators,
        };
        return new LayoutCandidate(profileId, profile, LayoutGraphFactory.Create(graphData));
    }

    private string ResolveLayoutDirectory(string settingSlug, Seed seed)
    {
        var setting = GetSetting(settingSlug);
        return setting.ForceLayoutId is not null
            ? Path.Combine(_root, settingSlug)
            : Path.Combine(_root, "_shared-layouts", LayoutSeed.LayoutIdFromSeed(seed).ToString());
    }

    /// <summary>Every Unlock-derived asset (Dish + UnlockCard), ordered by ID - matches UnlockSetAutomatic.GetCardSet's OrderBy(u => u.ID).</summary>
    // Sorted once: the card draw reads this for every pack it tries, millions of times in a search.
    public IReadOnlyList<UnlockData> AllUnlocksOrderedById => _allUnlocksOrderedById ??= _unlocksById.Values.OrderBy(u => u.Id).ToList();

    private IReadOnlyList<UnlockData>? _allUnlocksOrderedById;

    public UnlockData GetUnlock(int id) =>
        _unlocksById.TryGetValue(id, out var unlock) ? unlock : throw new KeyNotFoundException($"Unknown unlock ID {id}");

    public bool TryGetUnlock(int id, out UnlockData unlock) => _unlocksById.TryGetValue(id, out unlock!);

    public HeatLevelsData HeatLevels => _heatLevels;

    public UnlockPackData GetPack(int id) =>
        _packsById.TryGetValue(id, out var pack) ? pack : throw new KeyNotFoundException($"Unknown unlock pack ID {id}");

    /// <summary>AssetReference.DefaultUnlockPack ("Default Composite Pack") - used when a setting's UnlockPack field is unset.</summary>
    public const int DefaultUnlockPackId = -2020288853;

    /// <summary>A setting's card-draw pack, falling back to DefaultUnlockPackId if the setting doesn't override it - see game-domain-knowledge.md's "Card draw RNG" point 1.</summary>
    public int ResolveUnlockPackId(string settingSlug) => GetSetting(settingSlug).UnlockPackId ?? DefaultUnlockPackId;

    /// <summary>
    /// Every selectable "card schedule" (data/settings/cards/card-schedules.json) - a card-draw pack
    /// choice independent of restaurant setting/layout. Exists because several settings folded into
    /// the "normal" synthetic setting during session 6's layout-only consolidation (before the
    /// card-draw feature existed) turned out to have their own distinct UnlockPack (Turbo's "every
    /// day" schedule, Coffeeshop/Halloween/Autumn/January's own packs) that the merge silently made
    /// unreachable - see game-domain-knowledge.md's card-pack-coverage section. Search/Explorer let
    /// the user pick a card schedule separately from the restaurant setting they're previewing/
    /// searching, rather than reintroducing near-duplicate settings into the setting picker.
    /// </summary>
    public IReadOnlyList<CardScheduleData> ListCardSchedules() => _cardSchedulesBySlug.Values.ToList();

    /// <summary>Resolves a card-schedule slug to its pack ID, or null if unset/blank (meaning: use the setting's own ResolveUnlockPackId as before).</summary>
    public int? ResolveCardSchedulePackId(string? scheduleSlug) =>
        string.IsNullOrEmpty(scheduleSlug) ? null
        : _cardSchedulesBySlug.TryGetValue(scheduleSlug, out var schedule) ? schedule.PackId
        : throw new KeyNotFoundException($"Unknown card schedule '{scheduleSlug}'");

    /// <summary>
    /// Resolves a card-schedule slug to its own bonus starting card, or null if no schedule is
    /// selected (meaning: use the setting's own StartingUnlockId as before) - see
    /// CardScheduleData.StartingUnlockId's doc comment. Note this can legitimately be null even when
    /// a schedule IS selected (e.g. Halloween/January grant no bonus card) - that's authoritative,
    /// not a "fall back to the setting" signal, since selecting a schedule is an explicit override.
    /// </summary>
    public int? ResolveCardScheduleStartingUnlockId(string? scheduleSlug) =>
        string.IsNullOrEmpty(scheduleSlug) ? null
        : _cardSchedulesBySlug.TryGetValue(scheduleSlug, out var schedule) ? schedule.StartingUnlockId
        : throw new KeyNotFoundException($"Unknown card schedule '{scheduleSlug}'");

    /// <summary>
    /// Every Appliance asset (data/settings/shop/appliances.json) - includes non-purchasable ones,
    /// matching CreateShopOptions' own IsPurchasable/IsPurchasableAsUpgrade filter happening at
    /// candidate-build time, not at extraction time. ORDER MATTERS: this must match GameData.asset's
    /// GameDataObjects registration order, since CreateShopOptions.CreateOptions has no explicit sort
    /// (unlike Unlocks, see AllUnlocksOrderedById) - ShopDaySimulator's per-slot Fisher-Yates shuffle
    /// permutes this list's positions deterministically given the RNG stream, so a different starting
    /// order produces different final picks even with byte-correct shuffle logic (ground-truth-caught,
    /// see ApplianceExtractor.ExtractShopAppliances' doc comment).
    /// </summary>
    public IReadOnlyList<ShopApplianceData> AllShopAppliances => _shopAppliancesInGameDataOrder;

    public ShopApplianceData GetShopAppliance(int id) =>
        _shopAppliancesById.TryGetValue(id, out var appliance) ? appliance : throw new KeyNotFoundException($"Unknown shop appliance ID {id}");

    public bool TryGetShopAppliance(int id, out ShopApplianceData appliance) => _shopAppliancesById.TryGetValue(id, out appliance!);
}

/// <summary>One layout profile a setting can use, fully loaded - see GameDataRepository.GetLayoutCandidates.</summary>
public sealed record LayoutCandidate(int ProfileId, LayoutProfileInfo Profile, LayoutGraphDefinition Graph);
