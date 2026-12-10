using System.Text.Json;
using System.Text.RegularExpressions;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

/// <summary>One extension folder an editor no longer uses: an older version, or an install that never finished.</summary>
public sealed record ExtensionLeftover(string Editor, string Name, string Path, long Bytes, bool Unfinished);

/// <summary>
/// VS Code and the editors built on it (Insiders, Cursor, Windsurf, Antigravity) keep every installed extension in one folder and
/// list the ones in use in extensions.json, one list per profile. After an update the old version's folder often
/// stays, and a failed install leaves a hidden temporary folder. A folder is a leftover only when no profile's list
/// names it and it has not changed for two days; if any list cannot be read, nothing is claimed for that editor.
/// </summary>
public static class EditorExtensionLeftovers
{
    public static readonly TimeSpan MinimumAge = TimeSpan.FromDays(2);

    public sealed record Editor(string Name, string ExtensionsFolder, string UserFolder);

    public static IReadOnlyList<Editor> DefaultEditors()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return
        [
            new("VS Code", Path.Combine(home, ".vscode", "extensions"), Path.Combine(roaming, "Code", "User")),
            new("VS Code Insiders", Path.Combine(home, ".vscode-insiders", "extensions"), Path.Combine(roaming, "Code - Insiders", "User")),
            new("Cursor", Path.Combine(home, ".cursor", "extensions"), Path.Combine(roaming, "Cursor", "User")),
            new("Windsurf", Path.Combine(home, ".windsurf", "extensions"), Path.Combine(roaming, "Windsurf", "User")),
            new("Antigravity", Path.Combine(home, ".antigravity", "extensions"), Path.Combine(roaming, "Antigravity", "User")),
        ];
    }

    /// <param name="jetBrainsFolder">JetBrains' local folder: the real one when no editors are given, none otherwise (tests).</param>
    public static IReadOnlyList<ExtensionLeftover> Find(IReadOnlyList<Editor>? editors = null, IDirectorySizer? sizer = null, DateTime? nowUtc = null,
        string? jetBrainsFolder = null)
    {
        sizer ??= new DirectorySizer(wholeClusters: true);
        var now = nowUtc ?? DateTime.UtcNow;
        var found = new List<ExtensionLeftover>();
        foreach (var editor in editors ?? DefaultEditors())
            foreach (var dir in Candidates(editor, now))
            {
                var size = sizer.MeasureAsync(dir).GetAwaiter().GetResult();
                var name = System.IO.Path.GetFileName(dir);
                found.Add(new ExtensionLeftover(editor.Name, name, dir, size.SizeBytes, name.StartsWith('.')));
            }
        var jetBrains = jetBrainsFolder ?? (editors is null ? DefaultJetBrainsFolder : null);
        if (jetBrains is not null)
            foreach (var dir in JetBrainsCandidates(jetBrains, now))
                found.Add(new ExtensionLeftover("JetBrains", System.IO.Path.GetFileName(dir), dir,
                    sizer.MeasureAsync(dir).GetAwaiter().GetResult().SizeBytes, Unfinished: false));
        return found.OrderByDescending(f => f.Bytes).ToList();
    }

    public static string DefaultJetBrainsFolder =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "JetBrains");

    /// <summary>JetBrains IDEs keep caches, indexes and logs per version: IntelliJIdea2024.3, PyCharm2025.1, Rider2024.2...</summary>
    private static readonly Regex JetBrainsVersion = new(@"^([A-Za-z]+)(\d{4})\.(\d+)$", RegexOptions.CultureInvariant);

    /// <summary>A JetBrains version folder untouched this long, with a newer version of the same IDE beside it, is left behind.</summary>
    public static readonly TimeSpan JetBrainsUnusedFor = TimeSpan.FromDays(30);

    /// <summary>
    /// Folders in %LocalAppData%\JetBrains of an IDE version that a newer version of the same IDE has replaced, untouched
    /// for 30 days (the folder, what is directly in it, and its log). JetBrains' own "Delete Leftover IDE Directories"
    /// removes the same folders. Only local caches: settings and plugins in %AppData% are never looked at.
    /// </summary>
    private static List<string> JetBrainsCandidates(string root, DateTime now)
    {
        List<(DirectoryInfo Dir, string Product, int Year, int Minor)> versions;
        try
        {
            if (!Directory.Exists(root)) return [];
            versions = new DirectoryInfo(root).EnumerateDirectories()
                .Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0)
                .Select(d => (Dir: d, Match: JetBrainsVersion.Match(d.Name)))
                .Where(x => x.Match.Success)
                .Select(x => (x.Dir, x.Match.Groups[1].Value, int.Parse(x.Match.Groups[2].Value), int.Parse(x.Match.Groups[3].Value)))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }

        return versions
            .GroupBy(v => v.Product, StringComparer.OrdinalIgnoreCase)
            .SelectMany(g =>
            {
                var newest = g.Max(v => (v.Year, v.Minor));
                return g.Where(v => (v.Year, v.Minor).CompareTo(newest) < 0 && now - LastWrite(v.Dir) >= JetBrainsUnusedFor);
            })
            .Select(v => System.IO.Path.GetFullPath(v.Dir.FullName).TrimEnd('\\', '/'))
            .ToList();
    }

    /// <summary>The latest write to the folder, anything directly in it, or its log folder (a running IDE writes its log).</summary>
    private static DateTime LastWrite(DirectoryInfo dir)
    {
        var latest = dir.LastWriteTimeUtc;
        try
        {
            foreach (var e in dir.EnumerateFileSystemInfos()) if (e.LastWriteTimeUtc > latest) latest = e.LastWriteTimeUtc;
            var log = new DirectoryInfo(System.IO.Path.Combine(dir.FullName, "log"));
            if (log.Exists) foreach (var e in log.EnumerateFileSystemInfos()) if (e.LastWriteTimeUtc > latest) latest = e.LastWriteTimeUtc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return DateTime.MaxValue; }
        return latest;
    }

    /// <summary>Checked again just before removal: still a leftover of one of these editors, or of a JetBrains IDE.</summary>
    public static bool IsLeftover(string path, IReadOnlyList<Editor>? editors = null, DateTime? nowUtc = null, string? jetBrainsFolder = null)
    {
        var full = System.IO.Path.GetFullPath(path).TrimEnd('\\', '/');
        var jetBrains = jetBrainsFolder ?? (editors is null ? DefaultJetBrainsFolder : null);
        if (jetBrains is not null && string.Equals(System.IO.Path.GetDirectoryName(full), System.IO.Path.GetFullPath(jetBrains).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            return JetBrainsCandidates(jetBrains, nowUtc ?? DateTime.UtcNow).Any(c => string.Equals(c, full, StringComparison.OrdinalIgnoreCase));
        var editor = (editors ?? DefaultEditors()).FirstOrDefault(e =>
            string.Equals(System.IO.Path.GetDirectoryName(full), System.IO.Path.GetFullPath(e.ExtensionsFolder).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase));
        return editor is not null && Candidates(editor, nowUtc ?? DateTime.UtcNow)
            .Any(c => string.Equals(c, full, StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<string> Candidates(Editor editor, DateTime now)
    {
        if (!Directory.Exists(editor.ExtensionsFolder)) return [];
        if (InUse(editor) is not { } used) return [];
        List<DirectoryInfo> dirs;
        try { dirs = new DirectoryInfo(editor.ExtensionsFolder).EnumerateDirectories().ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
        return dirs
            .Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0)
            .Where(d => !used.Contains(d.Name))
            .Where(d => now - d.LastWriteTimeUtc >= MinimumAge)
            .Select(d => System.IO.Path.GetFullPath(d.FullName).TrimEnd('\\', '/'))
            .ToList();
    }

    /// <summary>Folder names every profile lists, or null when a list is missing or cannot be read.</summary>
    private static HashSet<string>? InUse(Editor editor)
    {
        var lists = new List<string> { System.IO.Path.Combine(editor.ExtensionsFolder, "extensions.json") };
        var profiles = System.IO.Path.Combine(editor.UserFolder, "profiles");
        try
        {
            if (Directory.Exists(profiles))
                lists.AddRange(Directory.EnumerateDirectories(profiles)
                    .Select(p => System.IO.Path.Combine(p, "extensions.json")).Where(File.Exists));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var list in lists)
        {
            try
            {
                if (!File.Exists(list)) return null;
                using var stream = AccessTimePreservingFile.OpenRead(list);
                using var doc = JsonDocument.Parse(stream);
                if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
                foreach (var e in doc.RootElement.EnumerateArray())
                {
                    if (e.TryGetProperty("relativeLocation", out var rel) && rel.GetString() is { Length: > 0 } r) used.Add(r);
                    else if (e.TryGetProperty("location", out var loc) && loc.TryGetProperty("path", out var p) && p.GetString() is { Length: > 0 } lp)
                        used.Add(System.IO.Path.GetFileName(lp.TrimEnd('/', '\\')));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return null; }
        }
        return used;
    }
}
