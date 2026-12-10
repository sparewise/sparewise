namespace DevStorage.Core.Analysis;

/// <summary>An app seen installed earlier, by the names its folders would carry.</summary>
public sealed record SeenApp(string Name, string? Publisher);

/// <summary>A folder left behind by an app that has since been uninstalled.</summary>
public sealed record Leftover(string AppName, string Path, long Bytes);

/// <summary>
/// Folders uninstallers leave behind, like Revo or IObit Uninstaller find, but
/// held to a stricter rule because a wrong guess would point at someone's data:
///   * only apps this tool itself saw installed before and that are now gone;
///   * only folders named exactly after the app, or publisher\app, directly in
///     AppData (Local, Roaming) or ProgramData;
///   * never a name another installed app still uses;
///   * never removed on its own: the person looks, and may move one to the Recycle Bin after a confirmation.
/// Sizes come from folder listings; no file is opened.
/// </summary>
public static class AppLeftovers
{
    /// <summary>Apps in the earlier list that are not in the current one.</summary>
    public static IReadOnlyList<SeenApp> Removed(IEnumerable<SeenApp> before, IEnumerable<SeenApp> now)
    {
        var current = now.Select(a => a.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return before.Where(a => !current.Contains(a.Name))
            .DistinctBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static IReadOnlyList<Leftover> Find(
        IEnumerable<SeenApp> removed, IEnumerable<SeenApp> stillInstalled, IEnumerable<string> roots, CancellationToken ct = default)
    {
        // A name an installed app still uses is never a leftover, including inside a longer name: an
        // update that renames "Zoom" to "Zoom Workplace" keeps using the Zoom folder.
        var installedNames = stillInstalled.SelectMany(a => new[] { a.Name, a.Publisher }).OfType<string>().ToList();
        bool InUse(string name) => installedNames.Any(n => ContainsWord(n, name));

        var found = new List<Leftover>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var app in removed)
        foreach (var root in roots.Where(Directory.Exists))
        {
            ct.ThrowIfCancellationRequested();
            var candidates = new List<string>();
            if (IsSafeName(app.Name) && !InUse(app.Name)) candidates.Add(Path.Combine(root, app.Name));
            if (app.Publisher is { } p && IsSafeName(p) && IsSafeName(app.Name) && !InUse(app.Name)) candidates.Add(Path.Combine(root, p, app.Name));

            foreach (var folder in candidates)
            {
                if (!Directory.Exists(folder) || !seen.Add(folder)) continue;
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) continue;
                if (RecentlyWritten(folder, DateTime.UtcNow)) continue;
                var bytes = Scanning.FolderTreeBuilder.Build(folder, null, ct).Root.Bytes;
                found.Add(new Leftover(app.Name, folder, bytes));
            }
        }

        return found.OrderByDescending(f => f.Bytes).ToList();
    }

    /// <summary>Something wrote here this recently means a program still uses it, whatever its name.</summary>
    public static readonly TimeSpan RecentUse = TimeSpan.FromDays(30);

    /// <summary>True when any file in the folder was written within <see cref="RecentUse"/> (listings only, no file opened).</summary>
    public static bool RecentlyWritten(string folder, DateTime nowUtc)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*", new EnumerationOptions
                    { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                .Any(f => nowUtc - f.LastWriteTimeUtc < RecentUse);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }
    }

    /// <summary>"Zoom Workplace" contains the word "Zoom"; "Zoomify" does not.</summary>
    internal static bool ContainsWord(string text, string word)
    {
        var i = 0;
        while ((i = text.IndexOf(word, i, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var before = i == 0 || !char.IsLetterOrDigit(text[i - 1]);
            var after = i + word.Length == text.Length || !char.IsLetterOrDigit(text[i + word.Length]);
            if (before && after) return true;
            i++;
        }
        return false;
    }

    /// <summary>
    /// A name usable as one folder name, and specific enough: short generic words
    /// ("Microsoft", "Google", "Temp") are shared by many apps and never matched alone.
    /// </summary>
    public static bool IsSafeName(string name)
    {
        var n = name.Trim();
        if (n.Length < 3 || n.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || n is "." or "..") return false;
        string[] shared = ["Microsoft", "Windows", "Google", "Apple", "Adobe", "Intel", "NVIDIA", "AMD", "Temp", "Programs",
                           "Packages", "Common Files", "Mozilla", "Oracle", "Package Cache", "Local", "Roaming", "Default"];
        return !shared.Contains(n, StringComparer.OrdinalIgnoreCase);
    }
}
