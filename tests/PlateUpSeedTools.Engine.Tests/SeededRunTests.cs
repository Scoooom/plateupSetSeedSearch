using System.Text.Json;
using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.Seeding;
using Xunit;

namespace PlateUpSeedTools.Engine.Tests;

/// <summary>Replays GTL's seeded-run dump (the game's own weekly logic for every week x season) through the engine port.</summary>
public class SeededRunTests
{
    private sealed class Row
    {
        public int Season { get; init; }

        public int Week { get; init; }

        public int Source { get; init; }

        public string Seed { get; init; } = "";

        public bool SeasonalOverride { get; init; }

        public int SettingId { get; init; }
    }

    private sealed class Fixture
    {
        public List<Row> Weeks { get; init; } = [];
    }

    [Fact]
    public void EngineMatchesTheGamesWeeklySeedAndSettingForEveryWeekAndSeason()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "SeededRuns_1_6.json");
        var fixture = JsonSerializer.Deserialize<Fixture>(File.ReadAllText(path), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var repo = new GameDataRepository(Path.Combine(AppContext.BaseDirectory, "data", "settings"));
        var data = repo.SeededRunData;
        Assert.True(fixture.Weeks.Count >= 150 && data.Settings.Count > 0);

        var mismatches = new List<string>();
        foreach (var row in fixture.Weeks)
        {
            var seed = SeededRuns.GenerateSeed(row.Source);
            // The game's year*100 + week source, resolved through the same code path production uses (pick any date; only Source matters here).
            var settingId = row.SeasonalOverride
                ? SeededRuns.SeasonalSetting(seed, row.Season, data.Settings)?.Id ?? 0
                : SeededRuns.NormalSettingId(seed, data.FixedRunSettings);
            if (seed.Value != row.Seed || settingId != row.SettingId)
            {
                mismatches.Add($"season{row.Season}/week{row.Week}: game {row.Seed}/{row.SettingId} engine {seed.Value}/{settingId}");
            }
        }

        Assert.True(mismatches.Count == 0, $"{mismatches.Count}/{fixture.Weeks.Count} diverged:\n" + string.Join("\n", mismatches.Take(10)));
    }

    [Fact]
    public void WeeklySourceUsesTheGamesWeekRule()
    {
        // GTL ran on 2026-12-11 and the game reported week 50 of 2026 (FirstDay rule, Monday start).
        Assert.Equal(202650, SeededRuns.WeeklySource(new DateTime(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc)));
    }
}
