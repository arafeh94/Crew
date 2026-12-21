using Crew.Core.Ai;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Text;
using Windows.Foundation;
using Windows.UI;
using Colors = Microsoft.UI.Colors;

namespace Crew.App.Services;

/// <summary>
/// Draws the image viewer's AI edits (<see cref="ImageEdits"/>) with Win2D: Crew changes the picture itself, the model
/// only says what to change. Everything is in picture pixels (96 DPI, so a DIP is a pixel).
/// </summary>
public static class ImageEditor
{
    private const float Dpi = 96;

    private static async Task<CanvasBitmap> LoadAsync(string path)
    {
        using var stream = File.OpenRead(path).AsRandomAccessStream();
        return await CanvasBitmap.LoadAsync(CanvasDevice.GetSharedDevice(), stream, Dpi);
    }

    private static async Task SaveAsync(CanvasRenderTarget target, string path)
    {
        using var stream = File.Create(path).AsRandomAccessStream();
        await target.SaveAsync(stream, CanvasBitmapFileFormat.Png);
    }

    public static async Task<(int Width, int Height)> SizeAsync(string path)
    {
        using var bitmap = await LoadAsync(path);
        return ((int)bitmap.SizeInPixels.Width, (int)bitmap.SizeInPixels.Height);
    }

    /// <summary>Saves <paramref name="path"/> drawn at <paramref name="width"/> x <paramref name="height"/> (the copy the model sees).</summary>
    public static async Task ResizeAsync(string path, int width, int height, string output)
    {
        using var source = await LoadAsync(path);
        using var target = new CanvasRenderTarget(CanvasDevice.GetSharedDevice(), width, height, Dpi);
        using (var ds = target.CreateDrawingSession())
            ds.DrawImage(source, new Rect(0, 0, width, height), source.Bounds, 1, CanvasImageInterpolation.HighQualityCubic);
        await SaveAsync(target, output);
    }

    /// <summary>Draws <paramref name="edits"/> (picture pixels) in order on the picture at <paramref name="path"/>; copies take from it as it was.</summary>
    public static async Task ApplyAsync(string path, IReadOnlyList<ImageEdit> edits, string output)
    {
        using var source = await LoadAsync(path);
        int w = (int)source.SizeInPixels.Width, h = (int)source.SizeInPixels.Height;
        using var target = new CanvasRenderTarget(CanvasDevice.GetSharedDevice(), w, h, Dpi);
        using (var ds = target.CreateDrawingSession())
        {
            ds.DrawImage(source);
            foreach (var e in edits)
            {
                var box = new Rect(e.X, e.Y, e.W, e.H);
                switch (e.Op)
                {
                    case ImageEdits.Fill:
                        ds.FillRectangle(box, ToColor(e.Color) ?? Around(source, box, w, h));
                        break;
                    case ImageEdits.Copy:
                        ds.DrawImage(source, new Rect(e.ToX, e.ToY, e.W, e.H), box);
                        break;
                    case ImageEdits.Text:
                        using (var format = new CanvasTextFormat
                        {
                            FontFamily = "Segoe UI",
                            FontSize = (float)e.Size,
                            FontWeight = e.Bold ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal,
                            WordWrapping = CanvasWordWrapping.NoWrap,
                        })
                            ds.DrawText(e.Text ?? "", (float)e.X, (float)e.Y, ToColor(e.Color) ?? Colors.Black, format); // not a theme colour: pixels of the picture
                        break;
                }
            }
        }
        await SaveAsync(target, output);
    }

    /// <summary>The colour seen most on a 2-pixel ring just outside <paramref name="box"/>: what the box sits on.</summary>
    private static Color Around(CanvasBitmap source, Rect box, int w, int h)
    {
        int x0 = Math.Max(0, (int)box.X - 2), y0 = Math.Max(0, (int)box.Y - 2);
        int x1 = Math.Min(w, (int)Math.Ceiling(box.X + box.Width) + 2), y1 = Math.Min(h, (int)Math.Ceiling(box.Y + box.Height) + 2);
        if (x1 <= x0 || y1 <= y0) return Colors.White; // not a theme colour: pixels of the picture
        var pixels = source.GetPixelColors(x0, y0, x1 - x0, y1 - y0);
        var ring = new List<Color>();
        for (var y = y0; y < y1; y++)
            for (var x = x0; x < x1; x++)
                if (x < box.X || y < box.Y || x >= box.X + box.Width || y >= box.Y + box.Height)
                    ring.Add(pixels[(y - y0) * (x1 - x0) + (x - x0)]);
        return ImageEdits.MostCommon(ring) ?? Colors.White; // not a theme colour: pixels of the picture
    }

    private static Color? ToColor(string? hex) =>
        ImageEdits.Hex(hex) is { } s ? Color.FromArgb(255, Convert.ToByte(s[1..3], 16), Convert.ToByte(s[3..5], 16), Convert.ToByte(s[5..7], 16)) : null;
}
