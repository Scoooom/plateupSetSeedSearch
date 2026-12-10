using PlateUpSeedTools.Engine.Layouts;

namespace PlateUpSeedTools.Engine.LayoutMatching;

/// <summary>
/// A layout reduced to what a player can see on an HQ blueprint: which grid tiles exist, what's on
/// every tile-to-tile boundary (nothing / wall / door / hatch / front door), and optionally each
/// tile's room type. Rooms themselves are implicit (tiles joined by Open edges). Used both for a
/// generated layout and for a user-drawn/image-recognised target, so the two can be compared edge
/// by edge - see <see cref="Distance"/>.
///
/// Grid convention: column 0 is the left, row 0 is the TOP (screen orientation, i.e. the highest
/// layout Y - same way up as the previewer's PNG). Edge arrays:
///   HEdges[r * Cols + c]       = the boundary on the top side of tile (c, r); r in 0..Rows (Rows = bottom edge of the last row)
///   VEdges[r * (Cols + 1) + c] = the boundary on the left side of tile (c, r); c in 0..Cols
/// </summary>
public sealed class LayoutShape
{
    public const byte EdgeOpen = 0;
    public const byte EdgeWall = 1;
    public const byte EdgeDoor = 2;
    public const byte EdgeHatch = 3;
    public const byte EdgeFrontDoor = 4;

    /// <summary>Target-only: "don't know / don't care" - skipped by <see cref="Distance"/>.</summary>
    public const byte EdgeUnknown = 255;

    public const byte TileAbsent = 0;
    public const byte TileOther = 1;
    public const byte TileKitchen = 2;
    public const byte TileDining = 3;

    /// <summary>Target-only: tile exists but its room type isn't specified - type is skipped by <see cref="Distance"/>.</summary>
    public const byte TileUnknownType = 255;

    public int Cols { get; }

    public int Rows { get; }

    public byte[] Tiles { get; }

    public byte[] HEdges { get; }

    public byte[] VEdges { get; }

    public LayoutShape(int cols, int rows, byte[] tiles, byte[] hEdges, byte[] vEdges)
    {
        if (cols <= 0 || rows <= 0)
        {
            throw new ArgumentException("Shape must have at least one row and column.");
        }

        if (tiles.Length != cols * rows || hEdges.Length != (rows + 1) * cols || vEdges.Length != rows * (cols + 1))
        {
            throw new ArgumentException($"Array sizes don't match a {cols}x{rows} grid.");
        }

        Cols = cols;
        Rows = rows;
        Tiles = tiles;
        HEdges = hEdges;
        VEdges = vEdges;
    }

    public static LayoutShape Empty(int cols, int rows) =>
        new(cols, rows, new byte[cols * rows], new byte[(rows + 1) * cols], new byte[rows * (cols + 1)]);

    public byte Tile(int c, int r) => Tiles[r * Cols + c];

    public byte Top(int c, int r) => HEdges[r * Cols + c];

    public byte Bottom(int c, int r) => HEdges[(r + 1) * Cols + c];

    public byte Left(int c, int r) => VEdges[r * (Cols + 1) + c];

    public byte Right(int c, int r) => VEdges[r * (Cols + 1) + c + 1];

