using System.Diagnostics;

namespace DevStorage.Tests;

/// <summary>
/// Creates a directory link for tests. On Windows it makes a junction, which
/// needs no special rights (symbolic links need Developer Mode, and without it
/// the link tests used to skip silently and prove nothing). Returns false only
/// where no kind of link can be made.
/// </summary>
internal static class LinkMaker
{
    public static bool TryLink(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            using var p = Process.Start(new ProcessStartInfo("cmd.exe")
            {
                ArgumentList = { "/c", "mklink", "/J", link, target },
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            })!;
            p.WaitForExit(10_000);
            return Directory.Exists(link);
        }

        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            return false;
        }
    }
}
