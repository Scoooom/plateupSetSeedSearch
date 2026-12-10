namespace PlateUpSeedTools.Engine.LayoutMatching;

/// <summary>Where the recognizer found the blueprint and what it read off it - also used to draw a debug overlay.</summary>
public sealed class BlueprintRecognition
{
    public required LayoutShape Shape { get; init; }

    /// <summary>Outer blueprint corners in image pixels, clockwise on screen, starting top-left-ish.</summary>
    public required (double X, double Y)[] OuterCorners { get; init; }

    /// <summary>Floor-area corners in image pixels (the grid spans exactly this quad), same order.</summary>
    public required (double X, double Y)[] FloorCorners { get; init; }

    /// <summary>Every grid size tried, best first, with its score (higher = grid lines line up better).</summary>
    public required IReadOnlyList<(int Cols, int Rows, double Score)> SizeScores { get; init; }

    public required IReadOnlyList<string> Warnings { get; init; }

    /// <summary>Maps a point in grid units (0..Cols, 0..Rows) to image pixels.</summary>
    public required Func<double, double, (double X, double Y)> GridToImage { get; init; }
}

/// <summary>
/// Reads an HQ blueprint (the blue floorplan item on the HQ layout table) out of a screenshot,
/// with plain image processing - no ML. Pipeline:
///  1. classify pixels by colour (blueprint floor / wall / white / door-swing / other),
///  2. take the biggest blueprint-coloured blob, fit its outline with a quadrilateral (the
///     blueprint is a rectangle seen at an angle and with perspective - the four longest straight
///     runs of its convex hull are the four sides, so a corner hidden behind a label is recovered
///     by intersecting the sides rather than needing to be visible),
///  3. undo the perspective (homography), trim the outer wall band to get the floor area,
///  4. pick the grid size (among sizes the setting's layouts actually come in) whose lines line up
///     with the faint white tile lines best,
///  5. look at every tile boundary: dark band = wall, white block = hatch, gap with a pale
///     quarter-circle swing next to it = door, nothing = open; on the outline, a gap = front door.
///     Boundaries covered by something else (labels, the player) are marked unknown, which the
///     search ignores.
/// Room types aren't read. Output is a draft for the user to correct, not a final answer.
/// </summary>
public static class BlueprintImageRecognizer
{
    private const byte ClassOther = 0;
    private const byte ClassFloor = 1;
    private const byte ClassWall = 2;
    private const byte ClassWhite = 3;
    private const byte ClassPale = 4;

    // Temporary edge label used between ReadEdges' two passes.
    private const byte PossibleDoor = 200;

    /// <param name="rgba">Width*Height*4 bytes, RGBA order.</param>
    /// <param name="candidateSizes">Grid sizes (cols, rows) layouts in the chosen setting come in - either orientation is tried.</param>
    /// <param name="forcedSize">If set, skip size detection and use exactly this (cols along the first side, rows along the second).</param>
    public static BlueprintRecognition Recognize(
        int width, int height, byte[] rgba,
        IReadOnlyList<(int Cols, int Rows)> candidateSizes,
        (int Cols, int Rows)? forcedSize = null)
    {
        var warnings = new List<string>();
        var classes = new byte[width * height];
        var lightness = new float[width * height];
        var value = new float[width * height];
        var saturation = new float[width * height];
        Classify(width, height, rgba, classes, lightness, value, saturation);

        var blob = LargestBlueprintBlob(width, height, classes);
        if (blob.Count < 400)
        {
            throw new BlueprintNotFoundException("Couldn't find a blueprint in the image (no large blue floorplan area).");
        }

        var hull = ConvexHull(blob);
        var outer = FitQuad(hull, width, height)
            ?? throw new BlueprintNotFoundException("Found something blue, but couldn't make out the blueprint's four sides.");

        var sampler = new Sampler(width, height, classes, lightness, value, saturation);
        var (floorCorners, wallHeight) = FindFloorQuad(outer, sampler);
        var floorH = Homography.FromUnitSquare(floorCorners);

        var sizes = new List<(int Cols, int Rows, double Score)>();
        if (forcedSize is { } forced)
        {
            sizes.Add((forced.Cols, forced.Rows, 0));
        }
        else
        {
            var (magU, magV) = GridSpectra(floorH, sampler);
            foreach (var (c, r) in candidateSizes.SelectMany(s => new[] { (s.Cols, s.Rows), (s.Rows, s.Cols) }).Distinct())
            {
                if (c < magU.Length && r < magV.Length)
                {
                    sizes.Add((c, r, magU[c] + magV[r]));
                }
            }

            if (sizes.Count == 0)
            {
                throw new ArgumentException("No usable candidate grid sizes given.");
            }

            sizes.Sort((a, b) => b.Score.CompareTo(a.Score));
            if (sizes.Count > 1 && sizes[0].Score - sizes[1].Score < 0.15)
            {
                warnings.Add($"Grid size was a close call ({sizes[0].Cols}x{sizes[0].Rows} vs {sizes[1].Cols}x{sizes[1].Rows}) - check the size.");
            }
        }

        var (cols, rows, _) = sizes[0];
        var shape = ReadEdges(floorH, sampler, cols, rows, wallHeight, warnings);

        return new BlueprintRecognition
        {
            Shape = shape,
            OuterCorners = outer,
            FloorCorners = floorCorners,
            SizeScores = sizes,
            Warnings = warnings,
            GridToImage = (gx, gy) => floorH.Map(gx / cols, gy / rows),
        };
    }

