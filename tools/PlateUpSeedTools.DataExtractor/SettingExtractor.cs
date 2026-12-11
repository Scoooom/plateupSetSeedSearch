using System.Text.Json;

namespace PlateUpSeedTools.DataExtractor;

public static class SettingExtractor
{
    /// <summary>
    /// Accumulates every appliance (Id, Name) pair resolved across the whole extractor run (every
    /// setting's forced layout plus every shared/standard layout) - see ResolveAppliance/
    /// WriteAppliancesFile. Populated as a side effect of ExtractProfileAndGraph so callers
    /// (Program.cs's per-setting loop and ExtractStandardLayouts) don't need to thread a collector
    /// through every call site.
    /// </summary>
    internal static readonly Dictionary<int, string> KnownAppliances = new();


    // Field names (beyond Input/AppendFrom/FixSeed, handled generically via ports) each module type
    // needs read as plain scalars. Matches the constructors in Engine's LayoutGraphFactory exactly.
    private static readonly Dictionary<string, string[]> ModuleParamFields = new()
    {
        ["Room Grid"] = ["Width", "Height", "Type", "SetType"],
        ["Output"] = [],
        ["Pad With Room"] = ["Type", "Above", "Left", "Right", "Below"],
        ["Create Front Door"] = ["Type", "ForceFirstHalf"],
        ["Append Features"] = [],
        ["Find All Features"] = ["Feature"],
        ["Filter By Room"] = ["RemoveMode", "Type1", "FilterSecond", "Type2"],
        ["Recentre Layout"] = [],
        ["Create Double Doors"] = ["OffsetY"],
        ["Create Double Doors Vertical"] = [],
        ["Mirror"] = ["IsVertical"],
        ["Random Expand"] = ["MinX", "MinY", "MaxX", "MaxY"],
        ["Require Feature Count Even"] = ["Type", "RequireEven"],
        ["Set Room"] = ["X", "Y", "Type"],
        ["Split Line"] = ["Position", "Count", "IsRow"],
        ["Split Rooms"] = ["UniformX", "UniformY", "RandomX", "RandomY"],
        ["Filter By Free Space"] = [],
        ["Filter Opposite Pair"] = [],
        ["Filter Select Count"] = ["Count"],
        ["Swap Room Type"] = ["X", "Y", "Type"],
        ["Move Feature In Direction"] = ["OffsetX", "OffsetY", "MaxSteps"],
        ["Insert Random Room"] = ["Type"],
        ["Add Room"] = ["X", "Y", "Height", "Width", "Type"],
        ["Merge Rooms By Type"] = [],
        ["Create Room By Joins"] = ["StartX", "StartY", "Joins", "Type", "Required"],
        ["Filter One Per Pair"] = [],
        ["Filter Adjacent Pair"] = [],
        ["Switch Features"] = ["SetToFeature"],
        ["Require Accessible"] = ["AllowGardens"],
        ["Require Features"] = ["Type", "Minimum"],
    };

