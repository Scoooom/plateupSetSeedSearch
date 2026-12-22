using System.Collections.Concurrent;
using PlateUpSeedTools.Web.Contracts;
using SkiaSharp;

namespace PlateUpSeedTools.Web.Rendering;

/// <summary>
/// Server-side PNG rendering of a resolved layout - the single source of truth shared by the
/// shareable /preview/{setting}/{seed}.png endpoint and (as a plain &lt;img&gt;) the interactive
/// preview page. Ports the drawing logic that used to live only in wwwroot/js/app.js's
/// renderLayout()/CSS - see that file's comments for the *why* behind each rule being ported here
/// (Y-flip, per-instance Dining/Unassigned shading, edge-bar placement, icon-vs-abbreviation
/// fallback). Consumes the already-built LayoutResponse DTO only - never touches
/// PlateUpSeedTools.Engine, which must stay I/O-free.
/// </summary>
public static class LayoutImageRenderer
{
    // No longer needs to match the on-page CSS --tile-size (28px) - see app.js's renderLayout
    // comment on why the interactive page's tooltip overlay is scale-independent of this value.
    private const float TileSizePx = 48f;

    // Proportional ports of theme.css's pixel constants, all originally tuned for a 28px tile.
    private const float HairlinePx = TileSizePx * 1f / 28f;
    private const float ApplianceMarginPx = TileSizePx * 2f / 28f;
    private const float ApplianceRadiusPx = TileSizePx * 3f / 28f;
    private const float FeatureRadiusPx = TileSizePx * 2f / 28f;
    private const float FeatureThicknessPx = TileSizePx * 5f / 28f;
    private const float FrontDoorThicknessPx = TileSizePx * 7f / 28f;
    private const float WallThicknessPx = TileSizePx * 4f / 28f;

    // Full-tile room-code badge - deliberately near the tile's full size (a thin margin, not the
    // appliance box's) so it reads as "this whole tile is the label", per real player feedback that
    // the old small floating text didn't stand out enough.
    private const float RoomLabelMarginPx = TileSizePx * 1f / 28f;
    private const float RoomLabelRadiusPx = TileSizePx * 2f / 28f;
    private const float RoomLabelBorderPx = TileSizePx * 2.5f / 28f;

    // Frame around the map: a header band (theme name + seed) above it and an even margin on every
    // side. The margin is not decoration - doors and walls are centered ON tile boundaries, so on
    // the map's outer edge half of the bar sticks out past the tile grid (the front door was
    // getting clipped in half there). MapMarginPx just has to exceed the thickest bar's overhang
    // (FrontDoorThicknessPx / 2, ~6px).
    private const float MapMarginPx = 20f;
    private const float HeaderPx = 72f;
    // Footer: one chip per physical room ("[color] KIT 40"), wrapped onto as many rows as needed.
    private const float FooterRowPx = 34f;
    private const float FooterPadPx = 10f;
    private const float FooterChipGapPx = 30f;
    private const float FooterSwatchPx = 16f;
    private const float FooterFontPx = 20f;
    private const float FooterSwatchGapPx = 12f;
    private const float FooterLabelGapPx = 8f;
    private const float FrameBorderPx = 3f;
    private const float HeaderFontPx = 26f;
    private const float HeaderLabelFontPx = 16f;
    private const float HeaderGapPx = 32f;
    private const float HeaderLabelGapPx = 10f;

    private static readonly SKColor FrameColor = SKColor.Parse("#1b1410");
    private static readonly SKColor FrameBorderColor = SKColor.Parse("#b8a688");
    private static readonly SKColor HeaderTextColor = SKColor.Parse("#f1e6d8");
    private static readonly SKColor HeaderLabelColor = SKColor.Parse("#9a8a76");

    private static readonly HashSet<string> PerInstanceRoomTypes = new(StringComparer.Ordinal) { "Dining", "Unassigned" };
    private static readonly SKColor ApplianceBoxColor = SKColor.Parse("#e0793c");
    private static readonly SKColor ApplianceTextColor = SKColor.Parse("#1b1410");
    private static readonly SKColor RoomLabelBackground = SKColor.Parse("#f1e6d8");
    private static readonly SKColor RoomLabelBorder = SKColor.Parse("#1b1410");
    private static readonly SKColor RoomLabelText = SKColor.Parse("#1b1410");

    private static readonly (int Dx, int Dy)[] Neighbors4 = [(1, 0), (-1, 0), (0, 1), (0, -1)];

    // Icon files never change without a redeploy - safe to cache decoded bitmaps for the process
    // lifetime rather than re-decoding on every request.
    private static readonly ConcurrentDictionary<string, SKBitmap?> IconCache = new();