    // ---- 1. pixel classes -------------------------------------------------------------------

    private static void Classify(int width, int height, byte[] rgba, byte[] classes, float[] lightness, float[] value, float[] saturation)
    {
        for (var i = 0; i < width * height; i++)
        {
            var r = rgba[i * 4] / 255f;
            var g = rgba[i * 4 + 1] / 255f;
            var b = rgba[i * 4 + 2] / 255f;
            var max = Math.Max(r, Math.Max(g, b));
            var min = Math.Min(r, Math.Min(g, b));
            var v = max;
            var s = max <= 0 ? 0 : (max - min) / max;
            float hue;
            if (max == min)
            {
                hue = 0;
            }
            else if (max == r)
            {
                hue = 60 * ((g - b) / (max - min) % 6);
            }
            else if (max == g)
            {
                hue = 60 * ((b - r) / (max - min) + 2);
            }
            else
            {
                hue = 60 * ((r - g) / (max - min) + 4);
            }

            if (hue < 0)
            {
                hue += 360;
            }

            lightness[i] = v - s;
            value[i] = v;
            saturation[i] = s;
            var blueHue = hue is >= 188 and <= 218;
            byte cls;
            if (blueHue && s >= 0.40f && v >= 0.76f)
            {
                cls = ClassFloor;
            }
            else if (blueHue && s >= 0.42f && v >= 0.42f && v < 0.76f)
            {
                cls = ClassWall;
            }
            else if (s < 0.12f && v >= 0.88f)
            {
                cls = ClassWhite;
            }
            else if (hue is >= 190 and <= 230 && s is >= 0.12f and < 0.40f && v >= 0.82f)
            {
                cls = ClassPale;
            }
            else
            {
                cls = ClassOther;
            }

            classes[i] = cls;
        }
    }

    // ---- 2. blob + outline -------------------------------------------------------------------

