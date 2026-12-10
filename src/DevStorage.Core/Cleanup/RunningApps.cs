using System.Diagnostics;

namespace DevStorage.Core.Cleanup;

/// <summary>
/// Which program that uses a cache is running right now, asked before clearing it. A running program keeps some of
/// its cache files open (they then stay where they are) and may write the rest again at once, so the person is told
/// to close it first. Advice only: nothing is blocked and no program is ever closed by Sparewise.
/// </summary>
public static class RunningApps
{
    // Location id prefix → (program shown to the person, process names without .exe).
    private static readonly (string Prefix, string App, string[] Processes)[] Owners =
    [
        ("vscode-", "VS Code", ["Code"]),
        ("cursor-", "Cursor", ["Cursor"]),
        ("windsurf-", "Windsurf", ["Windsurf"]),
        ("antigravity-", "Antigravity", ["Antigravity"]),
        ("chrome-", "Chrome", ["chrome"]),
        ("edge-", "Microsoft Edge", ["msedge"]),
        ("slack-", "Slack", ["slack"]),
        ("discord-", "Discord", ["Discord"]),
        ("spotify-", "Spotify", ["Spotify"]),
        ("teams-", "Teams", ["ms-teams", "Teams"]),
        ("telegram-", "Telegram", ["Telegram"]),
        ("zoom-", "Zoom", ["Zoom"]),
        ("claude-desktop-", "Claude", ["claude"]),
        ("unity-", "Unity", ["Unity", "Unity Hub"]),
        ("steam-", "Steam", ["steam"]),
    ];

    /// <summary>Replaceable for tests: whether a process with this name (no .exe) is running.</summary>
    public static Func<string, bool> IsRunning { get; set; } = name =>
    {
        var found = Process.GetProcessesByName(name);
        try { return found.Length > 0; }
        finally { foreach (var p in found) p.Dispose(); }
    };

    // Build tools hold a lock file open while they work; a process name alone (java) would not say which tool it is.
    private static readonly (string Id, string Tool, string[] LockFile)[] Locks =
    [
        ("gradle-cache", "Gradle", [".gradle", "caches", "journal-1", "journal-1.lock"]),
        ("gradle-cache", "Gradle", [".gradle", "caches", "modules-2", "modules-2.lock"]),
        ("cargo-registry", "Cargo", [".cargo", ".package-cache"]),
    ];

    /// <summary>Replaceable for tests: the programs Windows says hold these files open (Restart Manager).</summary>
    public static Func<IEnumerable<string>, IReadOnlyList<string>> HoldingFiles { get; set; } = InUseBy.Programs;

    /// <summary>The running programs, among those that own these locations; each named once.</summary>
    public static IReadOnlyList<string> Using(IEnumerable<string> locationIds)
    {
        var ids = locationIds.ToList();
        var apps = new List<string>();
        foreach (var id in ids)
            foreach (var (prefix, app, processes) in Owners)
                if (id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !apps.Contains(app) && processes.Any(IsRunning))
                    apps.Add(app);

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var group in Locks.Where(l => ids.Contains(l.Id, StringComparer.OrdinalIgnoreCase)).GroupBy(l => l.Tool))
        {
            if (apps.Contains(group.Key)) continue;
            var files = group.Select(l => LockPath(home, l.LockFile)).Where(File.Exists).ToList();
            if (files.Count > 0 && HoldingFiles(files).Count > 0) apps.Add(group.Key);
        }
        return apps;
    }

    /// <summary>Gradle keeps its files under GRADLE_USER_HOME when that is set, instead of ~/.gradle.</summary>
    private static string LockPath(string home, string[] parts) =>
        parts[0] == ".gradle" && Environment.GetEnvironmentVariable("GRADLE_USER_HOME") is { Length: > 0 } gradleHome
            ? Path.Combine([gradleHome, .. parts[1..]])
            : Path.Combine([home, .. parts]);
}