    // Player-supplied per-request color overrides (LayoutEndpoints.GetLayoutPng's `?colors=` query
    // param) - lowercase keys: a RoomType name ("kitchen", "unassigned", ...), "wall", or a feature
    // type ("door" - also covers "doorreversed", "frontdoor", "hatch"). Browser-local by design (see
    // app.js) - never affects the canonical /preview/.../seed.png used for og:image/Discord embeds
    // or shared hotlinks, only a request a player's own page makes for itself.
    public static byte[] Render(LayoutResponse layout, string webRootPath, IReadOnlyDictionary<string, SKColor>? colorOverrides = null)
    {
        var bounds = ComputeBounds(layout.Tiles, layout.Appliances);
        var mapWidthPx = (int)MathF.Round(bounds.Width * TileSizePx);
        var mapHeightPx = (int)MathF.Round(bounds.Height * TileSizePx);
        var widthPx = mapWidthPx + (int)(2 * MapMarginPx);

        var (roomOrderByType, indexByRoomId) = GroupRoomsByInstance(layout.Tiles);
        var roomStats = BuildRoomStats(layout.Tiles, roomOrderByType, indexByRoomId, colorOverrides);
        var footerRows = LayoutFooterRows(roomStats, widthPx - (2 * MapMarginPx));
        var footerPx = footerRows.Count == 0 ? 0f : (footerRows.Count * FooterRowPx) + FooterPadPx;
        var heightPx = mapHeightPx + (int)HeaderPx + (int)MapMarginPx + (int)MathF.Ceiling(footerPx);

        using var bitmap = new SKBitmap(widthPx, heightPx);
        using var canvas = new SKCanvas(bitmap);

        canvas.Clear(FrameColor);
        var sizeText = $"{layout.Tiles.Max(t => t.X) - layout.Tiles.Min(t => t.X) + 1} x {layout.Tiles.Max(t => t.Y) - layout.Tiles.Min(t => t.Y) + 1}";
        // A preview built for a starting dish says so in the header (dish, and heat when above 0), right after the map size.
        if (layout.Dish is { } dish)
        {
            sizeText += $"  ·  {dish.Name}{(dish.Heat > 0 ? $"  ·  heat {dish.Heat}" : "")}";
        }

        DrawFrame(canvas, widthPx, heightPx, layout.SettingName, layout.Seed, sizeText);
        DrawFooter(canvas, heightPx, footerRows);

        // Everything below draws in map-local coordinates (CellOrigin is unchanged), shifted into the
        // frame's inner area. Nothing is clipped to the map rect, so a door/wall bar overhanging the
        // edge lands in the margin instead of being cut off.
        canvas.Save();
        canvas.Translate(MapMarginPx, HeaderPx);

        // Fills the map area with the hairline color; each tile is then drawn inset, leaving a
        // thin line showing through - replaces the CSS .grid `gap: 1px` + `background` trick, which
        // the image can't reproduce directly (see app.js's renderLayout for why gap had to become 0
        // there once this image is stretched underneath it).
        using (var hairlinePaint = new SKPaint { Style = SKPaintStyle.Fill, Color = LayoutColors.PanelBorder })
        {
            canvas.DrawRect(SKRect.Create(0, 0, mapWidthPx, mapHeightPx), hairlinePaint);
        }

        using (var tilePaint = new SKPaint { Style = SKPaintStyle.Fill })
        {
            foreach (var tile in layout.Tiles)
            {
                tilePaint.Color = ColorForTile(tile, roomOrderByType, indexByRoomId, colorOverrides);
                var (x, y) = CellOrigin(tile.X, tile.Y, bounds);
                var rect = SKRect.Create(x + HairlinePx, y + HairlinePx, TileSizePx - HairlinePx, TileSizePx - HairlinePx);
                canvas.DrawRect(rect, tilePaint);
            }
        }

        DrawRoomLabels(canvas, layout.Tiles, layout.Appliances, layout.Features, bounds);
        DrawAppliances(canvas, layout.Appliances, bounds, webRootPath);
        DrawWalls(canvas, layout.Tiles, layout.Features, bounds, colorOverrides);
        DrawFeatures(canvas, layout.Features, bounds, colorOverrides);
        canvas.Restore();

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    // Border plus a one-line header: theme (setting) name on the left, seed on the right, so a
    // shared image is self-describing. Font sizes shrink uniformly if the two would collide on a
    // narrow map.
    private static void DrawFrame(SKCanvas canvas, int widthPx, int heightPx, string themeName, string seed, string sizeText)
    {
        using var borderPaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            Color = FrameBorderColor,
            StrokeWidth = FrameBorderPx,
            IsAntialias = true,
        };
        canvas.DrawRect(
            SKRect.Create(FrameBorderPx / 2f, FrameBorderPx / 2f, widthPx - FrameBorderPx, heightPx - FrameBorderPx),
            borderPaint);

        var seedText = seed.ToUpperInvariant();
        using var textPaint = new SKPaint { Color = HeaderTextColor, IsAntialias = true };
        using var labelPaint = new SKPaint { Color = HeaderLabelColor, IsAntialias = true };
        using var themeFont = new SKFont { Size = HeaderFontPx, Embolden = true };
        using var seedFont = new SKFont { Size = HeaderFontPx, Embolden = true };
        using var labelFont = new SKFont { Size = HeaderLabelFontPx, Embolden = true };

        var available = widthPx - (2 * MapMarginPx);
        var needed = themeFont.MeasureText(themeName) + HeaderGapPx + labelFont.MeasureText(sizeText) + HeaderGapPx
            + labelFont.MeasureText("SEED") + HeaderLabelGapPx + seedFont.MeasureText(seedText);
        if (needed > available)
        {
            var scale = available / needed;
            themeFont.Size *= scale;
            seedFont.Size *= scale;
            labelFont.Size *= scale;
        }

        // Text band is the header minus the gap above the map; baseline nudge matches the
        // 0.35 * font-size centering used for the tile badges.
        var centerY = (HeaderPx - MapMarginPx) / 2f;
        var rightEdge = widthPx - MapMarginPx;
        var seedWidth = seedFont.MeasureText(seedText);

        canvas.DrawText(themeName, MapMarginPx, centerY + (themeFont.Size * 0.35f), SKTextAlign.Left, themeFont, textPaint);
        // Map size (width x height in tiles), dimmed like the SEED label, right after the theme name.
        canvas.DrawText(
            sizeText, MapMarginPx + themeFont.MeasureText(themeName) + HeaderGapPx,
            centerY + (labelFont.Size * 0.35f), SKTextAlign.Left, labelFont, labelPaint);
        canvas.DrawText(seedText, rightEdge, centerY + (seedFont.Size * 0.35f), SKTextAlign.Right, seedFont, textPaint);
        canvas.DrawText(
            "SEED", rightEdge - seedWidth - HeaderLabelGapPx, centerY + (labelFont.Size * 0.35f),
            SKTextAlign.Right, labelFont, labelPaint);
    }

