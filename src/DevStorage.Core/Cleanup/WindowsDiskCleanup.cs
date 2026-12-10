namespace DevStorage.Core.Cleanup;

/// <summary>
/// Windows' own Disk Cleanup, run for its system-file leftovers without its dialog: each chosen
/// category is marked in the registry with a number, cleanmgr /sagerun:number cleans those, and
/// the marks are removed again. Needs an administrator, so it runs as one command behind one
/// Windows prompt. Only categories that are pure leftovers are ever marked; anything that holds
/// the person's files (Downloads, File History versions), empties the Recycle Bin for good, or
/// takes away a way back (the previous Windows, reset images, old drivers) is never included.
/// </summary>
public static class WindowsDiskCleanup
{
    /// <summary>The number the marks are saved under; unusual enough not to clash with a person's own.</summary>
    public const int Preset = 4277;

    public const string VolumeCaches = @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches";

    /// <summary>Leftovers only. The list is fixed here; nothing from outside ever adds to it.</summary>
    public static readonly IReadOnlyList<string> Categories =
    [
        "Update Cleanup", "Delivery Optimization Files", "Windows Error Reporting Files", "Temporary Setup Files",
        "Setup Log Files", "Windows Upgrade Log Files", "Upgrade Discarded Files", "Old ChkDsk Files",
        "System error minidump files", "System error memory dump files", "Temporary Files", "Thumbnail Cache",
        "Downloaded Program Files", "D3D Shader Cache", "Active Setup Temp Folders", "Temporary Sync Files",
        "Feedback Hub Archive log files", "Diagnostic Data Viewer database files"
    ];

    /// <summary>Never marked, whatever happens: they hold the person's files or a way back.</summary>
    public static readonly IReadOnlyList<string> NeverIncluded =
    [
        "DownloadsFolder", "Recycle Bin", "Previous Installations", "User file versions",
        "Windows ESD installation files", "Device Driver Packages", "Language Pack", "Windows Defender", "Windows Reset Log Files"
    ];

    /// <summary>
    /// The one command run behind the administrator prompt (cmd.exe /c ...): mark, clean, unmark.
    /// The unmarking runs whether or not the cleaning succeeded.
    /// </summary>
    public static string Command()
    {
        var flag = $"StateFlags{Preset:0000}";
        var mark = Categories.Select(c => $"reg add \"{VolumeCaches}\\{c}\" /v {flag} /t REG_DWORD /d 2 /f >nul 2>&1");
        var unmark = Categories.Select(c => $"reg delete \"{VolumeCaches}\\{c}\" /v {flag} /f >nul 2>&1");
        return "/c " + string.Join(" & ", mark) + $" & cleanmgr.exe /sagerun:{Preset} & " + string.Join(" & ", unmark);
    }
}
