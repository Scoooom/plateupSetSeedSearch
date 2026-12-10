using PlateUpSeedTools.Engine.Data;
using PlateUpSeedTools.Engine.LayoutMatching;
using PlateUpSeedTools.Engine.Layouts;
using PlateUpSeedTools.Engine.Seeding;
using Xunit;

namespace PlateUpSeedTools.Engine.Tests;

public class LayoutMatchSearcherTests
{
    private const int DinerProfileId = -80202533;

    private static GameDataRepository CreateRepository() =>
        new(Path.Combine(AppContext.BaseDirectory, "data", "settings"));

    [Fact]
    public void FourRotationsReturnToTheOriginal()
    {
        var repo = CreateRepository();
        var shape = LayoutMatchSearcher.BuildShape(repo, "normal", new Seed("gy3hx79m").IntValue)!.Value.Shape;

        var r90 = shape.Rotate90();
        Assert.Equal(shape.Rows, r90.Cols);
        Assert.Equal(shape.Cols, r90.Rows);
        Assert.NotEqual(shape.Key(), r90.Key());
        Assert.Equal(shape.Key(), r90.Rotate90().Rotate90().Rotate90().Key());
    }

    [Fact]
    public void GeneratedShapeHasFrontDoorAndMatchesItself()
    {
        var repo = CreateRepository();
        var shape = LayoutMatchSearcher.BuildShape(repo, "normal", new Seed("gy3hx79m").IntValue)!.Value.Shape;

        Assert.Equal(13, shape.Cols);
        Assert.Equal(9, shape.Rows);
        Assert.Equal(1, shape.HEdges.Concat(shape.VEdges).Count(e => e == LayoutShape.EdgeFrontDoor));
        Assert.Equal(0, shape.Distance(shape));
        Assert.Null(shape.Distance(shape.Rotate90()));
    }

    [Fact]
    public void UnknownTargetEdgesAreIgnored()
    {
        var repo = CreateRepository();
        var shape = LayoutMatchSearcher.BuildShape(repo, "normal", new Seed("gy3hx79m").IntValue)!.Value.Shape;
        var target = new LayoutShape(shape.Cols, shape.Rows, (byte[])shape.Tiles.Clone(), (byte[])shape.HEdges.Clone(), (byte[])shape.VEdges.Clone());

        target.HEdges[0] = target.HEdges[0] == LayoutShape.EdgeWall ? LayoutShape.EdgeOpen : LayoutShape.EdgeWall;
        Assert.Equal(2, target.Distance(shape));

        target.HEdges[0] = LayoutShape.EdgeUnknown;
        Array.Fill(target.Tiles, LayoutShape.TileUnknownType);
        Assert.Equal(0, target.Distance(shape));
    }

    [Fact]
    public void FindsAnExactMatchForARotatedTarget()
    {
        var repo = CreateRepository();
        var dinerHash = Enumerable.Range(1, 1000)
            .First(i => LayoutSeed.LayoutIdFromSeed(Seed.FromIntValue(i)) == DinerProfileId);
        var target = LayoutMatchSearcher.BuildShape(repo, "normal", dinerHash)!.Value.Shape.Rotate90();

        var state = new LayoutMatchState();
        LayoutMatchSearcher.Search(repo, new LayoutMatchRequest("normal", target, MaxSeeds: 20_000), state, CancellationToken.None);

        var best = state.Snapshot().First();
        Assert.Equal(0, best.Distance);
        Assert.Equal(DinerProfileId, best.ProfileId);
        Assert.Equal(90, best.RotationDegrees);
        Assert.Equal(target.Key(), best.Shape.Rotate90().Key());
    }

    [Fact]
    public void RejectsASizeNoProfileProduces()
    {
        var repo = CreateRepository();
        var target = LayoutShape.Empty(3, 3);

        var error = Assert.Throws<ArgumentException>(() =>
            LayoutMatchSearcher.Search(repo, new LayoutMatchRequest("normal", target), new LayoutMatchState(), CancellationToken.None));
        Assert.Contains("13x9", error.Message);
    }

    [Fact]
    public void TypeableSeedReproducesTheHash()
    {
        var hash = new Seed("gy3hx79m").IntValue;
        var typed = LayoutMatchSearcher.TypeableSeedFor(hash);

        Assert.NotNull(typed);
        Assert.Equal(hash, new Seed(typed!).IntValue);
    }
}
