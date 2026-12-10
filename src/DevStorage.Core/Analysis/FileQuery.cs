using System.Globalization;
using System.Text.RegularExpressions;

namespace DevStorage.Core.Analysis;

/// <summary>
/// The drive map's search, a small query language like WizTree's or Everything's filters.
/// Terms are separated by spaces; every term must match (AND). Quotes keep spaces in a word.
///
/// <list type="bullet">
/// <item><c>holiday</c> plain words: the file name contains the word (any case).</item>
/// <item><c>&gt;1GB</c>, <c>&lt;10MB</c>, <c>&gt;=500KB</c>: size; units B, KB, MB, GB, TB (1024-based).</item>
/// <item><c>*.iso</c>, <c>report-??.pdf</c>: a name pattern; <c>*</c> any characters, <c>?</c> one.</item>
/// <item><c>ext:iso,zip</c>: any of these extensions.</item>
/// <item><c>type:video|archive</c>: any of these kinds: video, picture (image, photo), music (audio),
/// archive, installer, disk (vhdx, vmdk, iso, img), model, code (build), document, other.</item>
/// <item><c>old:1y</c>: not changed (last write) for at least this long; d, w, mo, y.</item>
/// <item><c>unused:6mo</c>: not used for this long: the later of last write and, only when Windows
/// keeps it, last access.</item>
/// <item><c>in:Downloads</c>: inside a folder of that name (or under that full path).</item>
/// </list>
/// Pure: parsing and matching never touch the disk.
/// </summary>
public sealed record FileQuery
{
    public IReadOnlyList<string> Words { get; init; } = [];
    public IReadOnlyList<Regex> Patterns { get; init; } = [];
    public long? MinBytes { get; init; }
    public long? MaxBytes { get; init; }
    public IReadOnlySet<string> Extensions { get; init; } = new HashSet<string>();
    public IReadOnlySet<FileType> Types { get; init; } = new HashSet<FileType>();
    public TimeSpan? OlderThan { get; init; }
    public TimeSpan? UnusedFor { get; init; }
    public IReadOnlyList<string> InFolders { get; init; } = [];

    public bool IsEmpty => Words.Count == 0 && Patterns.Count == 0 && MinBytes is null && MaxBytes is null && Extensions.Count == 0
                           && Types.Count == 0 && OlderThan is null && UnusedFor is null && InFolders.Count == 0;

