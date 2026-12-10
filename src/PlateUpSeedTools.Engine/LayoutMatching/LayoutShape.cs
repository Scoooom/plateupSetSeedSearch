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

    // ---- comparison ---------------------------------------------------------------------------

    /// <summary>Cost of one tile that lands in a different room than in the target.</summary>
    public const int WrongRoomTileCost = 2;

    /// <summary>Cost of a door/hatch/front door one tile away from where the target has it.</summary>
    public const int NearbyFeatureCost = 1;

    /// <summary>Cost of a door/hatch/front door the other layout doesn't have anywhere near (each side counts).</summary>
    public const int MissingFeatureCost = 3;

    /// <summary>Cost of a tile that exists in one layout and not the other.</summary>
    public const int TilePresenceCost = 4;

    /// <summary>Cost of a tile whose room type differs (only where the target specifies one).</summary>
    public const int RoomTypeCost = 1;

    private readonly record struct FeatureAt(bool Horizontal, int Line, int Along, byte Type);

    private sealed record Analysis(int[] RoomOf, int RoomCount, FeatureAt[] Features);

    // A reference (not a struct) so the lazy cache is safe when one target is compared from many
    // threads at once: worst case two threads compute it, and assigning a reference is atomic.
    private Analysis? _analysis;

    /// <summary>
    /// Rooms (tiles joined through open boundaries; a door, hatch or wall separates rooms) and the
    /// list of doors/hatches/front doors. Cached - a shape isn't modified after it's compared.
    /// </summary>
    private Analysis Analyse()
    {
        if (_analysis is { } cached)
        {
            return cached;
        }

        var roomOf = new int[Cols * Rows];
        Array.Fill(roomOf, -1);
        var rooms = 0;
        var stack = new Stack<int>();
        for (var start = 0; start < roomOf.Length; start++)
        {
            if (Tiles[start] == TileAbsent || roomOf[start] >= 0)
            {
                continue;
            }

            roomOf[start] = rooms;
            stack.Push(start);
            while (stack.Count > 0)
            {
                var i = stack.Pop();
                int c = i % Cols, r = i / Cols;
                if (c > 0 && Joins(Left(c, r))) Visit(i - 1);
                if (c < Cols - 1 && Joins(Right(c, r))) Visit(i + 1);
                if (r > 0 && Joins(Top(c, r))) Visit(i - Cols);
                if (r < Rows - 1 && Joins(Bottom(c, r))) Visit(i + Cols);
            }

            rooms++;
        }

        var features = new List<FeatureAt>();
        for (var r = 0; r <= Rows; r++)
        {
            for (var c = 0; c < Cols; c++)
            {
                var e = HEdges[r * Cols + c];
                if (e is EdgeDoor or EdgeHatch or EdgeFrontDoor)
                {
                    features.Add(new FeatureAt(true, r, c, e));
                }
            }
        }

        for (var r = 0; r < Rows; r++)
        {
            for (var c = 0; c <= Cols; c++)
            {
                var e = VEdges[r * (Cols + 1) + c];
                if (e is EdgeDoor or EdgeHatch or EdgeFrontDoor)
                {
                    features.Add(new FeatureAt(false, c, r, e));
                }
            }
        }

        var result = new Analysis(roomOf, rooms, features.ToArray());
        _analysis = result;
        return result;

        // Unknown counts as open here: it doesn't split a room.
        static bool Joins(byte e) => e is EdgeOpen or EdgeUnknown;

        void Visit(int j)
        {
            if (Tiles[j] != TileAbsent && roomOf[j] < 0)
            {
                roomOf[j] = rooms;
                stack.Push(j);
            }
        }
    }

    /// <summary>
    /// How different <paramref name="candidate"/> is from this shape (treated as the target), or
    /// null when the grids aren't the same size. 0 = same rooms, same doors/hatches/front door,
    /// same room types where the target gives them. Measured the way a player would judge it:
    ///  - rooms: pair each target room with the candidate room it overlaps most; every tile left
    ///    in the "wrong" room costs <see cref="WrongRoomTileCost"/>. A wall one tile out of place
    ///    costs one strip of tiles; a missing or extra wall costs the whole smaller room.
    ///  - doors/hatches/front door: same place free, one tile off <see cref="NearbyFeatureCost"/>,
    ///    otherwise <see cref="MissingFeatureCost"/> for each one only one layout has.
    ///  - room types (only where the target sets one): <see cref="RoomTypeCost"/> per tile.
    /// </summary>
    public int? Distance(LayoutShape candidate, int giveUpAbove = int.MaxValue)
    {
        if (candidate.Cols != Cols || candidate.Rows != Rows)
        {
            return null;
        }

        var (targetRoomOf, targetRooms, targetFeatures) = Analyse();
        var (candRoomOf, candRooms, candFeatures) = candidate.Analyse();

        var total = 0;
        var overlap = new int[targetRooms * candRooms];
        var bothPresent = 0;
        for (var i = 0; i < Tiles.Length; i++)
        {
            var t = Tiles[i];
            var cand = candidate.Tiles[i];
            if ((t == TileAbsent) != (cand == TileAbsent))
            {
                total += TilePresenceCost;
                continue;
            }

            if (t == TileAbsent)
            {
                continue;
            }

            bothPresent++;
            overlap[targetRoomOf[i] * candRooms + candRoomOf[i]]++;
            if (t != TileUnknownType && t != cand)
            {
                total += RoomTypeCost;
            }
        }

        // Greedy largest-overlap pairing - rooms are few and overlaps are usually lopsided, so this
        // matches what an optimal assignment would give in practice.
        var pairs = new List<(int Count, int T, int C)>();
        for (var tr = 0; tr < targetRooms; tr++)
        {
            for (var cr = 0; cr < candRooms; cr++)
            {
                var n = overlap[tr * candRooms + cr];
                if (n > 0)
                {
                    pairs.Add((n, tr, cr));
                }
            }
        }

        pairs.Sort((a, b) => b.Count.CompareTo(a.Count));
        var usedT = new bool[targetRooms];
        var usedC = new bool[candRooms];
        var matched = 0;
        foreach (var (count, tr, cr) in pairs)
        {
            if (!usedT[tr] && !usedC[cr])
            {
                usedT[tr] = true;
                usedC[cr] = true;
                matched += count;
            }
        }

        total += (bothPresent - matched) * WrongRoomTileCost;
        if (total > giveUpAbove)
        {
            return total;
        }

        total += FeatureCost(targetFeatures, candFeatures);
        return total;
    }

    private static int FeatureCost(FeatureAt[] target, FeatureAt[] candidate)
    {
        var usedT = new bool[target.Length];
        var usedC = new bool[candidate.Length];
        var cost = 0;

        // Exact positions first, then one tile off (along the same wall, or the same spot on a
        // wall shifted by one), so a nearby match never steals an exact one.
        foreach (var maxOffset in new[] { 0, 1 })
        {
            for (var i = 0; i < target.Length; i++)
            {
                if (usedT[i])
                {
                    continue;
                }

                for (var j = 0; j < candidate.Length; j++)
                {
                    if (usedC[j])
                    {
                        continue;
                    }

                    var a = target[i];
                    var b = candidate[j];
                    if (a.Type == b.Type && a.Horizontal == b.Horizontal
                        && Math.Abs(a.Line - b.Line) + Math.Abs(a.Along - b.Along) == maxOffset)
                    {
                        usedT[i] = true;
                        usedC[j] = true;
                        cost += maxOffset == 0 ? 0 : NearbyFeatureCost;
                        break;
                    }
                }
            }
        }

        cost += (usedT.Count(u => !u) + usedC.Count(u => !u)) * MissingFeatureCost;
        return cost;
    }

    /// <summary>A string identifying this exact shape (same string = same layout as drawn on a blueprint).</summary>
    public string Key() =>
        $"{Cols}x{Rows}:{Convert.ToHexString(Tiles)}:{Convert.ToHexString(HEdges)}:{Convert.ToHexString(VEdges)}";
}