    private sealed record RoomStat(string Code, int Tiles, SKColor Color);

    // One entry per physical room (RoomId), first-seen order, labelled with the same code the room's
    // map badge uses (R1/R2/... for Unassigned) and swatched with its actual fill color, so two
    // Dining rooms stay distinguishable even though they share the "DIN" code.
    private static List<RoomStat> BuildRoomStats(
        IReadOnlyList<TileDto> tiles, Dictionary<string, List<int>> roomOrderByType,
        Dictionary<int, int> indexByRoomId, IReadOnlyDictionary<string, SKColor>? colorOverrides)
    {
        var unassignedIndex = UnassignedIndexByRoomId(tiles);
        // Dining first, then Kitchen, then everything else; OrderBy is stable, so ties keep first-seen order.
        return tiles.GroupBy(t => t.RoomId).OrderBy(g => g.First().RoomType switch
        {
            "Dining" => 0,
            "Kitchen" => 1,
            _ => 2,
        }).Select(g =>
        {
            var first = g.First();
            var code = first.RoomType == "Unassigned"
                ? $"R{unassignedIndex[first.RoomId] + 1}"
                : LayoutColors.RoomCode(first.RoomType);
            return new RoomStat(code, g.Count(), ColorForTile(first, roomOrderByType, indexByRoomId, colorOverrides));
        }).ToList();
    }

    private static float ChipWidth(RoomStat room, SKFont labelFont, SKFont valueFont) =>
        FooterSwatchPx + FooterSwatchGapPx + labelFont.MeasureText(room.Code) + FooterLabelGapPx + valueFont.MeasureText(room.Tiles.ToString());

    private static List<List<RoomStat>> LayoutFooterRows(IReadOnlyList<RoomStat> rooms, float available)
    {
        // Same size for code and number, no synthetic bold (it smears at this size); the two are told
        // apart by color alone.
        using var labelFont = new SKFont { Size = FooterFontPx };
        using var valueFont = new SKFont { Size = FooterFontPx };
        var rows = new List<List<RoomStat>>();
        var rowWidth = 0f;
        foreach (var room in rooms)
        {
            var w = ChipWidth(room, labelFont, valueFont);
            if (rows.Count == 0 || (rowWidth + FooterChipGapPx + w > available && rows[^1].Count > 0))
            {
                rows.Add([]);
                rowWidth = 0f;
            }
            rowWidth += (rows[^1].Count > 0 ? FooterChipGapPx : 0f) + w;
            rows[^1].Add(room);
        }
        return rows;
    }

