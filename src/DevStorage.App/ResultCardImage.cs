using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using Point = System.Windows.Point;
using FlowDirection = System.Windows.FlowDirection;
using FontStyles = System.Windows.FontStyles;

namespace DevStorage.App;

/// <summary>
/// A picture of a result ("Moved 12.4 GB to the Recycle Bin") to share, the way
/// people post "freed 80 GB" screenshots. Drawn here and saved where the person
/// chooses; nothing is sent anywhere. It holds only the result sentence and the
/// app's name: no paths, file names or anything else from the computer.
/// </summary>
public static class ResultCardImage
{
    public const int Width = 1200;
    public const int Height = 630;

    /// <summary>The drive as one bar: what stays used, what was cleared (green) and what is free; and the two labels under it.</summary>
    public sealed record DriveBar(long TotalBytes, long FreeBytes, long ClearedBytes, string Label);

    public static byte[] RenderPng(string result, string tagline, DriveBar? bar = null)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var background = new LinearGradientBrush(
                Color.FromRgb(0x14, 0x1E, 0x2E), Color.FromRgb(0x1F, 0x4E, 0x3D), 35);
            dc.DrawRectangle(background, null, new Rect(0, 0, Width, Height));
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x5C, 0xC9, 0x8A)), null,
                new Rect(80, 120, 14, 250), 7, 7);

            var dpi = 1.0;
            var headline = Text(result, 54, FontWeights.SemiBold, Brushes.White, dpi);
            headline.MaxTextWidth = Width - 200;
            headline.MaxTextHeight = bar is null ? 320 : 250;
            headline.Trimming = TextTrimming.WordEllipsis;
            dc.DrawText(headline, new Point(130, 120));

            if (bar is { TotalBytes: > 0 } b)
            {
                // Used before = everything not free; of it, the cleared part waits in the Recycle Bin until emptied.
                const double left = 130, top = 390, width = Width - 260, height = 26;
                var used = Math.Clamp((double)(b.TotalBytes - b.FreeBytes) / b.TotalBytes, 0, 1);
                var cleared = Math.Clamp((double)b.ClearedBytes / b.TotalBytes, 0, used);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x3A, 0x45, 0x55)), null, new Rect(left, top, width, height), 6, 6);
                dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(0x8E, 0x99, 0xA8)), null, new Rect(left, top, width * (used - cleared), height), 6, 6);
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x5C, 0xC9, 0x8A)), null, new Rect(left + width * (used - cleared), top, width * cleared, height));
                var label = Text(b.Label, 22, FontWeights.Normal, new SolidColorBrush(Color.FromRgb(0xC8, 0xCE, 0xD6)), dpi);
                label.MaxTextWidth = width;
                dc.DrawText(label, new Point(left, top + height + 10));
            }

            var brand = Text("Sparewise", 34, FontWeights.SemiBold, new SolidColorBrush(Color.FromRgb(0x5C, 0xC9, 0x8A)), dpi);
            dc.DrawText(brand, new Point(130, Height - 150));

            var line = Text(tagline, 24, FontWeights.Normal, new SolidColorBrush(Color.FromRgb(0xC8, 0xCE, 0xD6)), dpi);
            line.MaxTextWidth = Width - 200;
            dc.DrawText(line, new Point(130, Height - 100));
        }

        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static FormattedText Text(string text, double size, FontWeight weight, Brush brush, double dpi) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal), size, brush, dpi);
}
