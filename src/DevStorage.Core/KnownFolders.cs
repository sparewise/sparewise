using System.Runtime.InteropServices;

namespace DevStorage.Core;

/// <summary>
/// Folders Windows lets a person move (Downloads to D:\, a OneDrive folder, a translated name): asked of Windows
/// rather than assumed under the profile. .NET has no SpecialFolder for Downloads.
/// </summary>
public static class KnownFolders
{
    private static readonly Guid DownloadsId = new("374DE290-123F-4565-9164-39C4925E467B");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

    /// <summary>Where this person's Downloads folder is now; the profile's Downloads when Windows cannot say.</summary>
    public static string Downloads
    {
        get
        {
            var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (!OperatingSystem.IsWindows()) return fallback;
            var id = DownloadsId;
            IntPtr path = IntPtr.Zero;
            try
            {
                return SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out path) == 0 && Marshal.PtrToStringUni(path) is { Length: > 0 } found
                    ? found
                    : fallback;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return fallback; }
            finally { if (path != IntPtr.Zero) Marshal.FreeCoTaskMem(path); }
        }
    }
}
