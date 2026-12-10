using System.Runtime.Versioning;
using Microsoft.Win32;

namespace DevStorage.Core.Budgets;

public enum StorageSenseState { On, Off, NotKnown }

/// <summary>
/// Windows' own automatic cleanup (Storage Sense): when on, Windows empties temp
/// files and old Recycle Bin items by itself, so they never pile up. Read only:
/// the setting is Windows' to change, on its own page, so the app only says
/// whether it is on and opens that page. Windows keeps the switch as value "01"
/// under HKCU\...\StorageSense\Parameters\StoragePolicy (1 on, 0 off).
/// </summary>
public static class StorageSense
{
    public const string SettingsPage = "ms-settings:storagesense";

    public static StorageSenseState Read()
    {
        if (!OperatingSystem.IsWindows()) return StorageSenseState.NotKnown;
        return ReadWindows();
    }

    /// <summary>The state from the stored value: 1 on, 0 off, anything else or missing not known.</summary>
    public static StorageSenseState FromValue(object? value) => value switch
    {
        1 => StorageSenseState.On,
        0 => StorageSenseState.Off,
        _ => StorageSenseState.NotKnown
    };

    [SupportedOSPlatform("windows")]
    private static StorageSenseState ReadWindows()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\StorageSense\Parameters\StoragePolicy");
            // Missing is not known, not off: the page itself shows the truth.
            return FromValue(key?.GetValue("01"));
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return StorageSenseState.NotKnown;
        }
    }
}