    public static (string Slug, string DisplayName, int Id) Extract(
        string assetsRoot, GuidResolver resolver, string settingAssetName, string slug, string outputRoot, string? forceLayoutAssetName = null)
    {
        var settingPath = FindAssetByName(assetsRoot, settingAssetName);
        var settingGuid = ReadMetaGuid(settingPath);
        var setting = AssetYamlReader.Load(settingPath, settingGuid);

        var settingId = setting.Int("ID");
        var displayName = ResolveEnglishDisplayName(resolver, setting) ?? setting.GetName();
        if (slug == "coffee-shop")
        {
            displayName = "Coffee Shop"; // the localisation asset says "CoffeeShop"; the in-game/UI spelling used elsewhere is "Coffee Shop"
        }

        var forceLayoutGuid = setting.Reference("ForceLayout");

        // 1.6: Bakery / Coffee Shop (June) / Lake (January) have a null ForceLayout in the exported
        // asset, yet the real game (GTL sweep, all 12 seeds) generates each from its own LayoutProfile -
        // AssetReference.BakeryLayout/JuneLayout/JanuaryLayout. The caller names that profile asset.
        if (forceLayoutGuid is null && forceLayoutAssetName is not null)
        {
            forceLayoutGuid = ReadMetaGuid(FindAssetByName(assetsRoot, forceLayoutAssetName));
        }

        // Card-search fields (session: seed search feature) - previously read only for asset
        // identification, now actually written to setting.json. See game-domain-knowledge.md's
        // "Card draw RNG" section point 1 for what each currently-extracted setting resolves to.
        var unlockPackId = ResolveUnlockPackId(resolver, setting.Reference("UnlockPack"));
        var startingUnlockId = ResolveUnlockId(resolver, setting.Reference("StartingUnlock"));
        var fixedDishId = ResolveUnlockId(resolver, setting.Reference("FixedDish"));

        if (forceLayoutGuid is not null)
        {
            var outDir = Path.Combine(outputRoot, slug);
            Directory.CreateDirectory(outDir);
            var profileId = ExtractProfileAndGraph(resolver, forceLayoutGuid, outDir);
            if (slug is "bakery" or "santa-workshop" or "upton-abbey")
            {
                WriteSettingDecorators(resolver, setting, slug, Path.Combine(outDir, "profile.json"));
            }

            var jsonOptions = new JsonSerializerOptions { WriteIndented = true };
            var settingData = new { slug, displayName, id = settingId, forceLayoutId = (int?)profileId, unlockPackId, startingUnlockId, fixedDishId };
            File.WriteAllText(Path.Combine(outDir, "setting.json"), JsonSerializer.Serialize(settingData, jsonOptions));
            return (slug, displayName, settingId);
        }

        // No forced layout: at request time, the web layer picks one of the shared/standard layout
        // profiles at random-by-seed (LayoutSeed.LayoutIdFromSeed) - see ExtractStandardLayouts.
        return WriteSynthetic(outputRoot, slug, displayName, settingId, unlockPackId, startingUnlockId, fixedDishId);
    }

    /// <summary>
    /// Writes outputRoot/&lt;slug&gt;/setting.json with forceLayoutId: null and no backing profile/graph
    /// files - the same shape Extract's no-ForceLayout branch produces for a real asset, but for a
    /// setting that has no corresponding RestaurantSetting asset at all. Used to synthesize the
    /// "Normal" setting that replaces several real settings which all resolved to this exact same
    /// shared-pool behaviour (and therefore produced byte-identical layouts) - see project-history.md.
    /// </summary>
    public static (string Slug, string DisplayName, int Id) WriteSynthetic(
        string outputRoot, string slug, string displayName, int id,
        int? unlockPackId = null, int? startingUnlockId = null, int? fixedDishId = null)
    {
        var outDir = Path.Combine(outputRoot, slug);
        Directory.CreateDirectory(outDir);
        var jsonOptions = new JsonSerializerOptions { WriteIndented = true };
        var settingData = new { slug, displayName, id, forceLayoutId = (int?)null, unlockPackId, startingUnlockId, fixedDishId };
        File.WriteAllText(Path.Combine(outDir, "setting.json"), JsonSerializer.Serialize(settingData, jsonOptions));
        return (slug, displayName, id);
    }

