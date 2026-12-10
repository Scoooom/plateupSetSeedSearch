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

    // A cols x rows rectangle, outline walled, with a full-height wall at column `wallAt`.
    private static LayoutShape Split(int cols, int rows, int wallAt, byte tileType = LayoutShape.TileOther)
    {
        var shape = LayoutShape.Empty(cols, rows);
        Array.Fill(shape.Tiles, tileType);
        for (var c = 0; c < cols; c++)
        {
            shape.HEdges[c] = LayoutShape.EdgeWall;
            shape.HEdges[rows * cols + c] = LayoutShape.EdgeWall;
        }

        for (var r = 0; r < rows; r++)
        {
            shape.VEdges[r * (cols + 1)] = LayoutShape.EdgeWall;
            shape.VEdges[r * (cols + 1) + cols] = LayoutShape.EdgeWall;
            shape.VEdges[r * (cols + 1) + wallAt] = LayoutShape.EdgeWall;
        }

        return shape;
    }

    [Fact]
    public void AWallOneTileOutCostsOneStripOfTiles()
    {
        var target = Split(10, 7, 5, LayoutShape.TileUnknownType);

        Assert.Equal(0, target.Distance(Split(10, 7, 5)));
        Assert.Equal(7 * LayoutShape.WrongRoomTileCost, target.Distance(Split(10, 7, 6)));
        Assert.Equal(21 * LayoutShape.WrongRoomTileCost, target.Distance(Split(10, 7, 8)));
    }

    [Fact]
    public void AMissingWallCostsTheSmallerRoom()
    {
        var target = Split(10, 7, 3, LayoutShape.TileUnknownType);
        var noWall = Split(10, 7, 0); // column-0 "wall" is just the outline - one big room

        Assert.Equal(3 * 7 * LayoutShape.WrongRoomTileCost, target.Distance(noWall));
    }

    [Fact]
    public void ADoorOneTileOffCostsLessThanAMissingDoor()
    {
        var target = Split(10, 7, 5, LayoutShape.TileUnknownType);
        target.VEdges[2 * 11 + 5] = LayoutShape.EdgeDoor;

        var nearby = Split(10, 7, 5);
        nearby.VEdges[3 * 11 + 5] = LayoutShape.EdgeDoor;
        var none = Split(10, 7, 5);

        Assert.Equal(LayoutShape.NearbyFeatureCost, target.Distance(nearby));
        Assert.Equal(LayoutShape.MissingFeatureCost, target.Distance(none));
    }

    [Fact]
    public void RoomTypesOnlyCountWhereTheTargetGivesThem()
    {
        var target = Split(10, 7, 5, LayoutShape.TileUnknownType);
        target.Tiles[0] = LayoutShape.TileKitchen;

        Assert.Equal(LayoutShape.RoomTypeCost, target.Distance(Split(10, 7, 5, LayoutShape.TileDining)));
        Assert.Equal(0, target.Distance(Split(10, 7, 5, LayoutShape.TileKitchen)));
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