    private static List<(int X, int Y)> LargestBlueprintBlob(int width, int height, byte[] classes)
    {
        // Blue (floor/wall) pixels, closed by a small dilation so white tile lines / hatches /
        // door swings inside the blueprint don't split it into pieces.
        var blue = new bool[width * height];
        for (var i = 0; i < blue.Length; i++)
        {
            blue[i] = classes[i] is ClassFloor or ClassWall;
        }

        var grown = new bool[width * height];
        const int radius = 2;
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (!blue[y * width + x])
                {
                    continue;
                }

                for (var dy = -radius; dy <= radius; dy++)
                {
                    var yy = y + dy;
                    if (yy < 0 || yy >= height)
                    {
                        continue;
                    }

                    for (var dx = -radius; dx <= radius; dx++)
                    {
                        var xx = x + dx;
                        if (xx >= 0 && xx < width)
                        {
                            grown[yy * width + xx] = true;
                        }
                    }
                }
            }
        }

        var label = new int[width * height];
        var best = new List<(int, int)>();
        var current = new List<(int, int)>();
        var stack = new Stack<int>();
        var next = 1;
        for (var start = 0; start < grown.Length; start++)
        {
            if (!grown[start] || label[start] != 0)
            {
                continue;
            }

            current.Clear();
            label[start] = next;
            stack.Push(start);
            while (stack.Count > 0)
            {
                var p = stack.Pop();
                int px = p % width, py = p / width;
                if (blue[p])
                {
                    current.Add((px, py));
                }

                Visit(px - 1, py);
                Visit(px + 1, py);
                Visit(px, py - 1);
                Visit(px, py + 1);
            }

            if (current.Count > best.Count)
            {
                best = [.. current];
            }

            next++;
        }

        return best;

        void Visit(int x, int y)
        {
            if (x < 0 || y < 0 || x >= width || y >= height)
            {
                return;
            }

            var q = y * width + x;
            if (grown[q] && label[q] == 0)
            {
                label[q] = next;
                stack.Push(q);
            }
        }
    }

    private static List<(double X, double Y)> ConvexHull(List<(int X, int Y)> points)
    {
        // Only each row's leftmost/rightmost pixel can be on the hull.
        var extremes = points
            .GroupBy(p => p.Y)
            .SelectMany(g => new[] { (X: (double)g.Min(p => p.X), Y: (double)g.Key), (X: (double)g.Max(p => p.X) + 1, Y: (double)g.Key) })
            .Distinct()
            .OrderBy(p => p.X).ThenBy(p => p.Y)
            .ToList();

        static double Cross((double X, double Y) o, (double X, double Y) a, (double X, double Y) b) =>
            (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

        var hull = new List<(double X, double Y)>();
        foreach (var p in extremes)
        {
            while (hull.Count >= 2 && Cross(hull[^2], hull[^1], p) <= 0)
            {
                hull.RemoveAt(hull.Count - 1);
            }

            hull.Add(p);
        }

        var lower = hull.Count + 1;
        for (var i = extremes.Count - 2; i >= 0; i--)
        {
            var p = extremes[i];
            while (hull.Count >= lower && Cross(hull[^2], hull[^1], p) <= 0)
            {
                hull.RemoveAt(hull.Count - 1);
            }

            hull.Add(p);
        }

        hull.RemoveAt(hull.Count - 1);
        return hull;
    }

    private sealed record Side((double X, double Y) A, (double X, double Y) B, double Length, int Order);

    private static (double X, double Y)[]? FitQuad(List<(double X, double Y)> hull, int width, int height)
    {
        if (hull.Count < 4)
        {
            return null;
        }

        // Merge consecutive hull edges with similar direction into straight runs.
        var runs = new List<Side>();
        var n = hull.Count;
        var runStart = hull[0];
        var runEnd = hull[1];
        var runAngle = Angle(runStart, runEnd);
        for (var i = 1; i <= n; i++)
        {
            var a = hull[i % n];
            var b = hull[(i + 1) % n];
            var angle = Angle(a, b);
            if (AngleDiff(angle, runAngle) < 12 * Math.PI / 180)
            {
                runEnd = b;
                runAngle = Angle(runStart, runEnd);
            }
            else
            {
                runs.Add(new Side(runStart, runEnd, Dist(runStart, runEnd), runs.Count));
                runStart = a;
                runEnd = b;
                runAngle = angle;
            }
        }

        runs.Add(new Side(runStart, runEnd, Dist(runStart, runEnd), runs.Count));

        // A run that wraps past the starting point duplicates the first one - merge them.
        if (runs.Count > 1 && AngleDiff(Angle(runs[^1].A, runs[^1].B), Angle(runs[0].A, runs[0].B)) < 12 * Math.PI / 180)
        {
            var merged = new Side(runs[^1].A, runs[0].B, Dist(runs[^1].A, runs[0].B), 0);
            runs[0] = merged;
            runs.RemoveAt(runs.Count - 1);
        }

        // The image border isn't a blueprint side.
        bool OnBorder(Side s) =>
            (Math.Abs(s.A.X) < 3 && Math.Abs(s.B.X) < 3) || (Math.Abs(s.A.Y) < 3 && Math.Abs(s.B.Y) < 3)
            || (Math.Abs(s.A.X - width) < 3 && Math.Abs(s.B.X - width) < 3) || (Math.Abs(s.A.Y - height) < 3 && Math.Abs(s.B.Y - height) < 3);

        var sides = runs.Where(s => !OnBorder(s)).OrderByDescending(s => s.Length).Take(4).OrderBy(s => s.Order).ToList();
        if (sides.Count < 4)
        {
            return null;
        }

        var corners = new (double X, double Y)[4];
        for (var i = 0; i < 4; i++)
        {
            var p = Intersect(sides[i], sides[(i + 1) % 4]);
            if (p is null)
            {
                return null;
            }

            corners[i] = p.Value;
        }

        // Clockwise on screen (y down): positive shoelace sum.
        var area = 0.0;
        for (var i = 0; i < 4; i++)
        {
            area += corners[i].X * corners[(i + 1) % 4].Y - corners[(i + 1) % 4].X * corners[i].Y;
        }

        if (area < 0)
        {
            Array.Reverse(corners);
        }

        var first = Enumerable.Range(0, 4).MinBy(i => corners[i].X + corners[i].Y);
        return Enumerable.Range(0, 4).Select(i => corners[(first + i) % 4]).ToArray();

        static double Angle((double X, double Y) a, (double X, double Y) b) => Math.Atan2(b.Y - a.Y, b.X - a.X);

        static double AngleDiff(double a, double b)
        {
            var d = Math.Abs(a - b) % (2 * Math.PI);
            return d > Math.PI ? 2 * Math.PI - d : d;
        }

        static double Dist((double X, double Y) a, (double X, double Y) b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

        static (double X, double Y)? Intersect(Side s1, Side s2)
        {
            double x1 = s1.A.X, y1 = s1.A.Y, x2 = s1.B.X, y2 = s1.B.Y;
            double x3 = s2.A.X, y3 = s2.A.Y, x4 = s2.B.X, y4 = s2.B.Y;
            var den = (x1 - x2) * (y3 - y4) - (y1 - y2) * (x3 - x4);
            if (Math.Abs(den) < 1e-9)
            {
                return null;
            }

            var t = ((x1 - x3) * (y3 - y4) - (y1 - y3) * (x3 - x4)) / den;
            return (x1 + t * (x2 - x1), y1 + t * (y2 - y1));
        }
    }

    // ---- 3. floor area ------------------------------------------------------------------------

    /// <summary>
    /// The blueprint's walls are drawn as raised 3D walls seen from a tilted camera: every wall
    /// stands on its boundary line and its body extends UP the screen from there (by roughly a
    /// tile's height). So the outline's upper sides are the tops of the far walls - the real floor
    /// edge is lower by the wall's height - while the lower sides are the walls' bases, and the
    /// floor runs right up to them (under the near walls' tops, which hide its last strip).
    /// Returns the floor quad plus the wall height in screen pixels.
    /// </summary>
    private static ((double X, double Y)[] Corners, double WallHeight) FindFloorQuad((double X, double Y)[] outer, Sampler s)
    {
        var cx = outer.Average(p => p.X);
        var cy = outer.Average(p => p.Y);
        var kinds = new int[4];
        var dirs = new (double X, double Y)[4];
        var scanDirs = new (double X, double Y)[4];
        var measured = new double[4];
        var minSide = Enumerable.Range(0, 4).Min(i => Dist(outer[i], outer[(i + 1) % 4]));

        for (var i = 0; i < 4; i++)
        {
            var a = outer[i];
            var b = outer[(i + 1) % 4];
            var len = Dist(a, b);
            var dir = ((b.X - a.X) / len, (b.Y - a.Y) / len);
            var normal = (X: dir.Item2, Y: -dir.Item1);
            var mid = ((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            if (normal.X * (mid.Item1 - cx) + normal.Y * (mid.Item2 - cy) < 0)
            {
                normal = (-normal.X, -normal.Y);
            }

            dirs[i] = dir;
            kinds[i] = normal.Y < -0.35 ? 1 : normal.Y > 0.35 ? -1 : 0;
            scanDirs[i] = kinds[i] == 1 ? (0, 1) : (-normal.X, -normal.Y);

            var depths = new List<double>();
            for (var t = 0.2; t <= 0.8001; t += 0.05)
            {
                var start = (X: a.X + (b.X - a.X) * t, Y: a.Y + (b.Y - a.Y) * t);
                for (var d = 0.0; d < minSide * 0.3; d += 0.5)
                {
                    var run = 0;
                    for (var j = 0; j < 3; j++)
                    {
                        var q = (start.X + scanDirs[i].X * (d + j), start.Y + scanDirs[i].Y * (d + j));
                        if (s.Class(q) is ClassFloor or ClassPale)
                        {
                            run++;
                        }
                    }

                    if (run == 3)
                    {
                        depths.Add(d);
                        break;
                    }
                }
            }

            measured[i] = depths.Count == 0 ? double.NaN : Median(depths);
        }

        var upper = Enumerable.Range(0, 4).Where(i => kinds[i] == 1 && !double.IsNaN(measured[i])).Select(i => measured[i]).ToList();
        var wallHeight = upper.Count > 0 ? Median(upper) : minSide * 0.06;
        var sideways = Enumerable.Range(0, 4).Where(i => kinds[i] == 0 && !double.IsNaN(measured[i])).Select(i => measured[i]).ToList();
        var thickness = sideways.Count > 0 ? Median(sideways) : Math.Max(1.5, wallHeight * 0.12);

        var lines = new ((double X, double Y) P, (double X, double Y) D)[4];
        for (var i = 0; i < 4; i++)
        {
            var shift = kinds[i] switch
            {
                1 => double.IsNaN(measured[i]) ? wallHeight : measured[i],
                0 => double.IsNaN(measured[i]) ? thickness : measured[i],
                // Lower sides are the near walls' bases - the floor reaches them.
                _ => 0,
            };
            var p = (outer[i].X + scanDirs[i].X * shift, outer[i].Y + scanDirs[i].Y * shift);
            lines[i] = (p, dirs[i]);
        }

        var corners = new (double X, double Y)[4];
        for (var i = 0; i < 4; i++)
        {
            var l1 = lines[(i + 3) % 4];
            var l2 = lines[i];
            var den = l1.D.X * l2.D.Y - l1.D.Y * l2.D.X;
            if (Math.Abs(den) < 1e-9)
            {
                throw new BlueprintNotFoundException("The blueprint's sides don't form a sensible shape.");
            }

            var t = ((l2.P.X - l1.P.X) * l2.D.Y - (l2.P.Y - l1.P.Y) * l2.D.X) / den;
            corners[i] = (l1.P.X + l1.D.X * t, l1.P.Y + l1.D.Y * t);
        }

        return (corners, wallHeight);
    }

    private static double Median(List<double> values)
    {
        values.Sort();
        return values[values.Count / 2];
    }

    private static double Dist((double X, double Y) p, (double X, double Y) q) =>
        Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y));

    // ---- 4. grid size -------------------------------------------------------------------------

    /// <summary>
    /// The faint tile lines (and each tile's texture) repeat once per tile, so a brightness profile
    /// across the floor has a strong frequency component at exactly the tile count. Returns, per
    /// axis, the spectrum magnitude at each whole-number frequency, scaled so the axis' strongest
    /// frequency is 1.
    /// </summary>
    private static (double[] U, double[] V) GridSpectra(Homography floor, Sampler s)
    {
        const int n = 480;
        const int maxF = 48;
        double[] Spectrum(bool alongU)
        {
            var profile = new double[n];
            for (var i = 0; i < n; i++)
            {
                var t = (i + 0.5) / n;
                var sum = 0.0;
                var count = 0;
                for (var o = 0.02; o < 0.98; o += 0.005)
                {
                    var (x, y) = alongU ? floor.Map(t, o) : floor.Map(o, t);
                    sum += s.Lightness((x, y));
                    count++;
                }

                profile[i] = sum / count;
            }

            var mean = profile.Average();
            var mags = new double[maxF + 1];
            for (var f = 2; f <= maxF; f++)
            {
                double re = 0, im = 0;
                for (var i = 0; i < n; i++)
                {
                    var angle = 2 * Math.PI * f * (i + 0.5) / n;
                    re += (profile[i] - mean) * Math.Cos(angle);
                    im += (profile[i] - mean) * Math.Sin(angle);
                }

                mags[f] = Math.Sqrt(re * re + im * im);
            }

            var max = mags.Max();
            return max <= 0 ? mags : mags.Select(m => m / max).ToArray();
        }

        return (Spectrum(true), Spectrum(false));
    }

    // ---- 5. edges -----------------------------------------------------------------------------

    private readonly record struct BandStats(double Wall, double White, double Pale, double Floor, double Other)
    {
        public static BandStats From(List<byte> classes)
        {
            if (classes.Count == 0)
            {
                return new BandStats(0, 0, 0, 0, 1);
            }

            double n = classes.Count;
            return new BandStats(
                classes.Count(c => c == ClassWall) / n,
                classes.Count(c => c == ClassWhite) / n,
                classes.Count(c => c == ClassPale) / n,
                classes.Count(c => c == ClassFloor) / n,
                classes.Count(c => c == ClassOther) / n);
        }
    }

    private static LayoutShape ReadEdges(Homography floor, Sampler s, int cols, int rows, double wallHeight, List<string> warnings)
    {
        var shape = LayoutShape.Empty(cols, rows);
        Array.Fill(shape.Tiles, LayoutShape.TileUnknownType);

        // Grid units -> image (floor plane).
        (double X, double Y) G(double gx, double gy) => floor.Map(gx / cols, gy / rows);

        // A wall's body is the strip from its boundary line up the screen by wallHeight. "Above" =
        // that strip; "below" = just under the line, which is floor for a wall on this boundary but
        // is covered too when a wall one row further down hides this boundary. For a boundary that
        // runs up the screen, both strips lie along the line itself, so sample across it instead.
        (BandStats Above, BandStats Below, bool Vertical) Bands((double X, double Y) a, (double X, double Y) b, (double X, double Y) normal)
        {
            var pa = G(a.X, a.Y);
            var pb = G(b.X, b.Y);
            var len = Dist(pa, pb);
            var vertical = Math.Abs(pb.Y - pa.Y) / len > 0.8;
            var above = new List<byte>();
            var below = new List<byte>();
            for (var t = 0.2; t <= 0.8001; t += 0.05)
            {
                var gx = a.X + (b.X - a.X) * t;
                var gy = a.Y + (b.Y - a.Y) * t;
                if (vertical)
                {
                    for (var w = -0.08; w <= 0.0801; w += 0.04)
                    {
                        var (x, y) = G(gx + normal.X * w, gy + normal.Y * w);
                        above.Add(s.Class((x, y)));
                        above.Add(s.Class((x, y - wallHeight * 0.15)));
                    }

                    // "below" for a vertical boundary = the tiles either side of it: covered too
                    // means a wall further down the screen is hiding this whole stretch.
                    foreach (var w in new[] { -0.3, 0.3 })
                    {
                        below.Add(s.Class(G(gx + normal.X * w, gy + normal.Y * w)));
                    }
                }
                else
                {
                    var (x, y) = G(gx, gy);
                    foreach (var k in new[] { 0.1, 0.25, 0.4, 0.55 })
                    {
                        above.Add(s.Class((x, y - wallHeight * k)));
                    }

                    foreach (var k in new[] { 0.12, 0.25 })
                    {
                        below.Add(s.Class((x, y + wallHeight * k)));
                    }
                }
            }

            return (BandStats.From(above), BandStats.From(below), vertical);
        }

        // Fraction of door-swing-coloured pixels in the quarter disc a door leaf sweeps (on the
        // floor plane), for the best hinge end / side - or only the outside, for a front door.
        double Swing((double X, double Y) a, (double X, double Y) b, (double X, double Y) normal, int onlySide)
        {
            var best = 0.0;
            foreach (var hinge in new[] { a, b })
            {
                var far = hinge == a ? b : a;
                var along = (X: far.X - hinge.X, Y: far.Y - hinge.Y);
                foreach (var side in new[] { 1, -1 })
                {
                    if (onlySide != 0 && side != onlySide)
                    {
                        continue;
                    }

                    (double X, double Y) At(double rr, double ang) => G(
                        hinge.X + along.X * rr * Math.Cos(ang) + normal.X * side * rr * Math.Sin(ang),
                        hinge.Y + along.Y * rr * Math.Cos(ang) + normal.Y * side * rr * Math.Sin(ang));

                    int hit = 0, n = 0;
                    if (onlySide == 0)
                    {
                        // Indoors a swing is a pale tint over the floor (white there is a wall's
                        // top edge or a hatch).
                        for (var rr = 0.3; rr <= 0.85; rr += 0.11)
                        {
                            for (var ang = 0.2; ang <= 1.4; ang += 0.15)
                            {
                                n++;
                                if (s.Class(At(rr, ang)) == ClassPale)
                                {
                                    hit++;
                                }
                            }
                        }
                    }
                    else
                    {
                        // Outdoors it's a translucent white over whatever the background is: look
                        // for a quarter disc clearly brighter than the ring just beyond it. Pure
                        // white is skipped - that's label text, not a door swing.
                        var ring = new List<double>();
                        for (var ang = 0.2; ang <= 1.4; ang += 0.15)
                        {
                            foreach (var rr in new[] { 1.2, 1.4 })
                            {
                                var v = s.Value(At(rr, ang));
                                if (!double.IsNaN(v))
                                {
                                    ring.Add(v);
                                }
                            }
                        }

                        if (ring.Count == 0)
                        {
                            continue;
                        }

                        var reference = Median(ring);
                        for (var rr = 0.3; rr <= 0.85; rr += 0.11)
                        {
                            for (var ang = 0.2; ang <= 1.4; ang += 0.15)
                            {
                                var p = At(rr, ang);
                                var v = s.Value(p);
                                n++;
                                if (!double.IsNaN(v) && v > reference + 0.06 && !(v > 0.95 && s.Saturation(p) < 0.06))
                                {
                                    hit++;
                                }
                            }
                        }
                    }

                    best = Math.Max(best, n == 0 ? 0 : (double)hit / n);
                }
            }

            return best;
        }

        var unknown = 0;

        byte ClassifyInterior((double X, double Y) a, (double X, double Y) b, (double X, double Y) normal)
        {
            var (above, below, vertical) = Bands(a, b, normal);
            if (above.Other > 0.45)
            {
                unknown++;
                return LayoutShape.EdgeUnknown;
            }

            var covered = below.Wall + below.White > 0.5;
            if (above.Wall + above.White > 0.45 && covered)
            {
                // Something standing further down the screen hides this boundary.
                unknown++;
                return LayoutShape.EdgeUnknown;
            }

            if (above.White > 0.3)
            {
                return LayoutShape.EdgeHatch;
            }

            if (above.Wall > 0.45)
            {
                return LayoutShape.EdgeWall;
            }

            // A door is a clean gap; a half-covered stretch is the edge of some wall's body.
            // Door vs open is settled in a second pass, once the neighbours are known.
            return above.Wall < 0.2 && Swing(a, b, normal, 0) > 0.4 ? PossibleDoor : LayoutShape.EdgeOpen;
        }

        for (var r = 1; r < rows; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                shape.HEdges[r * cols + c] = ClassifyInterior((c, r), (c + 1, r), (0, 1));
            }
        }

        for (var r = 0; r < rows; r++)
        {
            for (var c = 1; c < cols; c++)
            {
                shape.VEdges[r * (cols + 1) + c] = ClassifyInterior((c, r), (c, r + 1), (1, 0));
            }
        }

        // A door is a gap in a wall line, so a swing-looking patch only counts as a door when the
        // boundary continues as wall/hatch on at least one side (or meets the outline). Anything
        // else is a stray light patch (a wall's white top edge, a neighbouring door's swing).
        for (var r = 1; r < rows; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                var i = r * cols + c;
                if (shape.HEdges[i] == PossibleDoor)
                {
                    var walled = c == 0 || c == cols - 1 || IsBarrier(shape.HEdges[i - 1]) || IsBarrier(shape.HEdges[i + 1]);
                    shape.HEdges[i] = walled ? LayoutShape.EdgeDoor : LayoutShape.EdgeOpen;
                }
            }
        }

        for (var r = 0; r < rows; r++)
        {
            for (var c = 1; c < cols; c++)
            {
                var i = r * (cols + 1) + c;
                if (shape.VEdges[i] == PossibleDoor)
                {
                    var walled = r == 0 || r == rows - 1 || IsBarrier(shape.VEdges[i - (cols + 1)]) || IsBarrier(shape.VEdges[i + (cols + 1)]);
                    shape.VEdges[i] = walled ? LayoutShape.EdgeDoor : LayoutShape.EdgeOpen;
                }
            }
        }

        static bool IsBarrier(byte e) => e is LayoutShape.EdgeWall or LayoutShape.EdgeHatch or LayoutShape.EdgeDoor or PossibleDoor;

        // Outline: wall everywhere except the front door - the outer boundary with the clearest
        // gap in the wall and a door swing outside it.
        var outer = new List<(bool Horizontal, int Index, double Score)>();
        for (var c = 0; c < cols; c++)
        {
            outer.Add((true, c, OuterGap((c, 0), (c + 1, 0), (0, 1), -1)));
            outer.Add((true, rows * cols + c, OuterGap((c, rows), (c + 1, rows), (0, 1), 1)));
        }

        for (var r = 0; r < rows; r++)
        {
            outer.Add((false, r * (cols + 1), OuterGap((0, r), (0, r + 1), (1, 0), -1)));
            outer.Add((false, r * (cols + 1) + cols, OuterGap((cols, r), (cols, r + 1), (1, 0), 1)));
        }

        foreach (var o in outer)
        {
            if (o.Horizontal)
            {
                shape.HEdges[o.Index] = LayoutShape.EdgeWall;
            }
            else
            {
                shape.VEdges[o.Index] = LayoutShape.EdgeWall;
            }
        }

        var door = outer.MaxBy(o => o.Score);
        if (door.Score > 0.25)
        {
            if (door.Horizontal)
            {
                shape.HEdges[door.Index] = LayoutShape.EdgeFrontDoor;
            }
            else
            {
                shape.VEdges[door.Index] = LayoutShape.EdgeFrontDoor;
            }
        }
        else
        {
            warnings.Add("Couldn't see the front door - mark it on the outline by hand.");
        }

        if (unknown > 0)
        {
            warnings.Add($"{unknown} inside boundar{(unknown == 1 ? "y is" : "ies are")} hidden (behind a wall, label or the player) - marked unknown; the search ignores them.");
        }

        return shape;

        double OuterGap((double X, double Y) a, (double X, double Y) b, (double X, double Y) normal, int outsideSign)
        {
            var (above, _, _) = Bands(a, b, normal);
            return (1 - above.Wall) * Swing(a, b, normal, outsideSign);
        }
    }

    // ---- helpers ------------------------------------------------------------------------------

    private sealed class Sampler(int width, int height, byte[] classes, float[] lightness, float[] value, float[] saturation)
    {
        public double Value((double X, double Y) p) => At(p, value);

        public double Saturation((double X, double Y) p) => At(p, saturation);

        private double At((double X, double Y) p, float[] channel)
        {
            var x = (int)Math.Floor(p.X);
            var y = (int)Math.Floor(p.Y);
            return x < 0 || y < 0 || x >= width || y >= height ? double.NaN : channel[y * width + x];
        }

        public byte Class((double X, double Y) p)
        {
            var x = (int)Math.Floor(p.X);
            var y = (int)Math.Floor(p.Y);
            return x < 0 || y < 0 || x >= width || y >= height ? ClassOther : classes[y * width + x];
        }

        public double Lightness((double X, double Y) p)
        {
            var x = (int)Math.Floor(p.X);
            var y = (int)Math.Floor(p.Y);
            return x < 0 || y < 0 || x >= width || y >= height ? 0 : lightness[y * width + x];
        }
    }

    /// <summary>Projective map from the unit square to a quad (Heckbert's square-to-quad).</summary>
    private sealed class Homography
    {
        private readonly double _a, _b, _c, _d, _e, _f, _g, _h;

        private Homography(double a, double b, double c, double d, double e, double f, double g, double h)
        {
            (_a, _b, _c, _d, _e, _f, _g, _h) = (a, b, c, d, e, f, g, h);
        }

        /// <summary>Corners in order: (0,0), (1,0), (1,1), (0,1).</summary>
        public static Homography FromUnitSquare((double X, double Y)[] q)
        {
            double x0 = q[0].X, y0 = q[0].Y, x1 = q[1].X, y1 = q[1].Y, x2 = q[2].X, y2 = q[2].Y, x3 = q[3].X, y3 = q[3].Y;
            var dx1 = x1 - x2;
            var dx2 = x3 - x2;
            var dx3 = x0 - x1 + x2 - x3;
            var dy1 = y1 - y2;
            var dy2 = y3 - y2;
            var dy3 = y0 - y1 + y2 - y3;
            if (Math.Abs(dx3) < 1e-9 && Math.Abs(dy3) < 1e-9)
            {
                return new Homography(x1 - x0, x3 - x0, x0, y1 - y0, y3 - y0, y0, 0, 0);
            }

            var det = dx1 * dy2 - dx2 * dy1;
            var g = (dx3 * dy2 - dx2 * dy3) / det;
            var h = (dx1 * dy3 - dx3 * dy1) / det;
            return new Homography(x1 - x0 + g * x1, x3 - x0 + h * x3, x0, y1 - y0 + g * y1, y3 - y0 + h * y3, y0, g, h);
        }

        public (double X, double Y) Map(double u, double v)
        {
            var w = _g * u + _h * v + 1;
            return ((_a * u + _b * v + _c) / w, (_d * u + _e * v + _f) / w);
        }
    }
}

public sealed class BlueprintNotFoundException(string message) : Exception(message);
