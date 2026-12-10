using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using DevStorage.Core.Analysis;

namespace DevStorage.App;

/// <summary>
/// Fingerprints a video from the frame Windows already shows for it in File Explorer (its
/// thumbnail cache), so the video itself is not read or decoded and does not look recently used.
/// Videos Windows has not made a thumbnail for yet give no fingerprint.
/// </summary>
public static class VideoFingerprint
{
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Size size, int flags, out IntPtr bitmap);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Size { public int Width, Height; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    private static extern void SHCreateItemFromParsingName(string path, IntPtr bindContext, [MarshalAs(UnmanagedType.LPStruct)] Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    // Cache only, on its own: with "thumbnail only" added Windows refuses even cached frames (checked),
    // and with nothing cached it returns no picture rather than the file icon (checked), so an
    // un-previewed video can never match another by sharing the icon.
    private const int InCacheOnly = 0x10;

    /// <summary>The fingerprint of the cached frame, or null when Windows has none cached.</summary>
    public static ulong? FromCachedThumbnail(string path)
    {
        IntPtr bitmap = IntPtr.Zero;
        try
        {
            SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItemImageFactory).GUID, out var factory);
            if (factory.GetImage(new Size { Width = 96, Height = 96 }, InCacheOnly, out bitmap) != 0 || bitmap == IntPtr.Zero)
                return null;
            var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var scaled = new TransformedBitmap(source, new ScaleTransform(9.0 / source.PixelWidth, 8.0 / source.PixelHeight));
            var gray = new FormatConvertedBitmap(scaled, PixelFormats.Gray8, null, 0);
            if (gray.PixelWidth != 9 || gray.PixelHeight != 8) return null;
            var pixels = new byte[72];
            gray.CopyPixels(pixels, 9, 0);
            return SimilarImages.DifferenceHash(pixels);
        }
        catch (Exception ex) when (ex is COMException or ArgumentException or InvalidOperationException or FileNotFoundException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
        }
    }
}
