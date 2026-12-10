using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DevStorage.App;
using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>Real pictures, drawn and saved here, fingerprinted through Windows' own decoders.</summary>
public sealed class ImageFingerprintTests
{
    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
    }

    /// <summary>A simple scene: a light sky, a dark hill and a sun, or its mirror image.</summary>
    private static void Save(string path, int width, int height, bool mirrored, BitmapEncoder encoder)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Colors.SkyBlue, Colors.White, 90), null, new Rect(0, 0, width, height));
            var hill = new EllipseGeometry(new Point(mirrored ? width * 0.8 : width * 0.2, height), width * 0.6, height * 0.5);
            dc.DrawGeometry(Brushes.DarkGreen, null, hill);
            dc.DrawEllipse(Brushes.Gold, null, new Point(mirrored ? width * 0.15 : width * 0.85, height * 0.2), width * 0.08, width * 0.08);
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var file = File.Create(path);
        encoder.Save(file);
    }

    [Fact]
    public void A_resized_jpeg_copy_looks_alike_and_a_different_picture_does_not()
    {
        using var s = new SandboxDirectory();
        string original = Path.Combine(s.Root, "Camera", "photo.png"),
               copy = Path.Combine(s.Root, "Shared", "photo small.jpg"),
               other = Path.Combine(s.Root, "Camera", "other.png");

        OnSta(() =>
        {
            Save(original, 640, 480, false, new PngBitmapEncoder());
            Save(copy, 320, 240, false, new JpegBitmapEncoder { QualityLevel = 70 });
            Save(other, 640, 480, true, new PngBitmapEncoder());
        });

        var old = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        foreach (var f in new[] { original, copy, other }) File.SetLastAccessTimeUtc(f, old);

        var hashes = new[] { original, copy, other }.Select(f => (f, ImageFingerprint.Compute(f)!.Value)).ToList();
        var groups = SimilarImages.Group(hashes);

        var group = Assert.Single(groups);
        Assert.Equal(new[] { original, copy }.Order(StringComparer.OrdinalIgnoreCase), group);
        foreach (var f in new[] { original, copy, other }) Assert.Equal(old, File.GetLastAccessTimeUtc(f));
    }

    [Fact]
    public void A_file_that_is_not_a_picture_gives_no_fingerprint()
    {
        using var s = new SandboxDirectory();
        var fake = s.CreateFile("notes/fake.jpg", 500);

        Assert.Null(ImageFingerprint.Compute(fake));
    }
}