    // Per-room tile counts (every room, each physical room on its own), for automation planning.
    private static void DrawFooter(SKCanvas canvas, int heightPx, List<List<RoomStat>> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }
        using var textPaint = new SKPaint { Color = HeaderTextColor, IsAntialias = true };
        using var labelPaint = new SKPaint { Color = HeaderLabelColor, IsAntialias = true };
        using var swatchPaint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };
        using var swatchBorder = new SKPaint { Style = SKPaintStyle.Stroke, Color = HeaderLabelColor, StrokeWidth = 1f, IsAntialias = true };
        // Same size for code and number, no synthetic bold (it smears at this size); the two are told
        // apart by color alone.
        using var labelFont = new SKFont { Size = FooterFontPx };
        using var valueFont = new SKFont { Size = FooterFontPx };

        var top = heightPx - (rows.Count * FooterRowPx) - (FooterPadPx / 2f);
        for (var r = 0; r < rows.Count; r++)
        {
            var centerY = top + (r * FooterRowPx) + (FooterRowPx / 2f);
            var x = MapMarginPx;
            foreach (var room in rows[r])
            {
                var swatch = SKRect.Create(x, centerY - (FooterSwatchPx / 2f), FooterSwatchPx, FooterSwatchPx);
                swatchPaint.Color = room.Color;
                canvas.DrawRoundRect(swatch, 3f, 3f, swatchPaint);
                canvas.DrawRoundRect(swatch, 3f, 3f, swatchBorder);
                x += FooterSwatchPx + FooterSwatchGapPx;
                canvas.DrawText(room.Code, x, centerY + (labelFont.Size * 0.35f), SKTextAlign.Left, labelFont, labelPaint);
                x += labelFont.MeasureText(room.Code) + FooterLabelGapPx;
                var value = room.Tiles.ToString();
                canvas.DrawText(value, x, centerY + (valueFont.Size * 0.35f), SKTextAlign.Left, valueFont, textPaint);
                x += valueFont.MeasureText(value) + FooterChipGapPx;
            }
        }
    }

    // A player override wins if present for `key`; otherwise the caller's normal default.
    private static SKColor Resolve(IReadOnlyDictionary<string, SKColor>? overrides, string key, SKColor fallback) =>
        overrides is not null && overrides.TryGetValue(key, out var color) ? color : fallback;

    // Tiles ∪ appliances, matching app.js:182-191 - not LayoutResponse.Width/Height, which is
    // tiles-only (LayoutEndpoints.ToResponse) and already goes unused by the client's own renderer
    // for exactly this reason (appliances can sit at/near the tile bounds' edge).
    private static Bounds ComputeBounds(IReadOnlyList<TileDto> tiles, IReadOnlyList<ApplianceDto> appliances)
    {
        var xs = tiles.Select(t => t.X).Concat(appliances.Select(a => a.X)).ToList();
        var ys = tiles.Select(t => t.Y).Concat(appliances.Select(a => a.Y)).ToList();
        return new Bounds(xs.Min(), xs.Max(), ys.Min(), ys.Max());
    }

    // Port of app.js:210-228: groups Dining/Unassigned tiles by physical room instance (roomId),
    // in first-seen order, so each gets a distinguishable shaded color (see LayoutColors.ShadeColor).
    private static (Dictionary<string, List<int>> OrderByType, Dictionary<int, int> IndexByRoomId) GroupRoomsByInstance(
        IReadOnlyList<TileDto> tiles)
    {
        var orderByType = new Dictionary<string, List<int>>();
        var seenRoomIds = new HashSet<int>();
        foreach (var tile in tiles)
        {
            if (PerInstanceRoomTypes.Contains(tile.RoomType) && !seenRoomIds.Contains(tile.RoomId))
            {
                if (!orderByType.TryGetValue(tile.RoomType, out var order))
                {
                    order = [];
                    orderByType[tile.RoomType] = order;
                }
                order.Add(tile.RoomId);
            }
            seenRoomIds.Add(tile.RoomId);
        }

        var indexByRoomId = new Dictionary<int, int>();
        foreach (var order in orderByType.Values)
        {
            for (var i = 0; i < order.Count; i++)
            {
                indexByRoomId[order[i]] = i;
            }
        }

        return (orderByType, indexByRoomId);
    }

    private static SKColor ColorForTile(
        TileDto tile, Dictionary<string, List<int>> roomOrderByType, Dictionary<int, int> indexByRoomId,
        IReadOnlyDictionary<string, SKColor>? colorOverrides)
    {
        var typeKey = tile.RoomType.ToLowerInvariant();
        // Unassigned always goes through the per-instance path, even with only one room in the
        // layout - DrawRoomLabels always numbers Unassigned rooms R1/R2/... regardless of count
        // (see its comment), so the fill color has to key the same way or a "unassigned:0"
        // override set while viewing a 2+-instance seed silently stops applying the moment the
        // player loads a seed with only one Unassigned room (real player-reported bug: a
        // customized color "not carrying over" to a new seed). Other per-instance types (Dining)
        // keep the >1 gate - they're never re-numbered on a single instance, so there's no such
        // mismatch to fix.
        var usesInstanceKey = tile.RoomType == "Unassigned"
            || (roomOrderByType.TryGetValue(tile.RoomType, out var order) && order.Count > 1);
        if (usesInstanceKey)
        {
            var index = indexByRoomId[tile.RoomId];
            // A per-instance override ("unassigned:1", matching wwwroot/js/app.js's customize-colors
            // panel - one swatch per physical instance, e.g. R1/R2, not one shared type-level swatch)
            // wins outright; otherwise fall back to the type-level override/default, auto-shaded.
            if (colorOverrides is not null && colorOverrides.TryGetValue($"{typeKey}:{index}", out var instanceColor))
            {
                return instanceColor;
            }
            var baseColor = Resolve(colorOverrides, typeKey, LayoutColors.RoomColor(tile.RoomType));
            return LayoutColors.ShadeColor(baseColor, index);
        }
        return Resolve(colorOverrides, typeKey, LayoutColors.RoomColor(tile.RoomType));
    }

    // Draws a room-type code (LayoutColors.RoomCode, e.g. "KIT"/"UNA") as a full-tile badge - solid
    // near-white background, dark border and bold ink - on one representative tile per physical room
    // instance (grouped by RoomId, regardless of type - not just the two PerInstanceRoomTypes that
    // get their own shaded color). Real player feedback asked for colorblind-safe symbols that
    // actually stand out (the original small floating text over the room's own fill color didn't),
    // and to avoid landing on an appliance or touching a door/hatch (a badge overlapping the door bar
    // it sits next to reads as broken, not deliberate) - a fixed neutral badge (rather than text
    // colored for contrast against whatever the room's fill happens to be) reads clearly against
    // every room color and every appliance icon alike. Always on, not a toggle: appliances get an
    // equivalent always-on box+text treatment already. The representative tile is the best-scoring
    // tile nearest the room's centroid, preferring (in order) a tile with no appliance and no
    // adjacent door/hatch/front-door, then no appliance regardless of adjacency, then any tile at
    // all - so a badge only ever covers a fixture or crowds an opening when a room genuinely leaves
    // no cleaner option (e.g. a room that's entirely doorway-adjacent).
    private static void DrawRoomLabels(
        SKCanvas canvas, IReadOnlyList<TileDto> tiles, IReadOnlyList<ApplianceDto> appliances,
        IReadOnlyList<FeatureDto> features, Bounds bounds)
    {
        var applianceTiles = new HashSet<(int X, int Y)>(appliances.Select(a => (a.X, a.Y)));
        var featureTiles = new HashSet<(int X, int Y)>(
            features.SelectMany(f => new[] { (f.Tile1X, f.Tile1Y), (f.Tile2X, f.Tile2Y) }));
        var unassignedIndexByRoomId = UnassignedIndexByRoomId(tiles);

        using var backgroundPaint = new SKPaint { Style = SKPaintStyle.Fill, Color = RoomLabelBackground, IsAntialias = true };
        using var borderPaint = new SKPaint { Style = SKPaintStyle.Stroke, Color = RoomLabelBorder, StrokeWidth = RoomLabelBorderPx, IsAntialias = true };
        using var textPaint = new SKPaint { Color = RoomLabelText, IsAntialias = true };
        using var font = new SKFont { Size = TileSizePx * 0.4f, Embolden = true };

        foreach (var room in tiles.GroupBy(t => t.RoomId))
        {
            var roomTiles = room.ToList();
            var candidates = roomTiles.Where(t => !applianceTiles.Contains((t.X, t.Y)) && !featureTiles.Contains((t.X, t.Y))).ToList();
            if (candidates.Count == 0)
            {
                candidates = roomTiles.Where(t => !applianceTiles.Contains((t.X, t.Y))).ToList();
            }
            if (candidates.Count == 0)
            {
                candidates = roomTiles;
            }

            var centroidX = candidates.Average(t => t.X);
            var centroidY = candidates.Average(t => t.Y);
            var labelTile = candidates
                .OrderBy(t => ((t.X - centroidX) * (t.X - centroidX)) + ((t.Y - centroidY) * (t.Y - centroidY)))
                .First();

            var (x, y) = CellOrigin(labelTile.X, labelTile.Y, bounds);
            var badgeRect = SKRect.Create(
                x + RoomLabelMarginPx, y + RoomLabelMarginPx,
                TileSizePx - (2 * RoomLabelMarginPx), TileSizePx - (2 * RoomLabelMarginPx));

            var code = labelTile.RoomType == "Unassigned"
                ? $"R{unassignedIndexByRoomId[labelTile.RoomId] + 1}"
                : LayoutColors.RoomCode(labelTile.RoomType);

            canvas.DrawRoundRect(badgeRect, RoomLabelRadiusPx, RoomLabelRadiusPx, backgroundPaint);
            canvas.DrawRoundRect(badgeRect, RoomLabelRadiusPx, RoomLabelRadiusPx, borderPaint);
            canvas.DrawText(code, badgeRect.MidX, badgeRect.MidY + (font.Size * 0.35f), SKTextAlign.Center, font, textPaint);
        }
    }

    // Unassigned rooms have no real per-room identity in the game data (they're just "the graph
    // never assigned this a type") - a shared "UNA" code on every one of them was ambiguous when a
    // layout has several, so each physical Unassigned room instead gets its own R1/R2/R3.../ number,
    // in first-seen tile order - the same order LayoutColors.ShadeColor already uses to give each
    // instance a distinguishable fill color, so "R2" always lines up with the second-shaded instance.
    private static Dictionary<int, int> UnassignedIndexByRoomId(IReadOnlyList<TileDto> tiles)
    {
        var indexByRoomId = new Dictionary<int, int>();
        foreach (var tile in tiles)
        {
            if (tile.RoomType == "Unassigned" && !indexByRoomId.ContainsKey(tile.RoomId))
            {
                indexByRoomId[tile.RoomId] = indexByRoomId.Count;
            }
        }
        return indexByRoomId;
    }

    // Draws an explicit, solid bar on every tile boundary that is neither same-room nor covered by a
    // door/hatch/front-door Feature - i.e. every real wall - so walls read as a deliberate barrier
    // the same way DrawFeatures already makes doors/hatches read as deliberate openings, rather than
    // being indistinguishable from the plain 1px hairline drawn between every tile regardless of
    // whether it's a real wall. There's no "Wall" concept in the underlying data (Engine/Layouts) -
    // a wall is just the absence of a Feature between two adjacent tiles of different RoomId (or a
    // tile and the exterior, i.e. no tile at all at that position) - so this is computed here from
    // tile/feature adjacency, not read off a field. Square corners (vs. DrawFeatures' rounded pill
    // shapes) reinforce "solid barrier" vs. "opening" as a second, shape-based cue.
    private static void DrawWalls(
        SKCanvas canvas, IReadOnlyList<TileDto> tiles, IReadOnlyList<FeatureDto> features, Bounds bounds,
        IReadOnlyDictionary<string, SKColor>? colorOverrides)
    {
        var roomIdByPos = tiles.ToDictionary(t => (t.X, t.Y), t => t.RoomId);
        var featureEdges = new HashSet<(int Ax, int Ay, int Bx, int By)>(
            features.Select(f => EdgeKey(f.Tile1X, f.Tile1Y, f.Tile2X, f.Tile2Y)));

        var wallEdges = new HashSet<(int Ax, int Ay, int Bx, int By)>();
        foreach (var tile in tiles)
        {
            foreach (var (dx, dy) in Neighbors4)
            {
                var neighborPos = (tile.X + dx, tile.Y + dy);
                var neighborRoomId = roomIdByPos.TryGetValue(neighborPos, out var rid) ? rid : (int?)null;
                if (neighborRoomId == tile.RoomId)
                {
                    continue;
                }

                var edge = EdgeKey(tile.X, tile.Y, neighborPos.Item1, neighborPos.Item2);
                if (!featureEdges.Contains(edge))
                {
                    wallEdges.Add(edge);
                }
            }
        }

        using var paint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            Color = Resolve(colorOverrides, "wall", LayoutColors.WallColor),
            IsAntialias = true,
        };
        foreach (var (ax, ay, bx, by) in wallEdges)
        {
            var dx = bx - ax;
            var dy = by - ay;
            var (x, y) = CellOrigin(ax, ay, bounds);

            var rect = dy > 0
                ? SKRect.Create(x, y - WallThicknessPx / 2f, TileSizePx, WallThicknessPx)
                : dy < 0
                    ? SKRect.Create(x, y + TileSizePx - WallThicknessPx / 2f, TileSizePx, WallThicknessPx)
                    : dx > 0
                        ? SKRect.Create(x + TileSizePx - WallThicknessPx / 2f, y, WallThicknessPx, TileSizePx)
                        : SKRect.Create(x - WallThicknessPx / 2f, y, WallThicknessPx, TileSizePx);

            canvas.DrawRect(rect, paint);
        }
    }

    // Normalizes an (unordered) pair of adjacent grid positions into a single lexically-sorted key,
    // so a wall/feature edge between A and B matches regardless of which tile happens to be Tile1.
    private static (int Ax, int Ay, int Bx, int By) EdgeKey(int x1, int y1, int x2, int y2) =>
        (x1 < x2 || (x1 == x2 && y1 < y2)) ? (x1, y1, x2, y2) : (x2, y2, x1, y1);

    // Hut-pair palette: well apart from the room colors and each other, readable under a cream number badge.
    private static readonly SKColor[] HutPairColors =
    [
        SKColor.Parse("#ff4fd8"), SKColor.Parse("#ffd23f"), SKColor.Parse("#a66bff"),
        SKColor.Parse("#ff8a5c"), SKColor.Parse("#35e0d0"), SKColor.Parse("#ffffff"),
    ];
    private static readonly SKColor HutNoPairColor = SKColor.Parse("#b8a688");

    private static SKColor PairColor(int pairIndex) => HutPairColors[pairIndex % HutPairColors.Length];

    private static void DrawAppliances(
        SKCanvas canvas, IReadOnlyList<ApplianceDto> appliances, Bounds bounds, string webRootPath)
    {
        using var boxPaint = new SKPaint { Color = ApplianceBoxColor, Style = SKPaintStyle.Fill, IsAntialias = true };
        using var iconPaint = new SKPaint { IsAntialias = true };
        using var textPaint = new SKPaint { Color = ApplianceTextColor, IsAntialias = true };
        using var font = new SKFont { Size = TileSizePx * 0.32f, Embolden = true };

        // Grabbers sitting next to a shed get a dot in that shed pair's color.
        var hutPairByTile = appliances
            .Where(a => a.PairIndex is not null)
            .ToDictionary(a => (a.X, a.Y), a => a.PairIndex!.Value);

        foreach (var appliance in appliances)
        {
            var (x, y) = CellOrigin(appliance.X, appliance.Y, bounds);
            var cx = x + (TileSizePx / 2f);
            var cy = y + (TileSizePx / 2f);

            if (appliance.Role is "shedInput" or "shedOutput")
            {
                DrawHut(canvas, cx, cy, appliance.PairIndex);
                continue;
            }

            var icon = ResolveIcon(appliance.IconFile, webRootPath);
            if (icon is not null)
            {
                // Top-down sprite: scaled to fit the tile (belts/grabbers nearly fill it, everything else keeps a
                // thin margin), rotated clockwise by the engine's rotation about the tile center.
                var fit = appliance.Role is "belt" or "grabber"
                    ? TileSizePx - HairlinePx
                    : TileSizePx - (2 * ApplianceMarginPx * 0.5f);
                var scale = Math.Min(fit / icon.Width, fit / icon.Height);
                var w = icon.Width * scale;
                var h = icon.Height * scale;
                canvas.Save();
                canvas.RotateDegrees(appliance.RotationDegrees, cx, cy);
                canvas.DrawBitmap(icon, SKRect.Create(cx - (w / 2f), cy - (h / 2f), w, h), SKSamplingOptions.Default, iconPaint);
                canvas.Restore();

                if (appliance.Role == "grabber")
                {
                    DrawGrabberPairDot(canvas, appliance, hutPairByTile, cx, cy);
                }
            }
            else
            {
                // No usable sprite (blank top-down render or missing from the dump): box + initials, rotated together.
                var boxRect = SKRect.Create(
                    x + ApplianceMarginPx, y + ApplianceMarginPx,
                    TileSizePx - (2 * ApplianceMarginPx), TileSizePx - (2 * ApplianceMarginPx));
                canvas.Save();
                canvas.RotateDegrees(appliance.RotationDegrees, cx, cy);
                canvas.DrawRoundRect(boxRect, ApplianceRadiusPx, ApplianceRadiusPx, boxPaint);
                var text = Abbreviate(appliance.ApplianceName);
                canvas.DrawText(text, cx, cy + (font.Size * 0.35f), SKTextAlign.Center, font, textPaint);
                canvas.Restore();
            }
        }
    }

    // A grabber's forward vector is (sin r, cos r) with +y up (engine rotation convention); the shed it feeds or is fed by
    // is the adjacent tile in front or behind it.
    private static void DrawGrabberPairDot(
        SKCanvas canvas, ApplianceDto grabber, Dictionary<(int X, int Y), int> hutPairByTile, float cx, float cy)
    {
        var rad = grabber.RotationDegrees * MathF.PI / 180f;
        var fx = (int)MathF.Round(MathF.Sin(rad));
        var fy = (int)MathF.Round(MathF.Cos(rad));
        if (!hutPairByTile.TryGetValue((grabber.X + fx, grabber.Y + fy), out var pair)
            && !hutPairByTile.TryGetValue((grabber.X - fx, grabber.Y - fy), out pair))
        {
            return;
        }
        using var fill = new SKPaint { Color = PairColor(pair), Style = SKPaintStyle.Fill, IsAntialias = true };
        using var edge = new SKPaint { Color = RoomLabelBorder, Style = SKPaintStyle.Stroke, StrokeWidth = TileSizePx * 0.04f, IsAntialias = true };
        var r = TileSizePx * 0.12f;
        canvas.DrawCircle(cx, cy, r, fill);
        canvas.DrawCircle(cx, cy, r, edge);
    }

    // North Pole shed placeholder: the top-down render is blank, so it is drawn - a rounded tile in the pair's color with a
    // roof outline and the pair number on a cream badge. Input and output huts of a pair look the same; the grabber arrows
    // show which way items move.
    private static void DrawHut(SKCanvas canvas, float cx, float cy, int? pairIndex)
    {
        var color = pairIndex is { } p ? PairColor(p) : HutNoPairColor;
        var half = (TileSizePx / 2f) - (TileSizePx * 0.09f);
        var body = new SKRect(cx - half, cy - half, cx + half, cy + half);
        using var fill = new SKPaint { Color = color, Style = SKPaintStyle.Fill, IsAntialias = true };
        using var line = new SKPaint { Color = RoomLabelBorder, Style = SKPaintStyle.Stroke, StrokeWidth = TileSizePx * 0.05f, IsAntialias = true };
        canvas.DrawRoundRect(body, TileSizePx * 0.14f, TileSizePx * 0.14f, fill);
        canvas.DrawRoundRect(body, TileSizePx * 0.14f, TileSizePx * 0.14f, line);
        var roof = body;
        roof.Inflate(-TileSizePx * 0.09f, -TileSizePx * 0.09f);
        canvas.DrawRect(roof, line);
        canvas.DrawLine(cx, roof.Top, cx, roof.Bottom, line);

        if (pairIndex is not { } n)
        {
            return;
        }
        using var badge = new SKPaint { Color = RoomLabelBackground, Style = SKPaintStyle.Fill, IsAntialias = true };
        using var text = new SKPaint { Color = RoomLabelText, IsAntialias = true };
        using var numberFont = new SKFont { Size = TileSizePx * 0.36f, Embolden = true };
        var label = (n + 1).ToString();
        var halfW = Math.Max(TileSizePx * 0.14f, numberFont.MeasureText(label) / 2f) + (TileSizePx * 0.06f);
        canvas.DrawRoundRect(new SKRect(cx - halfW, cy - (TileSizePx * 0.19f), cx + halfW, cy + (TileSizePx * 0.19f)), TileSizePx * 0.08f, TileSizePx * 0.08f, badge);
        canvas.DrawText(label, cx, cy + (numberFont.Size * 0.35f), SKTextAlign.Center, numberFont, text);
    }

    private static void DrawFeatures(
        SKCanvas canvas, IReadOnlyList<FeatureDto> features, Bounds bounds,
        IReadOnlyDictionary<string, SKColor>? colorOverrides)
    {
        using var paint = new SKPaint { Style = SKPaintStyle.Fill, IsAntialias = true };

        foreach (var feature in features)
        {
            var dx = feature.Tile2X - feature.Tile1X;
            var dy = feature.Tile2Y - feature.Tile1Y;
            var (x, y) = CellOrigin(feature.Tile1X, feature.Tile1Y, bounds);
            var thickness = string.Equals(feature.Type, "FrontDoor", StringComparison.OrdinalIgnoreCase)
                ? FrontDoorThicknessPx
                : FeatureThicknessPx;

            // North is up (screen y decreases toward larger tile.Y - see CellOrigin). Centered ON
            // the shared boundary between Tile1/Tile2 (half the bar's thickness on each tile's
            // side), not flush against one edge of Tile1's own cell - the latter used to make the
            // bar hug whichever tile happened to be Tile1 in the underlying data, which isn't
            // consistent from one feature to the next, so visually similar doors/hatches looked
            // like they were "randomly picking a side" instead of all centering the same way.
            var rect = dy > 0
                ? SKRect.Create(x, y - thickness / 2f, TileSizePx, thickness)
                : dy < 0
                    ? SKRect.Create(x, y + TileSizePx - thickness / 2f, TileSizePx, thickness)
                    : dx > 0
                        ? SKRect.Create(x + TileSizePx - thickness / 2f, y, thickness, TileSizePx)
                        : SKRect.Create(x - thickness / 2f, y, thickness, TileSizePx);

            // "doorreversed" shares the "door" override key too - the default table already
            // collapses them to the same hex (LayoutColors.FeatureColors), so a player picking one
            // "Door" swatch should recolor both.
            var overrideKey = string.Equals(feature.Type, "doorreversed", StringComparison.OrdinalIgnoreCase)
                ? "door"
                : feature.Type.ToLowerInvariant();
            paint.Color = Resolve(colorOverrides, overrideKey, LayoutColors.FeatureColor(feature.Type));
            canvas.DrawRoundRect(rect, FeatureRadiusPx, FeatureRadiusPx, paint);
        }
    }

    // North is up: increasing tile.Y moves toward the top of the image (smaller pixel Y), matching
    // app.js:247's `gridRow = maxY - tile.y + 1`.
    private static (float X, float Y) CellOrigin(int tileX, int tileY, Bounds bounds) =>
        ((tileX - bounds.MinX) * TileSizePx, (bounds.MaxY - tileY) * TileSizePx);

    private static SKBitmap? ResolveIcon(string? iconFile, string webRootPath)
    {
        if (string.IsNullOrEmpty(iconFile))
        {
            return null;
        }
        return IconCache.GetOrAdd(iconFile, f =>
        {
            var path = Path.Combine(webRootPath, "images", "appliances", Path.GetFileName(f));
            return File.Exists(path) ? SKBitmap.Decode(path) : null;
        });
    }

    // Port of app.js:157-162's abbreviate().
    private static string Abbreviate(string name)
    {
        var words = name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return "?";
        }
        if (words.Length == 1)
        {
            return words[0].Length <= 3 ? words[0].ToUpperInvariant() : words[0][..3].ToUpperInvariant();
        }
        return string.Concat(words.Take(3).Select(w => char.ToUpperInvariant(w[0])));
    }

    private readonly record struct Bounds(int MinX, int MaxX, int MinY, int MaxY)
    {
        public int Width => MaxX - MinX + 1;
        public int Height => MaxY - MinY + 1;
    }
}
