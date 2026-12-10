using System.Runtime.Versioning;
using Microsoft.Win32;

namespace DevStorage.Core.Analysis;

public enum StartupState { On, Off, Unknown }

/// <summary>A program Windows starts at sign-in.</summary>
public sealed record StartupApp(string Name, string Command, string Source, bool ForAllUsers, StartupState State)
{
    /// <summary>Which StartupApproved list holds its on/off record: Run, Run32 or StartupFolder.</summary>
    public string? ApprovedList { get; init; }

    /// <summary>The name of its record in that list (the Run value name, or the file name).</summary>
    public string? ApprovedName { get; init; }

    /// <summary>For a scheduled task: its path in Task Scheduler.</summary>
    public string? TaskPath { get; init; }

    /// <summary>Only your own entries can be switched here; all-users ones need an administrator.
    /// A scheduled task gets a switch too; one that belongs to the system says so when tried.</summary>
    public bool CanSwitch => TaskPath is not null
        || (!ForAllUsers && ApprovedList is not null && ApprovedName is not null && State != StartupState.Unknown);

    /// <summary>
    /// True when the command names a program by its full path and that file is gone, as happens
    /// when an app is uninstalled but its sign-in entry stays: Windows tries to start it every
    /// time. A command without a full path (found on PATH) is never called missing.
    /// </summary>
    public bool ProgramMissing(Func<string, bool>? exists = null)
    {
        if (InstalledApps.SplitCommand(Environment.ExpandEnvironmentVariables(Command)) is not { } split) return false;
        var program = split.Program.Trim();
        return Path.IsPathFullyQualified(program) && !(exists ?? File.Exists)(program);
    }
}

/// <summary>Writes one on/off record under the current user's StartupApproved key. Replaceable for tests.</summary>
public interface IStartupSwitch
{
    void Write(string list, string name, byte[] record);
}