    /// <summary>
    /// Converts a generated layout. Doors of every kind (front door excluded) collapse to
    /// <see cref="EdgeDoor"/> - the blueprint draws them all the same way.
    /// </summary>
    public static LayoutShape FromBlueprint(LayoutBlueprint blueprint)
    {
        var minX = int.MaxValue;
        var maxX = int.MinValue;
        var minY = int.MaxValue;
        var maxY = int.MinValue;
        foreach (var (pos, room) in blueprint.Tiles)
        {
            if (room.Type == RoomType.NoRoom)
            {
                continue;
            }

            minX = Math.Min(minX, pos.X);
            maxX = Math.Max(maxX, pos.X);
            minY = Math.Min(minY, pos.Y);
            maxY = Math.Max(maxY, pos.Y);
        }

        if (minX == int.MaxValue)
        {
            throw new ArgumentException("Blueprint has no tiles.");
        }

        var cols = maxX - minX + 1;
        var rows = maxY - minY + 1;
        var shape = Empty(cols, rows);
        var roomIds = new int[cols * rows];
        var present = new bool[cols * rows];

        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                var room = blueprint[minX + c, maxY - r];
                if (room.Type == RoomType.NoRoom)
                {
                    continue;
                }

                present[r * cols + c] = true;
                roomIds[r * cols + c] = room.Id;
                shape.Tiles[r * cols + c] = room.Type switch
                {
                    RoomType.Kitchen => TileKitchen,
                    RoomType.Dining => TileDining,
                    _ => TileOther,
                };
            }
        }

        byte Boundary(int c1, int r1, int c2, int r2)
        {
            var in1 = c1 >= 0 && c1 < cols && r1 >= 0 && r1 < rows && present[r1 * cols + c1];
            var in2 = c2 >= 0 && c2 < cols && r2 >= 0 && r2 < rows && present[r2 * cols + c2];
            if (!in1 && !in2)
            {
                return EdgeOpen;
            }

            if (in1 && in2 && roomIds[r1 * cols + c1] == roomIds[r2 * cols + c2])
            {
                return EdgeOpen;
            }

            return EdgeWall;
        }

        for (var r = 0; r <= rows; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                shape.HEdges[r * cols + c] = Boundary(c, r - 1, c, r);
            }
        }

        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c <= cols; c++)
            {
                shape.VEdges[r * (cols + 1) + c] = Boundary(c - 1, r, c, r);
            }
        }

        foreach (var feature in blueprint.Features)
        {
            byte label;
            if (feature.Type == FeatureType.FrontDoor)
            {
                label = EdgeFrontDoor;
            }
            else if (feature.Type == FeatureType.Hatch)
            {
                label = EdgeHatch;
            }
            else if (feature.Type.IsDoor())
            {
                label = EdgeDoor;
            }
            else
            {
                continue;
            }

            var c1 = feature.Tile1.X - minX;
            var r1 = maxY - feature.Tile1.Y;
            var c2 = feature.Tile2.X - minX;
            var r2 = maxY - feature.Tile2.Y;
            if (c1 == c2 && Math.Abs(r1 - r2) == 1)
            {
                var r = Math.Max(r1, r2);
                if (c1 >= 0 && c1 < cols && r >= 0 && r <= rows)
                {
                    shape.HEdges[r * cols + c1] = label;
                }
            }
            else if (r1 == r2 && Math.Abs(c1 - c2) == 1)
            {
                var c = Math.Max(c1, c2);
                if (r1 >= 0 && r1 < rows && c >= 0 && c <= cols)
                {
                    shape.VEdges[r1 * (cols + 1) + c] = label;
                }
            }
        }

        return shape;
    }

    /// <summary>The same layout turned 90 degrees clockwise.</summary>
    public LayoutShape Rotate90()
    {
        var rotated = Empty(Rows, Cols);
        var newCols = Rows;
        for (var r = 0; r < Rows; r++)
        {
            for (var c = 0; c < Cols; c++)
            {
                var nc = Rows - 1 - r;
                var nr = c;
                rotated.Tiles[nr * newCols + nc] = Tile(c, r);

                // top -> right, right -> bottom, bottom -> left, left -> top
                rotated.VEdges[nr * (newCols + 1) + nc + 1] = Top(c, r);
                rotated.HEdges[(nr + 1) * newCols + nc] = Right(c, r);
                rotated.VEdges[nr * (newCols + 1) + nc] = Bottom(c, r);
                rotated.HEdges[nr * newCols + nc] = Left(c, r);
            }
        }

        return rotated;
    }

    /// <summary>This shape at 0, 90, 180 and 270 degrees clockwise.</summary>
    public IReadOnlyList<LayoutShape> AllRotations()
    {
        var r90 = Rotate90();
        var r180 = r90.Rotate90();
        return [this, r90, r180, r180.Rotate90()];
    }

    /// <summary>
    /// How different <paramref name="candidate"/> is from this shape (treated as the target), or
    /// null when the grids aren't the same size. 0 = identical in every specified detail. Each
    /// mismatched boundary costs 2, a tile present in one but not the other costs 4, a wrong room
    /// type costs 1. Target edges/types marked unknown are skipped.
    /// </summary>
    public int? Distance(LayoutShape candidate, int giveUpAbove = int.MaxValue)
    {
        if (candidate.Cols != Cols || candidate.Rows != Rows)
        {
            return null;
        }

        var total = 0;
        for (var i = 0; i < HEdges.Length; i++)
        {
            var t = HEdges[i];
            if (t != EdgeUnknown && t != candidate.HEdges[i])
            {
                total += 2;
            }
        }

        if (total > giveUpAbove)
        {
            return total;
        }

        for (var i = 0; i < VEdges.Length; i++)
        {
            var t = VEdges[i];
            if (t != EdgeUnknown && t != candidate.VEdges[i])
            {
                total += 2;
            }
        }

        if (total > giveUpAbove)
        {
            return total;
        }

        for (var i = 0; i < Tiles.Length; i++)
        {
            var t = Tiles[i];
            var cand = candidate.Tiles[i];
            if ((t == TileAbsent) != (cand == TileAbsent))
            {
                total += 4;
            }
            else if (t != TileAbsent && t != TileUnknownType && t != cand)
            {
                total += 1;
            }
        }

        return total;
    }

    /// <summary>A string identifying this exact shape (same string = same layout as drawn on a blueprint).</summary>
    public string Key() =>
        $"{Cols}x{Rows}:{Convert.ToHexString(Tiles)}:{Convert.ToHexString(HEdges)}:{Convert.ToHexString(VEdges)}";
}
