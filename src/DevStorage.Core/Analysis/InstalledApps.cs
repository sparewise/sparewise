using System.Runtime.Versioning;
using Microsoft.Win32;

namespace DevStorage.Core.Analysis;

/// <summary>One installed program, as Windows' own "Installed apps" list knows it.</summary>
public sealed record InstalledApp(
    string Name,
    string? Publisher,
    string? Version,
    long SizeBytes,
    bool SizeMeasured,
    DateTime? InstalledOn,
    DateTime? LastUsedUtc,
    string? InstallLocation,
    string? UninstallCommand,
    bool ForCurrentUserOnly);

/// <summary>What one registry uninstall entry holds; separate so the filtering is testable.</summary>
public sealed record UninstallEntry(
    string? DisplayName,
    string? Publisher,
    string? DisplayVersion,
    int? EstimatedSizeKb,
    string? InstallDate,
    string? InstallLocation,
    string? UninstallString,
    string? QuietUninstallString,
    bool SystemComponent,
    string? ParentKeyName,
    string? ReleaseType,
    bool CurrentUser);

/// <summary>
/// Installed programs with their size and when they were last used, largest
/// first, like CleanMyMac's or Revo's uninstaller lists. Read only.
///
/// Sources are the same registry keys Windows' own Installed apps list reads.
/// Size: the folder the program is installed in when Windows records one
/// (measured, so it is true), otherwise the size the installer declared.
/// Last used: the newest last-access time of a program file in that folder,
/// read from folder listings only, so reading it changes nothing. Microsoft
/// Store apps are not in these keys; Windows' Settings lists those.
/// </summary>
public static class InstalledApps
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string UninstallKey32 = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    [SupportedOSPlatform("windows")]
    public static IReadOnlyList<UninstallEntry> ReadRegistry()
    {
        var entries = new List<UninstallEntry>();
        Read(Registry.LocalMachine, UninstallKey, false);
        Read(Registry.LocalMachine, UninstallKey32, false);
        Read(Registry.CurrentUser, UninstallKey, true);
        return entries;

        void Read(RegistryKey hive, string path, bool currentUser)
        {
            try
            {
                using var key = hive.OpenSubKey(path);
                if (key is null) return;
                foreach (var name in key.GetSubKeyNames())
                {
                    try
                    {
                        using var app = key.OpenSubKey(name);
                        if (app is null) continue;
                        entries.Add(new UninstallEntry(
                            app.GetValue("DisplayName") as string,
                            app.GetValue("Publisher") as string,
                            app.GetValue("DisplayVersion") as string,
                            app.GetValue("EstimatedSize") is int kb ? kb : null,
                            app.GetValue("InstallDate") as string,
                            app.GetValue("InstallLocation") as string,
                            app.GetValue("UninstallString") as string,
                            app.GetValue("QuietUninstallString") as string,
                            app.GetValue("SystemComponent") is int sc && sc == 1,
                            app.GetValue("ParentKeyName") as string,
                            app.GetValue("ReleaseType") as string,
                            currentUser));
                    }
                    catch (System.Security.SecurityException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Everything on this machine, largest first. Empty off Windows.</summary>
    public static Task<IReadOnlyList<InstalledApp>> ListAsync(CancellationToken ct = default) =>
        Task.Run(() => OperatingSystem.IsWindows() ? FromEntries(ReadRegistry(), measureFolders: true, ct, UserAssistLaunches.Read()) : [], ct);

    /// <summary>
    /// Keeps what Windows' Installed apps list shows: named, not a hidden system
    /// component, not an update or a part of another program. The same program
    /// registered twice (32- and 64-bit keys) appears once.
    /// </summary>
    /// <param name="launches">When the person last started each program (<see cref="UserAssistLaunches"/>): the best
    /// answer to "last used". Without one, the newest last-access date of the app's own programs, helpers left out.</param>
    public static IReadOnlyList<InstalledApp> FromEntries(
        IEnumerable<UninstallEntry> entries, bool measureFolders, CancellationToken ct = default,
        IReadOnlyDictionary<string, DateTime>? launches = null)
    {
        var apps = new Dictionary<string, InstalledApp>(StringComparer.OrdinalIgnoreCase);

        // A folder is measured for one app only. Programs that share a folder (parts of
        // one suite), or whose folder holds another app's folder, would otherwise each
        // be given the same bytes and the total would count them twice. Those fall back
        // to the size their installer declared.
        var list = entries.ToList();
        var allLocations = list.Select(e => CleanLocation(e.InstallLocation)).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();   // already without a trailing slash
        var measuredFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fromFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // last use read from file dates

        foreach (var e in list)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(e.DisplayName)) continue;
            if (e.SystemComponent || !string.IsNullOrEmpty(e.ParentKeyName)) continue;
            if (e.ReleaseType is "Update" or "Hotfix" or "Security Update") continue;
            if (string.IsNullOrWhiteSpace(e.UninstallString)) continue;

            var name = e.DisplayName.Trim();
            var location = CleanLocation(e.InstallLocation);
            long size = (e.EstimatedSizeKb ?? 0) * 1024L;
            var measured = false;
            DateTime? lastUsed = null;

            if (measureFolders && location is not null && IsOwnFolder(location)
                && !allLocations.Any(other => other.StartsWith(location + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                && measuredFolders.Add(location))
            {
                var (bytes, newestExeAccess) = Measure(location, ct);
                if (bytes > 0)
                {
                    size = bytes;
                    measured = true;
                }
                lastUsed = newestExeAccess;
            }
            // Started by the person beats a file date that an updater or a scan can move.
            // Many installers record no folder; their uninstaller usually sits in the app's own folder.
            var launchFolder = location ?? UninstallerFolder(e.UninstallString);
            var fromLaunch = false;
            if (launches is not null && launchFolder is not null && UserAssistLaunches.NewestIn(launches, launchFolder) is { } started)
            {
                lastUsed = started;
                fromLaunch = true;
            }

            var app = new InstalledApp(name, e.Publisher?.Trim(), e.DisplayVersion?.Trim(), size, measured,
                ParseInstallDate(e.InstallDate), lastUsed, location, e.UninstallString!.Trim(), e.CurrentUser);

            var key = name + "|" + (e.DisplayVersion ?? "");
            if (!apps.TryGetValue(key, out var existing)
                || (app.SizeMeasured && !existing.SizeMeasured)
                || (app.SizeMeasured == existing.SizeMeasured && app.SizeBytes > existing.SizeBytes))
            {
                apps[key] = app;
                if (lastUsed is not null && !fromLaunch) fromFiles.Add(key); else fromFiles.Remove(key);
            }
        }

        DropScanBursts(apps, fromFiles);
        return apps.Values.OrderByDescending(a => a.SizeBytes).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static readonly TimeSpan BurstWindow = TimeSpan.FromSeconds(10);
    internal const int BurstSize = 3;

    /// <summary>
    /// Three or more apps whose program files were all read within the same few seconds were read by
    /// something going through the disk (a virus scan, the search indexer, a backup), not used by the
    /// person. Those dates say nothing, so those apps show no last use instead of a wrong "today".
    /// </summary>
    internal static void DropScanBursts(Dictionary<string, InstalledApp> apps, HashSet<string> fromFiles)
    {
        var dated = fromFiles.Where(apps.ContainsKey).Select(k => (Key: k, When: apps[k].LastUsedUtc!.Value))
            .OrderBy(x => x.When).ToList();
        var drop = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < dated.Count; i++)
        {
            var j = i;
            while (j + 1 < dated.Count && dated[j + 1].When - dated[i].When <= BurstWindow) j++;
            if (j - i + 1 >= BurstSize)
                for (var k = i; k <= j; k++) drop.Add(dated[k].Key);
        }
        foreach (var key in drop) apps[key] = apps[key] with { LastUsedUtc = null };
    }

    /// <summary>yyyyMMdd, as installers write it; anything else is ignored.</summary>
    public static DateTime? ParseInstallDate(string? value) =>
        DateTime.TryParseExact(value?.Trim(), "yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var d) ? d : null;

    /// <summary>The folder of an uninstall program, when that is one app's own folder (not MsiExec, not Program Files).</summary>
    internal static string? UninstallerFolder(string? uninstallString)
    {
        if (SplitCommand(uninstallString) is not { } split || split.Program.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase))
            return null;
        if (!Path.IsPathFullyQualified(split.Program)) return null;
        var folder = CleanLocation(Path.GetDirectoryName(split.Program));
        return folder is not null && IsOwnFolder(folder) ? folder : null;
    }

    private static string? CleanLocation(string? location)
    {
        var l = location?.Trim().Trim('"').TrimEnd('\\', '/');
        return string.IsNullOrEmpty(l) || !Path.IsPathFullyQualified(l) ? null : l;
    }

    /// <summary>
    /// A drive root, Windows, Program Files itself or the user folder is not one
    /// program's own folder; measuring it would give the program a wrong size.
    /// </summary>
    public static bool IsOwnFolder(string location)
    {
        var full = Path.GetFullPath(location).TrimEnd('\\', '/');
        if (Path.GetPathRoot(full)?.TrimEnd('\\', '/') == full) return false;

        string[] shared =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs")
        ];
        return !shared.Any(s => !string.IsNullOrEmpty(s) && string.Equals(s.TrimEnd('\\', '/'), full, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly string[] HelperWords =
        ["update", "updater", "upd64", "upd32", "crash", "report", "service", "helper", "elevat", "setup", "unins", "install", "notif", "telemetry", "launcherhelper"];

    /// <summary>A program an app runs in the background, by its file name (GoogleUpdate.exe, crashpad_handler.exe).</summary>
    internal static bool IsHelper(string fileName) =>
        HelperWords.Any(w => fileName.Contains(w, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Programs Windows runs as services or starts at every sign-in (drivers' control panels, vendor
    /// tray programs): they run every day whether or not the person uses the app.
    /// </summary>
    private static readonly Lazy<HashSet<string>> ServiceImages = new(() =>
    {
        var images = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!OperatingSystem.IsWindows()) return images;
        try
        {
            foreach (var entry in StartupApps.ReadRunEntries().Concat(StartupApps.FromTasks(StartupTasks.Default)))
            {
                if (entry.State == StartupState.Off) continue;
                var command = entry.Command.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                    ? ShortcutTarget.Read(entry.Command) : entry.Command;
                if (ServiceProgram(command) is { } program) images.Add(program);
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        try
        {
            using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services");
            if (services is null) return images;
            foreach (var name in services.GetSubKeyNames())
            {
                try
                {
                    using var s = services.OpenSubKey(name);
                    if (ServiceProgram(s?.GetValue("ImagePath") as string) is { } program) images.Add(program);
                }
                catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { }
        return images;
    });

    /// <summary>The program of a service's ImagePath ("C:\x\svc.exe" -k, %SystemRoot%\...), or null.</summary>
    internal static string? ServiceProgram(string? imagePath)
    {
        var expanded = Environment.ExpandEnvironmentVariables(imagePath ?? "");
        if (SplitCommand(expanded) is not { } split || !Path.IsPathFullyQualified(split.Program)) return null;
        try { return Path.GetFullPath(split.Program); } catch (Exception ex) when (ex is ArgumentException or NotSupportedException) { return null; }
    }

    private static (long Bytes, DateTime? NewestExeAccess) Measure(string folder, CancellationToken ct)
    {
        if (!Directory.Exists(folder)) return (0, null);
        var tree = Scanning.FolderTreeBuilder.Build(folder, null, ct);

        DateTime? newest = null;
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 3,
                AttributesToSkip = FileAttributes.ReparsePoint };
            foreach (var exe in new DirectoryInfo(folder).EnumerateFiles("*.exe", options))
            {
                // Updaters, crash reporters and services run by themselves: their dates are not the person's use.
                if (IsHelper(exe.Name) || ServiceImages.Value.Contains(exe.FullName)) continue;
                // From the folder listing; the file is not opened.
                var t = exe.LastAccessTimeUtc;
                if (newest is null || t > newest) newest = t;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }

        return (tree.Root.Bytes, newest);
    }

    /// <summary>
    /// Splits an uninstall command into program and arguments, as Windows would
    /// run it: a quoted program path, MsiExec with its switches, or an unquoted
    /// path that ends at ".exe". Null when it cannot be understood; the caller
    /// then sends the person to Windows' Settings instead.
    /// </summary>
    public static (string Program, string Arguments)? SplitCommand(string? command)
    {
        var c = command?.Trim();
        if (string.IsNullOrEmpty(c)) return null;

        if (c[0] == '"')
        {
            var end = c.IndexOf('"', 1);
            if (end <= 1) return null;
            return (c[1..end], c[(end + 1)..].Trim());
        }

        if (c.StartsWith("msiexec", StringComparison.OrdinalIgnoreCase))
        {
            var space = c.IndexOf(' ');
            return space < 0 ? ("msiexec.exe", "") : ("msiexec.exe", c[(space + 1)..].Trim());
        }

        var exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe < 0) return null;
        return (c[..(exe + 4)], c[(exe + 4)..].Trim());
    }
}