/// <summary>
/// What starts when you sign in, like Task Manager's Startup tab, CCleaner or PC
/// Manager show. Read only: turning one off belongs to Windows' own Startup apps
/// page, which also records the choice where Windows expects it.
///
/// Sources: the Run keys (this user, all users, 32-bit) and the Startup folders.
/// On or off comes from Windows' StartupApproved record: first byte 2 is on, 3
/// (or 6 and 7 for some sources) is off; anything else is reported as unknown
/// rather than guessed. No record means on.
/// </summary>
public static class StartupApps
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunKey32 = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    /// <summary>Windows' on/off record for one entry.</summary>
    public static StartupState StateFrom(byte[]? approved) => approved switch
    {
        null or { Length: 0 } => StartupState.On,
        [2, ..] => StartupState.On,
        [3, ..] or [6, ..] or [7, ..] => StartupState.Off,
        _ => StartupState.Unknown
    };

    /// <summary>
    /// The record Windows' own Startup apps page and Task Manager write: 12 bytes, the first 2 for
    /// on, or 3 for off with the time it was turned off in bytes 4 to 11.
    /// </summary>
    public static byte[] RecordFor(bool on, DateTime nowUtc)
    {
        var record = new byte[12];
        record[0] = on ? (byte)2 : (byte)3;
        if (!on) BitConverter.GetBytes(nowUtc.ToFileTimeUtc()).CopyTo(record, 4);
        return record;
    }

    /// <summary>
    /// Turns one of your own startup programs on or off, exactly as Task Manager does: nothing is
    /// deleted, the program stays where it is, and switching it back undoes it. Returns false for
    /// entries this cannot switch (all users, or a state it cannot read).
    /// </summary>
    public static bool Switch(StartupApp app, bool on, IStartupSwitch? writer = null, DateTime? nowUtc = null, ITaskScheduler? tasks = null)
    {
        if (!app.CanSwitch) return false;
        if (app.TaskPath is { } path) return (tasks ?? StartupTasks.Default).SetEnabled(path, on);
        try
        {
            (writer ?? new RegistryStartupSwitch()).Write(app.ApprovedList!, app.ApprovedName!, RecordFor(on, nowUtc ?? DateTime.UtcNow));
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    private sealed class RegistryStartupSwitch : IStartupSwitch
    {
        public void Write(string list, string name, byte[] record)
        {
            if (!OperatingSystem.IsWindows()) return;
            if (list is not ("Run" or "Run32" or "StartupFolder")) throw new IOException("Unknown startup list");
            using var key = Registry.CurrentUser.CreateSubKey(Approved + list, writable: true);
            key.SetValue(name, record, RegistryValueKind.Binary);
        }
    }

    public static Task<IReadOnlyList<StartupApp>> ReadAsync(CancellationToken ct = default) =>
        Task.Run<IReadOnlyList<StartupApp>>(() => OperatingSystem.IsWindows() ? [.. Read(), .. FromTasks(StartupTasks.Default)] : [], ct);

    /// <summary>Scheduled tasks that start at sign-in or with Windows, as startup entries.</summary>
    public static IReadOnlyList<StartupApp> FromTasks(ITaskScheduler tasks) =>
        tasks.ListStartupTasks().Select(t => new StartupApp(t.Name, t.Command, t.AtBoot ? "Scheduled task (when Windows starts)" : "Scheduled task", false,
            t.Enabled ? StartupState.On : StartupState.Off) { TaskPath = t.Path }).ToList();

    /// <summary>The Run keys and Startup folders only (no scheduled tasks), read now.</summary>
    [SupportedOSPlatform("windows")]
    public static IReadOnlyList<StartupApp> ReadRunEntries() => Read();

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<StartupApp> Read()
    {
        var apps = new List<StartupApp>();
        FromRun(Registry.CurrentUser, RunKey, "Run", false, apps);
        FromRun(Registry.LocalMachine, RunKey, "Run", true, apps);
        FromRun(Registry.LocalMachine, RunKey32, "Run32", true, apps);
        FromFolder(Environment.GetFolderPath(Environment.SpecialFolder.Startup), Registry.CurrentUser, false, apps);
        FromFolder(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Registry.LocalMachine, true, apps);
        return apps.OrderBy(a => a.State).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// The name a person recognises. Some installers name their sign-in entry with an id
    /// (com.todesktop.25020447d4kq915 is Perplexity); then the program's own file name is shown.
    /// The on/off record still uses the real entry name.
    /// </summary>
    public static string DisplayName(string entryName, string command)
    {
        var looksLikeId = entryName.Contains('.') && !entryName.Contains(' ') &&
                          System.Text.RegularExpressions.Regex.IsMatch(entryName, @"^[A-Za-z][A-Za-z0-9_-]*(\.[A-Za-z0-9_-]+){2,}$");
        if (!looksLikeId || InstalledApps.SplitCommand(Environment.ExpandEnvironmentVariables(command)) is not { } split) return entryName;
        var file = Path.GetFileNameWithoutExtension(split.Program.Trim());
        return file.Length > 0 ? file : entryName;
    }

    [SupportedOSPlatform("windows")]
    private static void FromRun(RegistryKey hive, string path, string approvedName, bool allUsers, List<StartupApp> apps)
    {
        try
        {
            using var key = hive.OpenSubKey(path);
            if (key is null) return;
            using var approved = hive.OpenSubKey(Approved + approvedName);
            foreach (var name in key.GetValueNames().Where(n => n.Length > 0))
            {
                var command = key.GetValue(name)?.ToString() ?? "";
                apps.Add(new StartupApp(DisplayName(name, command), command, allUsers ? "Run (all users)" : "Run", allUsers,
                    StateFrom(approved?.GetValue(name) as byte[])) { ApprovedList = approvedName, ApprovedName = name });
            }
        }
        catch (System.Security.SecurityException) { }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
    }

    [SupportedOSPlatform("windows")]
    private static void FromFolder(string folder, RegistryKey hive, bool allUsers, List<StartupApp> apps)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        try
        {
            using var approved = hive.OpenSubKey(Approved + "StartupFolder");
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles().Where(f => !f.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)))
                apps.Add(new StartupApp(Path.GetFileNameWithoutExtension(file.Name), file.FullName,
                    allUsers ? "Startup folder (all users)" : "Startup folder", allUsers,
                    StateFrom(approved?.GetValue(file.Name) as byte[])) { ApprovedList = "StartupFolder", ApprovedName = file.Name });
        }
        catch (System.Security.SecurityException) { }
        catch (UnauthorizedAccessException) { }
        catch (IOException) { }
    }
}
