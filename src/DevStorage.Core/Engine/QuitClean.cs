using DevStorage.Core.Cleanup;
using DevStorage.Core.Locations;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Engine;

/// <summary>
/// "Clear an editor's caches when it closes": off unless the person turns it on in Settings. When VS Code, Cursor,
/// Windsurf or Antigravity closes, the caches it makes that rebuild by themselves (and pass the same safety rules
/// as everywhere else) are set aside in the undo window, never the Recycle Bin, so everything done without the
/// person can be put back. At most once a day per editor, and only when it adds up to something worth it.
/// </summary>
public static class QuitClean
{
    public const long MinimumBytes = 50L * 1024 * 1024;

    // Process name → the prefix of that editor's location ids.
    public static readonly IReadOnlyDictionary<string, string> Editors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["Code"] = "vscode-", ["Cursor"] = "cursor-", ["Windsurf"] = "windsurf-", ["Antigravity"] = "antigravity-",
    };

    public static string SettingPath => Path.Combine(AppPaths.DataDirectory, "quit-clean.json");

    public static bool IsOn(string? path = null)
    {
        try
        {
            var file = path ?? SettingPath;
            return File.Exists(file) && OwnDataFile.ReadText(file).Contains("\"enabled\":true", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static void Set(bool on, string? path = null)
    {
        var file = path ?? SettingPath;
        OwnDataFile.WriteAtomic(file, on ? "{\"enabled\":true}" : "{\"enabled\":false}");
    }

    /// <summary>The editors running before and not now.</summary>
    public static IReadOnlyList<string> Closed(IReadOnlySet<string> before, IReadOnlySet<string> now) =>
        before.Where(e => !now.Contains(e)).ToList();

    /// <summary>The editors running now, by process name.</summary>
    public static HashSet<string> Running(Func<string, bool>? isRunning = null)
    {
        isRunning ??= RunningApps.IsRunning;
        return Editors.Keys.Where(isRunning).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>The steps for one closed editor: its caches that rebuild by themselves and pass the safety rules, set aside.</summary>
    public static IReadOnlyList<PlanStep> Steps(string editor, IReadOnlyList<ArtifactLocation> locations, IPathResolver resolver, IDirectorySizer sizer)
    {
        if (!Editors.TryGetValue(editor, out var prefix)) return [];
        var steps = new List<PlanStep>();
        foreach (var l in locations.Where(l => l.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && l.RegeneratesAutomatically))
        {
            if (resolver.Resolve(l.PathTemplate) is not { } path || !Directory.Exists(path)) continue;
            if (!CleanupSafety.Evaluate(l, path).CanDelete) continue;
            var bytes = sizer.MeasureAsync(path).GetAwaiter().GetResult().SizeBytes;
            if (bytes <= 0) continue;
            steps.Add(new PlanStep { ItemId = l.Id, Name = l.DisplayName, Path = path, Bytes = bytes, Action = ActionKind.Hold, Reason = $"{editor} closed; this cache rebuilds by itself" });
        }
        return steps.Sum(s => s.Bytes) >= MinimumBytes ? steps : [];
    }

    /// <summary>The verdict the executor checks again for each step: the location must be exactly where it is, and safe.</summary>
    public static Func<string, string, CleanupVerdict> Verdict(IReadOnlyList<ArtifactLocation> locations, IPathResolver resolver)
    {
        var byId = locations.GroupBy(l => l.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        return (id, path) =>
            !byId.TryGetValue(id, out var l) ? new CleanupVerdict { Eligibility = CleanupEligibility.Refused, Reason = "Unknown location." }
            : resolver.Resolve(l.PathTemplate) is not { } real || !string.Equals(Path.GetFullPath(real).TrimEnd('\\'), Path.GetFullPath(path).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)
                ? new CleanupVerdict { Eligibility = CleanupEligibility.Refused, Reason = $"The path is not where {l.DisplayName} is." }
                : CleanupSafety.Evaluate(l, path);
    }
}
