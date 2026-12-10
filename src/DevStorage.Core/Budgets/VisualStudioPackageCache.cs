using DevStorage.Core.Engine;
using Microsoft.Win32;

namespace DevStorage.Core.Budgets;

public enum VsPackageCacheSituation { NotInstalled, Kept, NotKept, Unreadable }

/// <summary>What Visual Studio's installer keeps and the setting that decides it.</summary>
/// <param name="Bytes">What the package cache holds now; null when the folder could not be measured.</param>
/// <param name="KeepDownloadedPayloads">The policy value: null when not set (Visual Studio then keeps everything).</param>
/// <param name="CachePath">The policy value that moves the cache elsewhere; null when not set.</param>
public sealed record VsPackageCacheStatus(string Folder, long? Bytes, bool? KeepDownloadedPayloads, string? CachePath, VsPackageCacheSituation Situation)
{
    /// <summary>What is set and where to change it, in English.</summary>
    public string Advice => Describe(Wording.English);

    public string Describe(Wording.Say say)
    {
        var what = Situation switch
        {
            VsPackageCacheSituation.NotInstalled => say("Visual Studio is not installed here."),
            VsPackageCacheSituation.NotKept => say("Visual Studio's installer is set not to keep downloaded packages: it removes each one after installing it."),
            VsPackageCacheSituation.Kept when Bytes is { } b => say("Visual Studio keeps every installer package it ever downloaded ({0}) so repairs and changes work offline.", Readable(b)),
            VsPackageCacheSituation.Kept => say("Visual Studio keeps every installer package it ever downloaded so repairs and changes work offline."),
            _ => say("Visual Studio's package cache could not be read.")
        };
        if (Situation is not VsPackageCacheSituation.Kept) return what;
        return what + " " + say("To stop keeping them, run the Visual Studio Installer with --nocache, or as administrator set KeepDownloadedPayloads to 0 under HKLM\\SOFTWARE\\Policies\\Microsoft\\VisualStudio\\Setup; Visual Studio then downloads what a change needs.");
    }

    private static string Readable(long bytes)
    {
        double b = bytes;
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var u = 0;
        while (b >= 1024 && u < units.Length - 1) { b /= 1024; u++; }
        return u == 0 ? $"{b:0} B" : $"{b:0.0} {units[u]}";
    }
}

/// <summary>
/// Reports Visual Studio's installer package cache (%ProgramData%\Microsoft\VisualStudio\Packages, often several
/// GB) and the policy that decides whether packages are kept after installing, read only. The policy lives under
/// HKLM, so changing it needs administrator rights: this tool says what is set and where to change it, and nothing
/// more (Microsoft Learn, "Disable or move the package cache").
/// </summary>
public static class VisualStudioPackageCache
{
    public const string PolicyKey = @"SOFTWARE\Policies\Microsoft\VisualStudio\Setup";

    public static string DefaultFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Microsoft", "VisualStudio", "Packages");

    /// <summary>The policy values from HKLM (readable without administrator rights); nulls when absent or unreadable.</summary>
    public static (bool? KeepDownloadedPayloads, string? CachePath) ReadPolicy()
    {
        if (!OperatingSystem.IsWindows()) return (null, null);
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(PolicyKey);
            if (key is null) return (null, null);
            bool? keep = key.GetValue("KeepDownloadedPayloads") is int k ? k != 0 : null;
            var path = key.GetValue("CachePath") as string;
            return (keep, string.IsNullOrWhiteSpace(path) ? null : path);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return (null, null); }
    }

    public static VsPackageCacheStatus Read() { var (keep, path) = ReadPolicy(); return Read(path ?? DefaultFolder(), keep, path); }

    /// <summary>Separate from the machine so tests can point it at a generated folder and a chosen policy.</summary>
    public static VsPackageCacheStatus Read(string folder, bool? keepDownloadedPayloads, string? cachePath)
    {
        if (!Directory.Exists(folder)) return new(folder, null, keepDownloadedPayloads, cachePath, VsPackageCacheSituation.NotInstalled);
        if (keepDownloadedPayloads == false) return new(folder, Measure(folder), false, cachePath, VsPackageCacheSituation.NotKept);
        var bytes = Measure(folder);
        return new(folder, bytes, keepDownloadedPayloads, cachePath, bytes is null ? VsPackageCacheSituation.Unreadable : VsPackageCacheSituation.Kept);
    }

    private static long? Measure(string folder)
    {
        try { return Cleanup.FolderMover.SizeOf(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }
}
