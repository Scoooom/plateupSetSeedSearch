using PlateUpSeedTools.Engine.Shop;
using Xunit;

namespace PlateUpSeedTools.Engine.Tests;

/// <summary>Kitchen.Seasons.Dates as dumped from the real game by GTL's shop sim: Halloween Oct 12-Nov 17, Christmas Dec 10-Dec 31 and Jan 1-5.</summary>
public class ShopSeasonsTests
{
    [Theory]
    [InlineData(2026, 10, 11, ShopSeasons.Normal)]
    [InlineData(2026, 10, 12, ShopSeasons.Halloween)]
    [InlineData(2026, 10, 31, ShopSeasons.Halloween)]
    [InlineData(2026, 11, 17, ShopSeasons.Halloween)]
    [InlineData(2026, 11, 18, ShopSeasons.Normal)]
    [InlineData(2026, 12, 9, ShopSeasons.Normal)]
    [InlineData(2026, 12, 10, ShopSeasons.Christmas)]
    [InlineData(2026, 12, 11, ShopSeasons.Christmas)]
    [InlineData(2026, 12, 31, ShopSeasons.Christmas)]
    [InlineData(2027, 1, 1, ShopSeasons.Christmas)]
    [InlineData(2027, 1, 5, ShopSeasons.Christmas)]
    [InlineData(2027, 1, 6, ShopSeasons.Normal)]
    [InlineData(2026, 7, 4, ShopSeasons.Normal)]
    public void FromDateMatchesTheGamesTable(int y, int m, int d, int expected) =>
        Assert.Equal(expected, ShopSeasons.FromDate(new DateTime(y, m, d)));

    [Theory]
    [InlineData(null, true, ShopSeasons.Normal)]
    [InlineData("", true, ShopSeasons.Normal)]
    [InlineData("Halloween", true, ShopSeasons.Halloween)]
    [InlineData(" christmas ", true, ShopSeasons.Christmas)]
    [InlineData("easter", false, ShopSeasons.Normal)]
    public void TryParseAcceptsKnownNamesAndTreatsBlankAsNormal(string? name, bool ok, int expected)
    {
        Assert.Equal(ok, ShopSeasons.TryParse(name, out var season));
        Assert.Equal(expected, season);
    }
}
