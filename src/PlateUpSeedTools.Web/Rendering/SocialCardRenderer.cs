using PlateUpSeedTools.Web.Contracts;
using SkiaSharp;

namespace PlateUpSeedTools.Web.Rendering;

/// <summary>
/// The 1200x630 link-preview card (Open Graph image) for the site: branding on the left, and on the right a real,
/// freshly rendered layout (the "seed of the day", see Endpoints/SocialEndpoints) as a slightly tilted card - the same
/// image the previewer produces, so the embed shows what the tool actually does.
/// </summary>
public static class SocialCardRenderer
{
    public const int Width = 1200;
    public const int Height = 630;

    private static readonly SKColor Bg = SKColor.Parse("#1b1410");
    private static readonly SKColor BgLight = SKColor.Parse("#2b2018");
    private static readonly SKColor Text = SKColor.Parse("#f1e6d8");
    private static readonly SKColor Muted = SKColor.Parse("#b8a794");
    private static readonly SKColor Accent = SKColor.Parse("#e0793c");
    private static readonly SKColor AccentStrong = SKColor.Parse("#ff9142");
    private static readonly SKColor PanelBorder = SKColor.Parse("#3a2c20");

    public static byte[] Render(LayoutResponse layout, string webRootPath, string? settingCaption = null, string label = "This week\u2019s seed")
    {
        using var bitmap = new SKBitmap(Width, Height);
        using var canvas = new SKCanvas(bitmap);
        DrawBackground(canvas);
        DrawBranding(canvas);
        DrawLayoutCard(canvas, layout, webRootPath, settingCaption ?? layout.SettingName, label);

        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static void DrawBackground(SKCanvas canvas)
    {
        using (var paint = new SKPaint())
        {
            paint.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(0, Height), [BgLight, Bg], SKShaderTileMode.Clamp);
            canvas.DrawRect(0, 0, Width, Height, paint);
        }

        // Warm glow behind the layout card, a faint one bottom-left, and a thin accent rule along the top edge.
        using (var paint = new SKPaint())
        {
            paint.Shader = SKShader.CreateRadialGradient(new SKPoint(900, 300), 520, [Accent.WithAlpha(70), Accent.WithAlpha(0)], SKShaderTileMode.Clamp);
            canvas.DrawRect(0, 0, Width, Height, paint);
        }

        using (var paint = new SKPaint())
        {
            paint.Shader = SKShader.CreateRadialGradient(new SKPoint(80, 640), 360, [AccentStrong.WithAlpha(34), AccentStrong.WithAlpha(0)], SKShaderTileMode.Clamp);
            canvas.DrawRect(0, 0, Width, Height, paint);
        }

        using var rule = new SKPaint { Color = Accent };
        canvas.DrawRect(0, 0, Width, 8, rule);
    }

    private static void DrawBranding(SKCanvas canvas)
    {
        using var titleFont = new SKFont { Size = 92, Embolden = true };
        using var tagFont = new SKFont { Size = 31 };
        using var chipFont = new SKFont { Size = 23, Embolden = true };
        using var urlFont = new SKFont { Size = 26, Embolden = true };
        using var paint = new SKPaint { IsAntialias = true };

        const float left = 72;

        paint.Color = Text;
        canvas.DrawText("PlateUp", left, 188, SKTextAlign.Left, titleFont, paint);
        var seedWidth = titleFont.MeasureText("Seed ");
        paint.Color = AccentStrong;
        canvas.DrawText("Seed", left, 286, SKTextAlign.Left, titleFont, paint);
        paint.Color = Text;
        canvas.DrawText("Tools", left + seedWidth, 286, SKTextAlign.Left, titleFont, paint);

        paint.Color = Muted;
        canvas.DrawText("See what a seed actually builds,", left, 356, SKTextAlign.Left, tagFont, paint);
        canvas.DrawText("before you play it.", left, 396, SKTextAlign.Left, tagFont, paint);

        // Three tool chips.
        var x = left;
        const float chipY = 452;
        foreach (var label in new[] { "Previewer", "Search", "Explorer" })
        {
            var w = chipFont.MeasureText(label) + 52;
            using (var fill = new SKPaint { Color = SKColor.Parse("#241b15"), IsAntialias = true })
            {
                canvas.DrawRoundRect(x, chipY, w, 46, 23, 23, fill);
            }

            using (var stroke = new SKPaint { Color = PanelBorder, Style = SKPaintStyle.Stroke, StrokeWidth = 2, IsAntialias = true })
            {
                canvas.DrawRoundRect(x, chipY, w, 46, 23, 23, stroke);
            }

            paint.Color = Accent;
            canvas.DrawCircle(x + 22, chipY + 23, 5, paint);
            paint.Color = Text;
            canvas.DrawText(label, x + 36, chipY + 31, SKTextAlign.Left, chipFont, paint);
            x += w + 14;
        }

        paint.Color = AccentStrong;
        canvas.DrawText("pu.scooom.com", left, 574, SKTextAlign.Left, urlFont, paint);
    }

    private static void DrawLayoutCard(SKCanvas canvas, LayoutResponse layout, string webRootPath, string caption, string label)
    {
        var png = LayoutImageRenderer.Render(layout, webRootPath);
        using var layoutBitmap = SKBitmap.Decode(png);

        // Fit the layout image into the right-hand box, preserving aspect ratio.
        const float boxW = 500;
        const float boxH = 430;
        var scale = Math.Min(boxW / layoutBitmap.Width, boxH / layoutBitmap.Height);
        var w = layoutBitmap.Width * scale;
        var h = layoutBitmap.Height * scale;
        var cx = 905f;
        var cy = 292f;

        canvas.Save();
        canvas.Translate(cx, cy);
        canvas.RotateDegrees(-3.5f);

        // Soft drop shadow + a light border so the card lifts off the background.
        using (var shadow = new SKPaint { Color = SKColors.Black.WithAlpha(150), IsAntialias = true })
        {
            shadow.ImageFilter = SKImageFilter.CreateBlur(16, 16);
            canvas.DrawRoundRect(-w / 2 + 6, -h / 2 + 16, w, h, 14, 14, shadow);
        }

        var rect = new SKRect(-w / 2, -h / 2, w / 2, h / 2);
        using (var clip = new SKPath())
        {
            clip.AddRoundRect(rect, 12, 12);
            canvas.Save();
            canvas.ClipPath(clip, SKClipOperation.Intersect, true);
            using var imagePaint = new SKPaint { IsAntialias = true };
            using var sampling = SKImage.FromBitmap(layoutBitmap);
            canvas.DrawImage(sampling, rect, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), imagePaint);
            canvas.Restore();
        }

        using (var border = new SKPaint { Color = SKColor.Parse("#b8a688"), Style = SKPaintStyle.Stroke, StrokeWidth = 3, IsAntialias = true })
        {
            canvas.DrawRoundRect(rect, 12, 12, border);
        }

        canvas.Restore();

        // Caption: this is a real layout, here is which one.
        using var captionFont = new SKFont { Size = 21, Embolden = true };
        using var captionPaint = new SKPaint { Color = Muted, IsAntialias = true };
        canvas.DrawText($"{label}: {layout.Seed} \u00b7 {caption}", cx, 584, SKTextAlign.Center, captionFont, captionPaint);
    }
}