    /// <summary>
    /// RestaurantSetting.Decorators is an Odin blob (hand-decoded, session 24). Both settings below start with the same
    /// CountrysideDecorator.DecorationsConfiguration - 2 Scatters, Probability 0.5 and 0.2 (floats 0x3f000000 / 0x3e4ccccd) - and differ in
    /// OnlyDecorateLowerHalf (bakery: true = byte 01, santa-workshop: false = byte 00) and in what follows:
    ///   bakery:         BakeryDecorator.DecorationsConfiguration - Ingredients = the appliances at ReferencedUnityObjects[16..21];
    ///   santa-workshop: ConveyorDecorator.DecorationsConfiguration - Grabber, Belt, ShedInputPlaceholder, ShedOutputPlaceholder = [17..20] (the index FOLLOWS each field name in this blob).
    /// Only the RNG-relevant / layout-relevant parts are kept: decorators draw from the same RNG stream and can throw (=> the attempt is retried),
    /// and the conveyor changes features and places appliances. Merged into profile.json as "decorators".
    /// </summary>
    private static void WriteSettingDecorators(GuidResolver resolver, AssetYamlReader setting, string slug, string profilePath)
    {
        var refs = setting.ReferencedUnityObjectGuids();
        var decorators = new System.Text.Json.Nodes.JsonObject();
        if (slug != "upton-abbey")
        {
            decorators["countrysideScatterProbabilities"] = new System.Text.Json.Nodes.JsonArray(0.5, 0.2);
            decorators["countrysideOnlyLowerHalf"] = slug == "bakery";
        }

        if (slug == "upton-abbey")
        {
            // Upton's list: AppliancePlacerDecorator (one entry, (0, -3) = floats 00000000 / 0xc0400000 -> the appliance at refs[18], "Upton Rug"),
            // then Street/TrainStation decorators (scenery only, not modeled). The rug matters to the shop (BlockedByAppliance on Coffee Table etc).
            decorators["placedAppliances"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject
            {
                ["x"] = 0,
                ["y"] = -3,
                ["applianceId"] = ResolveAppliance(resolver, refs[18]).Id,
            });
        }
        else if (slug == "bakery")
        {
            var ingredientIds = new List<int>();
            for (var i = 16; i <= 21; i++)
            {
                ingredientIds.Add(ResolveAppliance(resolver, refs[i]).Id);
            }

            decorators["bakeryIngredientIds"] = new System.Text.Json.Nodes.JsonArray(ingredientIds.Select(x => (System.Text.Json.Nodes.JsonNode)x).ToArray());
        }
        else
        {
            decorators["conveyor"] = new System.Text.Json.Nodes.JsonObject
            {
                ["grabberId"] = ResolveAppliance(resolver, refs[17]).Id,
                ["beltId"] = ResolveAppliance(resolver, refs[18]).Id,
                ["shedInputPlaceholderId"] = ResolveAppliance(resolver, refs[19]).Id,
                ["shedOutputPlaceholderId"] = ResolveAppliance(resolver, refs[20]).Id,
            };
        }

        var profile = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(profilePath))!.AsObject();
        profile["decorators"] = decorators;
        File.WriteAllText(profilePath, profile.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Resolves RestaurantSetting.UnlockPack to its numeric UnlockPack ID, or null if unset (falls back to AssetReference.DefaultUnlockPack at request time - see game-domain-knowledge.md).</summary>
    private static int? ResolveUnlockPackId(GuidResolver resolver, string? guid) => ResolveUnlockId(resolver, guid);

    /// <summary>Resolves a Dish/UnlockCard/UnlockPack reference guid to its numeric ID field, or null if unset/unresolvable.</summary>
    private static int? ResolveUnlockId(GuidResolver resolver, string? guid)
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

    /// <summary>
    /// Extracts the fixed pool of "standard" layout profiles (AssetReference.FixedRunLayout in the
    /// decompiled source: Basic/Diner/Extended/Huge/Medium Layout) into a shared location, keyed by
    /// their numeric LayoutProfile ID, for settings that don't force a specific layout.
    /// </summary>
    public static void ExtractStandardLayouts(GuidResolver resolver, string assetsRoot, string outputRoot)
    {
        string[] standardLayoutAssetNames =
        [
            "Basic Layout.asset", "Diner Layout.asset", "Extended Layout.asset",
            "Huge Layout.asset", "Medium Layout.asset",
        ];

        var sharedDir = Path.Combine(outputRoot, "_shared-layouts");
        foreach (var assetName in standardLayoutAssetNames)
        {
            var path = FindAssetByName(assetsRoot, assetName);
            var guid = ReadMetaGuid(path);
            var id = ExtractProfileAndGraph(resolver, guid, outDir: null, idOnlyDirName: sharedDir);
            Console.WriteLine($"  Extracted shared layout '{assetName}' (id {id})");
        }
    }

    /// <summary>Extracts a LayoutProfile + its graph to outDir/profile.json and outDir/graph.json. Returns the profile's ID.</summary>
    private static int ExtractProfileAndGraph(GuidResolver resolver, string layoutProfileGuid, string? outDir, string? idOnlyDirName = null)
    {
        var profilePath = resolver.Resolve(layoutProfileGuid);
        var profile = AssetYamlReader.Load(profilePath, layoutProfileGuid);
        var profileId = profile.Int("ID");

        // idOnlyDirName lets callers (the shared standard-layout pool) key the output directory by
        // the profile's own ID, which isn't known until after loading the asset.
        outDir = idOnlyDirName is not null ? Path.Combine(idOnlyDirName, profileId.ToString()) : outDir!;
        Directory.CreateDirectory(outDir);
        var jsonOptions = new JsonSerializerOptions { WriteIndented = true };

        var tableGuid = profile.Reference("Table") ?? throw new InvalidOperationException("LayoutProfile has no Table");
        var counterGuid = profile.Reference("Counter") ?? throw new InvalidOperationException("LayoutProfile has no Counter");
        var requiredGuids = profile.ReferenceList("RequiredAppliances");

        var profileData = new
        {
            id = profileId,
            maximumTables = profile.Int("MaximumTables"),
            tableApplianceId = ResolveAppliance(resolver, tableGuid).Id,
            counterApplianceId = ResolveAppliance(resolver, counterGuid).Id,
            requiredApplianceIds = requiredGuids.Select(g => ResolveAppliance(resolver, g).Id).ToList(),
        };
        File.WriteAllText(Path.Combine(outDir, "profile.json"), JsonSerializer.Serialize(profileData, jsonOptions));

        var graphGuid = profile.Reference("Graph") ?? throw new InvalidOperationException("LayoutProfile has no Graph");
        var graphData = ExtractGraph(resolver, graphGuid);
        File.WriteAllText(Path.Combine(outDir, "graph.json"), JsonSerializer.Serialize(graphData, jsonOptions));

        return profileId;
    }

    /// <summary>
    /// GenericLocalisation-derived assets (RestaurantSetting among them) store their player-facing
    /// title in a per-locale child asset referenced from serializationData.ReferencedUnityObjects -
    /// NOT in m_Name, which is just the internal/editor object name (e.g. "February Setting" vs the
    /// real in-game title "Romantic"). Each child asset is plain YAML with Locale/Name/Description
    /// fields (Locale: 1 = English), so this avoids needing to decode the Odin-serialized blob at all.
    /// Returns null if no English child asset is found (falls back to m_Name).
    /// </summary>
    private static string? ResolveEnglishDisplayName(GuidResolver resolver, AssetYamlReader asset)
    {
        const int englishLocale = 1;
        foreach (var guid in asset.ReferencedUnityObjectGuids())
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

        return null;
    }

    /// <summary>
    /// Resolves an appliance reference to its (Id, display name) pair, using the same per-locale
    /// child-asset resolution as ResolveEnglishDisplayName (Appliance assets are
    /// GenericLocalisation-derived, same shape as RestaurantSetting), and records the pair into
    /// KnownAppliances for WriteAppliancesFile. Falls back to "Provider" (NOT m_Name) when no
    /// English child asset has a name - the one appliance ID known to hit this fallback
    /// ("Item Source Reservation") has a blank English name in every locale AND an m_Name that's
    /// just internal dev jargon (same "internal name != player-facing name" problem
    /// ResolveEnglishDisplayName exists to solve for settings, see its doc comment) - it's a
    /// generic ingredient-provider placeholder slot, not a concrete named appliance, so "Provider"
    /// is a synthesized label, deliberately not m_Name.
    /// </summary>
    private static (int Id, string Name) ResolveAppliance(GuidResolver resolver, string guid)
    {
        var path = resolver.Resolve(guid);
        var reader = AssetYamlReader.Load(path, guid);
        var id = reader.Int("ID");

        var name = ResolveEnglishDisplayName(resolver, reader);
        if (string.IsNullOrWhiteSpace(name))
        {
            name = "Provider";
        }

        KnownAppliances[id] = name;
        return (id, name);
    }

    /// <summary>Serializes every appliance (Id, Name) pair discovered across the whole extractor run to appliances.json.</summary>
    public static void WriteAppliancesFile(string outputRoot)
    {
        var jsonOptions = new JsonSerializerOptions { WriteIndented = true };
        File.WriteAllText(Path.Combine(outputRoot, "appliances.json"), JsonSerializer.Serialize(KnownAppliances, jsonOptions));
    }

    private static object ExtractGraph(GuidResolver resolver, string graphGuid)
    {
        var graphPath = resolver.Resolve(graphGuid);
        var graphReader = AssetYamlReader.Load(graphPath, graphGuid);
        var nodeGuids = graphReader.ReferenceList("nodes");

        var nodes = new List<object>();
        string? outputNodeId = null;

        foreach (var nodeGuid in nodeGuids)
        {
            if (!resolver.TryResolve(nodeGuid, out var nodePath))
            {
                Console.WriteLine($"  WARNING: node guid {nodeGuid} has no resolvable asset, skipping.");
                continue;
            }

            var node = AssetYamlReader.Load(nodePath, nodeGuid);
            string typeName;
            try
            {
                typeName = node.GetName();
            }
            catch
            {
                Console.WriteLine($"  WARNING: node {nodeGuid} has no m_Name (likely a broken/orphaned node), skipping.");
                continue;
            }

            if (!ModuleParamFields.ContainsKey(typeName))
            {
                Console.WriteLine($"  WARNING: unrecognised module type '{typeName}' (node {nodeGuid}), skipping.");
                continue;
            }

            // A node with a missing/broken script reference (m_Script: {fileID: 0}) still has
            // m_Name but none of its actual fields - detectable because even a functional node with
            // zero params (Output, Recentre Layout) always has FixSeed from the LayoutModule base.
            if (!node.TryScalar("FixSeed", out _))
            {
                Console.WriteLine($"  WARNING: node {nodeGuid} ('{typeName}') has no FixSeed field - likely an orphaned/broken node with a missing script reference, skipping.");
                continue;
            }

            var ports = node.Ports();
            string? inputId = ports.TryGetValue("Input", out var inputConns) && inputConns.Count > 0 ? inputConns[0].NodeGuid : null;
            List<string>? appendFrom = ports.TryGetValue("AppendFrom", out var appendConns)
                ? appendConns.Select(c => c.NodeGuid).ToList()
                : null;

            var fixSeed = node.TryScalar("FixSeed", out var fixSeedStr) ? int.Parse(fixSeedStr) : 0;

            var paramValues = new Dictionary<string, int>();
            foreach (var field in ModuleParamFields[typeName])
            {
                paramValues[field] = node.Int(field);
            }

            nodes.Add(new
            {
                id = nodeGuid,
                type = typeName,
                input = inputId,
                appendFrom,
                fixSeed,
                @params = paramValues,
            });

            if (typeName == "Output")
            {
                outputNodeId = nodeGuid;
            }
        }

        return new { outputNodeId, nodes };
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

    private static string ReadMetaGuid(string assetPath)
    {
        var metaText = File.ReadAllText(assetPath + ".meta");
        var match = System.Text.RegularExpressions.Regex.Match(metaText, @"guid:\s*([0-9a-f]{32})");
        return match.Success ? match.Groups[1].Value : throw new InvalidOperationException($"No guid found in {assetPath}.meta");
    }
}
