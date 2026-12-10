using System.Runtime.InteropServices;

namespace DevStorage.Core;

/// <summary>
/// Whether this copy runs from the Microsoft Store (MSIX) package, and the paths that stay valid there.
///
/// A Store install lives under WindowsApps in a folder named after the version, so a path to the
/// program changes with every update. Anything written down for later (an AI assistant's settings, a
/// scheduled task) uses the app alias instead, which Windows keeps at one place for the user.
/// </summary>
public static class StorePackage
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int length, char[]? name);

    private const int ErrorInsufficientBuffer = 122;

    public static bool IsPackaged { get; } = Detect();

    private static bool Detect()
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            // Only Windows' positive answer counts: with a package it asks for a bigger buffer. Any other
            // result (no package, or an error on an unusual system) is a normal install, which keeps the
            // Updates button rather than hiding it on a guess.
            var length = 0;
            return GetCurrentPackageFullName(ref length, null) == ErrorInsufficientBuffer && length > 0;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    /// <summary>Where Windows puts app aliases for the current user.</summary>
    public static string AliasFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps");

    /// <summary>
    /// A path to <paramref name="exeName"/> that outlives updates: the app alias in a Store install,
    /// otherwise <paramref name="installed"/>.
    /// </summary>
    public static string LastingPath(string exeName, string installed) =>
        IsPackaged ? Path.Combine(AliasFolder, exeName) : installed;
}
