using System.Text.Json;
using System.Text.Json.Nodes;

namespace PlateUpSeedTools.DataExtractor;

/// <summary>
/// Game data that does NOT exist in the game's assets because a Workshop mod registers it at runtime,
/// re-applied on top of the extracted card files so a re-extraction doesn't silently drop it.
///
/// Currently: Autumn Rush (Scoooom/steamModPUHasselFreeReplacement, AutumnRush/). KitchenLib generates
/// its IDs at load time, so they are not derivable from source; the values below were captured from a real
/// game with the mod loaded via GroundTruthLogger's AUTUMN_RUSH_* lines (v1.14.0). If the mod's name or
/// namespace ever changes, KitchenLib's IDs change with it and these must be re-captured.
/// </summary>
internal static class ModDefinedData
{
    private const int AutumnRushCardId = -794975431;
    private const int AutumnRushPackId = 173815062;          // composite
    private const int AutumnRushDailyDishesId = 1530960941;  // modular
    private const int AutumnDishCardsId = -320463696;        // vanilla pack the daily set is derived from
    private static readonly int[] RushCardIds = [-37551439, -53330922, 2079763934]; // Dinner/Lunch/Morning Rush: the cards Turbo Mode blocks
    private const int FranchiseId = 1355831133, ThemeId = 786043106, NormalId = 1659224512;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
    };

    public static void Apply(string outputRoot)
    {
        var cards = Path.Combine(outputRoot, "cards");
        AddAutumnRushCard(Path.Combine(cards, "unlocks.json"));
        AddAutumnRushPacks(Path.Combine(cards, "packs.json"));
        AddAutumnRushSchedule(Path.Combine(cards, "card-schedules.json"));
        Console.WriteLine("  Re-applied mod-defined Autumn Rush data (card, packs, schedule)");
    }

    private static void AddAutumnRushCard(string path)
    {
        var unlocks = JsonNode.Parse(File.ReadAllText(path))!.AsArray();
        foreach (var u in unlocks.ToList())
        {
            if ((int)u!["id"]! == AutumnRushCardId) unlocks.Remove(u);
        }

        // The mod adds its card to exactly the cards Turbo Mode blocks (TurboBlockers).
        foreach (var u in unlocks)
        {
            if (RushCardIds.Contains((int)u!["id"]!))
            {
                u["blockedByIds"]!.AsArray().Add(AutumnRushCardId);
            }
        }

        unlocks.Add(new JsonObject
        {
            ["id"] = AutumnRushCardId, ["name"] = "Autumn Rush", ["kind"] = "UnlockCard",
            ["unlockGroup"] = 6, ["cardType"] = 6, ["isUnlockable"] = true, ["hasSubOptions"] = false,
            ["optionCard1Id"] = null, ["optionCard2Id"] = null, ["minimumFranchiseTier"] = 0,
            ["isSpecificFranchiseTier"] = false, ["blocksAllOtherFood"] = false,
            ["allowedFoodIds"] = new JsonArray(), ["requiresIds"] = new JsonArray(), ["blockedByIds"] = new JsonArray(),
            ["heatCardDisplayedNumber"] = 0, ["dishType"] = null, ["menuPhases"] = null,
            ["modOnly"] = true,
        });
        File.WriteAllText(path, unlocks.ToJsonString(Options));
    }

    private static void AddAutumnRushPacks(string path)
    {
        var packs = JsonNode.Parse(File.ReadAllText(path))!.AsObject();

        // Autumn's dish set, offered every day, without the encourage-card sorter (captured: Sorters =
        // Shuffle + Priority only, DayInterval=1), plus the mod's MissingCourseFilter (from its source,
        // v1.5.0): after day 4 a main, day 6 a starter, day 7 a dessert, if the menu has none.
        var daily = JsonNode.Parse(packs[AutumnDishCardsId.ToString()]!.ToJsonString())!.AsObject();
        daily["name"] = "Autumn Rush Daily Dishes";
        daily["condition"]!["dayInterval"] = 1;
        daily.Remove("sorterEncourageCard");
        daily["filter"]!["requiredPhaseByDay"] = new JsonObject { ["4"] = 1, ["6"] = 0, ["7"] = 2 };

        packs.Remove(AutumnRushDailyDishesId.ToString());
        packs.Remove(AutumnRushPackId.ToString());
        packs[AutumnRushDailyDishesId.ToString()] = daily;
        packs[AutumnRushPackId.ToString()] = new JsonObject
        {
            ["name"] = "Autumn Rush Pack", ["type"] = "composite",
            ["subPackIds"] = new JsonArray(FranchiseId, ThemeId, AutumnRushDailyDishesId, NormalId),
        };
        File.WriteAllText(path, packs.ToJsonString(Options));
    }

    private static void AddAutumnRushSchedule(string path)
    {
        var schedules = JsonNode.Parse(File.ReadAllText(path))!.AsArray();
        foreach (var s in schedules.ToList())
        {
            if ((string?)s!["slug"] == "autumn-rush") schedules.Remove(s);
        }
        schedules.Add(new JsonObject
        {
            ["slug"] = "autumn-rush", ["displayName"] = "Autumn Rush",
            ["packId"] = AutumnRushPackId, ["startingUnlockId"] = AutumnRushCardId,
        });
        File.WriteAllText(path, schedules.ToJsonString(Options) + "\n");
    }
}
