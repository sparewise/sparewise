using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DevStorage.Core.Analysis;
using DevStorage.Core.Scanning;

namespace DevStorage.App;

/// <summary>
/// Fingerprints pictures for "looks alike" (SimilarImages), using Windows' own
/// image decoders. Each file is read through the access-time-preserving reader,
/// so looking never makes a photo seem recently used; the picture is decoded
/// straight down to 9×8 dots, which keeps even large photos fast.
/// </summary>
public static class ImageFingerprint
{
    private static readonly HashSet<string> Pictures = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tif", ".tiff", ".heic", ".webp" };

    public static bool IsPicture(string path) => Pictures.Contains(Path.GetExtension(path));

    /// <summary>The picture's fingerprint, or null when Windows cannot decode it.</summary>
    public static ulong? Compute(string path)
    {
        try
        {
            using var stream = AccessTimePreservingFile.OpenRead(path);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = 9;
            image.DecodePixelHeight = 8;
            image.StreamSource = stream;
            image.EndInit();

            // DecodePixel sizes are a request; scale exactly to 9×8 and to grey.
            var scaled = new TransformedBitmap(image, new ScaleTransform(9.0 / image.PixelWidth, 8.0 / image.PixelHeight));
            var gray = new FormatConvertedBitmap(scaled, PixelFormats.Gray8, null, 0);
            if (gray.PixelWidth != 9 || gray.PixelHeight != 8) return null;

            var pixels = new byte[72];
            gray.CopyPixels(pixels, 9, 0);
            return SimilarImages.DifferenceHash(pixels);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                       or FileFormatException or ArgumentException or InvalidOperationException
                                       or System.Runtime.InteropServices.COMException or OverflowException)
        {
            return null;
        }
    }
}
