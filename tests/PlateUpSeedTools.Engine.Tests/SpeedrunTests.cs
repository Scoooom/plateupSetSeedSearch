using System.Text.Json;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;
using Xunit;

namespace PlateUpSeedTools.Engine.Tests;

/// <summary>Replays GTL's weekly speedrun dump (the game's own seed/setting/dish per leaderboard week) through the engine port.</summary>
public class SpeedrunTests
{
    private sealed class Row
    {
        public int Week { get; init; }

        public string Seed { get; init; } = "";

        public int SettingId { get; init; }

        public int DishId { get; init; }
    }

    private sealed class Fixture
    {
        public List<Row> Weeks { get; init; } = [];
    }

    [Fact]
    public void EngineMatchesTheGamesSpeedrunSeedSettingAndDishForEveryWeek()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Speedrun_1_6.json");
        var fixture = JsonSerializer.Deserialize<Fixture>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        Assert.True(fixture.Weeks.Count >= 300 && repo.SeededRunData.SpeedrunDishIds.Count > 0);

        var bad = new List<string>();
        foreach (var row in fixture.Weeks)
        {
            var run = SeededRuns.Speedrun(repo.SeededRunData, row.Week)!;
            if (run.Seed != row.Seed || run.SettingId != row.SettingId || run.DishId != row.DishId)
            {
                bad.Add($"week{row.Week}: game {row.Seed}/{row.SettingId}/{row.DishId} engine {run.Seed}/{run.SettingId}/{run.DishId}");
            }
        }

        Assert.True(bad.Count == 0, $"{bad.Count}/{fixture.Weeks.Count} diverged:\n" + string.Join("\n", bad.Take(10)));
    }

    [Fact]
    public void SpeedrunWeekCountsWeeksSince6Jan2025()
    {
        // GTL ran at 2026-12-22 04:48 UTC and the game reported leaderboard week 102.
        Assert.Equal(102, SeededRuns.SpeedrunWeek(new DateTime(2026, 12, 22, 4, 48, 0, DateTimeKind.Utc)));
    }
}