    private static readonly Dictionary<string, FileType> TypeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["video"] = FileType.Video, ["videos"] = FileType.Video,
        ["picture"] = FileType.Picture, ["pictures"] = FileType.Picture, ["image"] = FileType.Picture, ["images"] = FileType.Picture, ["photo"] = FileType.Picture, ["photos"] = FileType.Picture,
        ["music"] = FileType.Music, ["audio"] = FileType.Music,
        ["archive"] = FileType.Archive, ["archives"] = FileType.Archive,
        ["installer"] = FileType.Installer, ["installers"] = FileType.Installer,
        ["disk"] = FileType.DiskImage, ["disks"] = FileType.DiskImage,
        ["model"] = FileType.AiModel, ["models"] = FileType.AiModel,
        ["code"] = FileType.CodeBuild, ["build"] = FileType.CodeBuild,
        ["document"] = FileType.Document, ["documents"] = FileType.Document, ["doc"] = FileType.Document, ["docs"] = FileType.Document,
        ["windows"] = FileType.WindowsPrograms, ["programs"] = FileType.WindowsPrograms, ["system"] = FileType.WindowsPrograms,
        ["other"] = FileType.Other
    };

    /// <summary>Reads a query. Throws <see cref="FormatException"/> with a plain message naming the term it could not read.</summary>
    public static FileQuery Parse(string? text)
    {
        var words = new List<string>();
        var patterns = new List<Regex>();
        var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var types = new HashSet<FileType>();
        var folders = new List<string>();
        long? min = null, max = null;
        TimeSpan? older = null, unused = null;

        foreach (var term in Split(text ?? ""))
        {
            if (term.Length == 0) continue;
            if (term[0] is '>' or '<')
            {
                var orEqual = term.Length > 1 && term[1] == '=';
                var number = term[(orEqual ? 2 : 1)..];
                var bytes = ParseSize(number) ?? throw new FormatException($"\"{term}\" is not a size; write it like >1GB or <10MB.");
                if (term[0] == '>') min = orEqual ? bytes : bytes + 1;
                else max = orEqual ? bytes : Math.Max(0, bytes - 1);
                continue;
            }

            var colon = term.IndexOf(':');
            // "C:\..." is a path, not a key; keys are letters only.
            if (colon > 1 && term[..colon].All(char.IsLetter))
            {
                var key = term[..colon].ToLowerInvariant();
                var value = term[(colon + 1)..];
                if (value.Length == 0) throw new FormatException($"\"{term}\" needs a value after the colon.");
                switch (key)
                {
                    case "ext":
                        foreach (var e in value.Split([',', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                            extensions.Add(e.StartsWith('.') ? e : "." + e);
                        break;
                    case "type":
                        foreach (var t in value.Split([',', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                            types.Add(TypeNames.TryGetValue(t, out var kind) ? kind
                                : throw new FormatException($"\"{t}\" is not a kind; use video, picture, music, archive, installer, disk, model, code, document or other."));
                        break;
                    case "old":
                        older = ParseAge(value) ?? throw new FormatException($"\"{term}\" is not an age; write it like old:6mo or old:1y.");
                        break;
                    case "unused":
                        unused = ParseAge(value) ?? throw new FormatException($"\"{term}\" is not an age; write it like unused:6mo or unused:1y.");
                        break;
                    case "in":
                        folders.Add(value.TrimEnd('\\', '/'));
                        break;
                    default:
                        throw new FormatException($"\"{key}:\" is not a filter; use ext:, type:, old:, unused: or in:.");
                }
                continue;
            }

            if (term.Contains('*') || term.Contains('?')) patterns.Add(Glob(term));
            else words.Add(term);
        }

        return new FileQuery
        {
            Words = words, Patterns = patterns, MinBytes = min, MaxBytes = max, Extensions = extensions, Types = types,
            OlderThan = older, UnusedFor = unused, InFolders = folders
        };
    }

    /// <summary>
    /// Whether a file matches. <paramref name="accessTrusted"/> says whether Windows keeps last-access
    /// dates (LastAccessTracking); when it does not, "unused" falls back to the last write alone.
    /// <paramref name="root"/>, when given, limits <c>in:</c> to folders below the searched folder.
    /// </summary>
    public bool Matches(FileFacts file, DateTime nowUtc, bool accessTrusted, string? root = null)
    {
        if (MinBytes is { } min && file.Bytes < min) return false;
        if (MaxBytes is { } max && file.Bytes > max) return false;

        var name = Path.GetFileName(file.Path);
        foreach (var w in Words)
            if (name.IndexOf(w, StringComparison.OrdinalIgnoreCase) < 0) return false;
        foreach (var p in Patterns)
            if (!p.IsMatch(name)) return false;
        if (Extensions.Count > 0 && !Extensions.Contains(Path.GetExtension(name))) return false;
        if (Types.Count > 0 && !Types.Contains(FileTypes.Classify(file.Path, file.Bytes))) return false;

        if (OlderThan is { } older && nowUtc - file.LastWriteUtc < older) return false;
        if (UnusedFor is { } unused)
        {
            var lastUsed = accessTrusted && file.LastAccessUtc > file.LastWriteUtc ? file.LastAccessUtc : file.LastWriteUtc;
            if (nowUtc - lastUsed < unused) return false;
        }

        foreach (var folder in InFolders)
            if (!IsIn(file.Path, folder, root)) return false;
        return true;
    }

    private static bool IsIn(string path, string folder, string? root)
    {
        var dir = Path.GetDirectoryName(path) ?? "";
        if (Path.IsPathRooted(folder))
        {
            var full = folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
            return (dir + Path.DirectorySeparatorChar).StartsWith(full, StringComparison.OrdinalIgnoreCase);
        }
        if (root is not null && dir.StartsWith(root, StringComparison.OrdinalIgnoreCase)) dir = dir[root.Length..];
        var want = folder.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        var have = dir.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i + want.Length <= have.Length; i++)
            if (want.Select((w, j) => string.Equals(w, have[i + j], StringComparison.OrdinalIgnoreCase)).All(x => x)) return true;
        return false;
    }

    private static IEnumerable<string> Split(string text)
    {
        var current = new System.Text.StringBuilder();
        var quoted = false;
        foreach (var c in text)
        {
            if (c == '"') { quoted = !quoted; continue; }
            if (char.IsWhiteSpace(c) && !quoted)
            {
                if (current.Length > 0) { yield return current.ToString(); current.Clear(); }
                continue;
            }
            current.Append(c);
        }
        if (current.Length > 0) yield return current.ToString();
    }

    private static Regex Glob(string pattern) =>
        new("^" + Regex.Escape(pattern).Replace(@"\*", ".*").Replace(@"\?", ".") + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));

    /// <summary>The largest size taken: 1 PB. More is not a size any drive has, and would overflow the comparisons.</summary>
    public const long MaxSize = 1L << 50;

    /// <summary>"1GB", "10 MB", "1.5TB", "500KB", or bytes, up to 1 PB. Binary units, as the rest of the tool reports.</summary>
    public static long? ParseSize(string text)
    {
        text = text.Replace(" ", "").ToUpperInvariant();
        (string Suffix, long Factor)[] units = [("TB", 1L << 40), ("GB", 1L << 30), ("MB", 1L << 20), ("KB", 1L << 10), ("B", 1)];
        foreach (var (suffix, factor) in units)
            if (text.EndsWith(suffix, StringComparison.Ordinal) &&
                double.TryParse(text[..^suffix.Length], NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && n >= 0)
                return n * factor <= MaxSize ? (long)(n * factor) : null;
        return long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var bytes) && bytes <= MaxSize ? bytes : null;
    }

    /// <summary>"90d", "2w", "6mo", "1y" (a month is 30 days, a year 365), up to 100 years.</summary>
    public static TimeSpan? ParseAge(string text)
    {
        var m = Regex.Match(text.Trim().ToLowerInvariant(), @"^(\d+(?:\.\d+)?)(d|w|mo|m|y)$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        if (!m.Success || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)) return null;
        var days = m.Groups[2].Value switch { "d" => 1, "w" => 7, "mo" or "m" => 30, _ => 365 };
        return n * days <= 100 * 365 ? TimeSpan.FromDays(n * days) : null;
    }
}

/// <summary>One file the search found.</summary>
public sealed record FoundFile(string Path, long Bytes, DateTime LastWriteUtc, DateTime? LastAccessUtc, FileType Type);

/// <summary>What a search found: the largest matches (up to the limit) and the count and size of all of them.</summary>
public sealed record FileSearchResult(string Root, IReadOnlyList<FoundFile> Files, long MatchCount, long MatchBytes, bool AccessDatesUsed);

/// <summary>Runs a <see cref="FileQuery"/> over a folder: folder listings only, largest matches first.</summary>
public static class FileSearch
{
    public static FileSearchResult Find(string root, FileQuery query, int limit, bool accessTrusted, DateTime nowUtc, CancellationToken ct = default) =>
        Find(root, FileTypes.Walk(Path.GetFullPath(root), ct), query, limit, accessTrusted, nowUtc);

    /// <summary>
    /// The same search over files already known (a <see cref="FileIndex"/> of the map), so nothing is listed again.
    /// <paramref name="files"/> must be the files at or below <paramref name="root"/>.
    /// </summary>
    public static FileSearchResult Find(string root, IEnumerable<FileFacts> files, FileQuery query, int limit, bool accessTrusted, DateTime nowUtc)
    {
        var full = Path.GetFullPath(root);
        var keep = new PriorityQueue<FileFacts, long>();
        long count = 0, bytes = 0;
        foreach (var f in files)
        {
            if (!query.Matches(f, nowUtc, accessTrusted, full)) continue;
            count++;
            bytes += f.Bytes;
            if (limit <= 0) continue;
            if (keep.Count < limit) keep.Enqueue(f, f.Bytes);
            else if (f.Bytes > keep.Peek().Bytes) keep.EnqueueDequeue(f, f.Bytes);
        }

        var found = new List<FoundFile>(keep.Count);
        while (keep.TryDequeue(out var f, out _))
            found.Add(new FoundFile(f.Path, f.Bytes, f.LastWriteUtc, accessTrusted ? f.LastAccessUtc : null, FileTypes.Classify(f.Path, f.Bytes)));
        found.Reverse();
        return new FileSearchResult(full, found, count, bytes, accessTrusted);
    }

    public static Task<FileSearchResult> FindAsync(string root, FileQuery query, int limit, bool accessTrusted, CancellationToken ct = default) =>
        Task.Run(() => Find(root, query, limit, accessTrusted, DateTime.UtcNow, ct), ct);

    /// <summary>As the walk above, reporting files read so far about ten times a second.</summary>
    public static Task<FileSearchResult> FindAsync(string root, FileQuery query, int limit, bool accessTrusted, IProgress<long>? filesRead, CancellationToken ct = default) =>
        Task.Run(() => Find(root, FileTypes.Counted(FileTypes.Walk(Path.GetFullPath(root), ct), filesRead), query, limit, accessTrusted, DateTime.UtcNow), ct);

    /// <summary>The search over a map's file index: no folder is listed.</summary>
    public static Task<FileSearchResult> FindAsync(FileIndex index, string root, FileQuery query, int limit, bool accessTrusted, CancellationToken ct = default) =>
        Task.Run(() => Find(root, index.Under(root, ct), query, limit, accessTrusted, DateTime.UtcNow), ct);

    /// <summary>Whether Windows keeps last-access dates, so "unused" can use them.</summary>
    public static bool AccessDatesTrusted() =>
        Scanning.LastAccessTracking.Detect() == Scanning.LastAccessAvailability.Enabled;
}
