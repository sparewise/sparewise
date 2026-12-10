using System.Text.Json;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.History;

/// <summary>Folder sizes from one drive map, kept so the next map can say what grew.</summary>
public sealed record MapSnapshot(DateTime TakenUtc, string Root, Dictionary<string, long> Folders);

public enum ChangeKind
{
    /// <summary>Recorded both times: the difference is exact.</summary>
    Measured,
    /// <summary>Shallow enough to have been recorded, but was not: it was under the size kept, or did not exist.</summary>
    WasSmall,
    /// <summary>Deeper than what is kept: nothing to compare.</summary>
    NotRecorded
}

/// <summary>How one folder changed since the earlier map.</summary>
public sealed record FolderChange(ChangeKind Kind, long Before, long Now)
{
    public long Delta => Now - Before;
}

/// <summary>
/// The drive map's memory: after each map, the size of every folder of 50 MB or
/// more, five levels deep, is kept in the app's own data folder, and the next
/// map compares against the newest one at least a day old. "Where did my 20 GB
/// go this week?" then has an answer on the map itself.
///
/// Only sizes and folder paths are kept, on this computer; nothing else is
/// read. A folder that was too small to keep last time is reported as such,
/// never as a guessed number.
/// </summary>
public static class MapHistory
{
    public const long MinimumBytes = 50L * 1024 * 1024;
    public const int MaxDepth = 5;
    public const int Keep = 8;

    /// <summary>The newest map at least this old is the one compared with.</summary>
    public static readonly TimeSpan DefaultMinimumAge = TimeSpan.FromHours(20);

    public static MapSnapshot Take(FolderNode root, DateTime nowUtc, long minimumBytes = MinimumBytes)
    {
        var folders = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        void Walk(FolderNode node, int depth)
        {
            if (depth > 0) folders[Key(root, node)] = node.Bytes;
            if (depth == MaxDepth) return;
            foreach (var child in node.Children)
                if (child.Bytes >= minimumBytes) Walk(child, depth + 1);
        }
        Walk(root, 0);
        return new MapSnapshot(nowUtc, root.FullPath, folders);
    }

    /// <summary>The change of a folder in the map just made, against <paramref name="before"/>.</summary>
    public static FolderChange Change(MapSnapshot before, FolderNode root, FolderNode folder)
    {
        var key = Key(root, folder);
        if (before.Folders.TryGetValue(key, out var bytes)) return new(ChangeKind.Measured, bytes, folder.Bytes);

        // Recorded only when its parent was (or it is at the top) and it was shallow enough.
        var depth = key.Count(c => c == Path.DirectorySeparatorChar) + 1;
        var parentKnown = folder.Parent is null || folder.Parent == root || before.Folders.ContainsKey(Key(root, folder.Parent));
        return depth <= MaxDepth && parentKnown
            ? new(ChangeKind.WasSmall, 0, folder.Bytes)
            : new(ChangeKind.NotRecorded, 0, folder.Bytes);
    }

    /// <summary>The newest kept map of this root that is at least <paramref name="minimumAge"/> old.</summary>
    public static MapSnapshot? Baseline(string historyFolder, string root, DateTime nowUtc, TimeSpan? minimumAge = null)
    {
        var age = minimumAge ?? DefaultMinimumAge;
        return Read(historyFolder, root)
            .Where(s => nowUtc - s.TakenUtc >= age)
            .OrderByDescending(s => s.TakenUtc)
            .FirstOrDefault();
    }

    /// <summary>Keeps this map, replacing one taken within the hour, and keeps the newest few.</summary>
    public static void Save(string historyFolder, MapSnapshot snapshot)
    {
        // Two roots can share a file (C:\work\my-app and C:\work\my_app): the other root's maps are kept as they are.
        var all = ReadFile(historyFolder, snapshot.Root);
        var kept = all.Where(s => SameRoot(s, snapshot.Root))
            .Where(s => (snapshot.TakenUtc - s.TakenUtc).Duration() >= TimeSpan.FromHours(1))
            .Append(snapshot)
            .OrderByDescending(s => s.TakenUtc)
            .Take(Keep)
            .Concat(all.Where(s => !SameRoot(s, snapshot.Root)))
            .ToList();
        Directory.CreateDirectory(historyFolder);
        File.WriteAllText(FileFor(historyFolder, snapshot.Root), JsonSerializer.Serialize(kept));
    }

    private static bool SameRoot(MapSnapshot s, string root) => string.Equals(s.Root, root, StringComparison.OrdinalIgnoreCase);

    /// <summary>The kept maps of this root only.</summary>
    private static List<MapSnapshot> Read(string historyFolder, string root) =>
        ReadFile(historyFolder, root).Where(s => SameRoot(s, root)).ToList();

    private static List<MapSnapshot> ReadFile(string historyFolder, string root)
    {
        var file = FileFor(historyFolder, root);
        try
        {
            return File.Exists(file)
                ? (JsonSerializer.Deserialize<List<MapSnapshot>>(OwnDataFile.ReadText(file)) ?? [])
                    .Select(s => s with { Folders = new Dictionary<string, long>(s.Folders, StringComparer.OrdinalIgnoreCase) }).ToList()
                : [];
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return [];   // a damaged history only means nothing to compare with
        }
    }

    private static string Key(FolderNode root, FolderNode node) =>
        Path.GetRelativePath(root.FullPath, node.FullPath);

    private static string FileFor(string historyFolder, string root)
    {
        var safe = new string(root.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : '_').ToArray()).Trim('_');
        return Path.Combine(historyFolder, (safe.Length == 0 ? "root" : safe) + ".json");
    }
}
