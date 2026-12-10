using System.Text.Json;
using DevStorage.Core.Analysis;

/// <summary>
/// Search and file types over a folder, the same engine as the Drive map page's search box and
/// file-type bar. Read only: folder listings only, no file is opened.
/// </summary>
internal static partial class Commands
{
    /// <summary>Folder arguments that are not options; the default is the person's own folder.</summary>
    private static string FolderArg(string[] args, int index) =>
        args.Length > index && !args[index].StartsWith("--", StringComparison.Ordinal)
            ? Path.GetFullPath(args[index])
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    internal static string TypeName(FileType t) => t switch
    {
        FileType.Video => "video",
        FileType.Picture => "picture",
        FileType.Music => "music",
        FileType.Archive => "archive",
        FileType.Installer => "installer",
        FileType.DiskImage => "disk",
        FileType.AiModel => "model",
        FileType.CodeBuild => "code",
        FileType.Document => "document",
        FileType.WindowsPrograms => "windows",
        _ => "other"
    };

    /// <summary>
    /// --from-snapshot: the drive's file-table snapshot instead of listing the folder. As administrator the
    /// snapshot is first brought up to date from the change journal ("mft-current"); otherwise it is used as
    /// last saved ("mft-snapshot", as old as the last fast map). Null (and a note) when there is none.
    /// </summary>
    private static (FileIndex? Index, string Source, DateTime? SnapshotUtc, string? Note) SnapshotIndex(string[] args, string root)
    {
        if (!args.Contains("--from-snapshot", StringComparer.OrdinalIgnoreCase)) return (WalkInParallel(root), "walk", null, null);
        if (!OperatingSystem.IsWindows()) return (null, "walk", null, "The file-table snapshot is a Windows feature; listed the folder instead.");
        try
        {
            var fast = DevStorage.Core.Scanning.MftReader.MapFast(root, indexFilesUpTo: FileIndex.DefaultMaxFiles);
            if (fast.Files is { } current) return (current, "mft-current", current.BuiltUtc, null);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidDataException or IOException or NotSupportedException or DirectoryNotFoundException)
        {
            // No administrator rights (or not NTFS): the saved snapshot as it is, below.
        }
        var saved = DevStorage.Core.Scanning.MftReader.FilesFromSnapshot(root);
        return saved is null
            ? (WalkInParallel(root), "walk", null, "No usable file-table snapshot for this drive (make one with: map --fast, as administrator); listed the folder instead.")
            : (saved, "mft-snapshot", saved.BuiltUtc,
                $"From the file-table snapshot of {saved.BuiltUtc.ToLocalTime():g}; files changed since are not seen. Run as administrator to bring it up to date.");
    }

    /// <summary>
    /// The folder listed by the drive map's walker, several folders at a time, keeping every file it sees (the single
    /// walk took 36 s where this takes a few). Null past the index's file limit, so the caller lists the folder as before.
    /// </summary>
    private static FileIndex? WalkInParallel(string root)
    {
        var files = new FileIndex.Builder(root, "walk");
        DevStorage.Core.Scanning.FolderTreeBuilder.Build(root, files: files);
        return files.Build();
    }

    private static void WriteSource(System.Text.Json.Utf8JsonWriter w, (FileIndex? Index, string Source, DateTime? SnapshotUtc, string? Note) s)
    {
        w.WriteString("source", s.Source);
        if (s.SnapshotUtc is { } at) w.WriteString("snapshotUtc", at);
        if (s.Note is { } note) w.WriteString("note", note);
    }

    private static int FindReport(string[] args, bool json)
    {
        if (args.Length < 2 || args[1].StartsWith("--", StringComparison.Ordinal))
            return Fail("find needs a query, for example: find \"type:video >1GB\" C:\\Users\\you", 2);
        FileQuery query;
        try { query = FileQuery.Parse(args[1]); }
        catch (FormatException ex) { return Fail(ex.Message, 2); }
        if (query.IsEmpty) return Fail("The query is empty.", 2);

        var root = FolderArg(args, 2);
        if (!Directory.Exists(root)) return Fail($"No such folder: {root}", 2);
        var limitAt = Array.IndexOf(args, "--limit");
        var limit = limitAt > 0 && limitAt + 1 < args.Length && int.TryParse(args[limitAt + 1], out var l) && l > 0 ? Math.Min(l, 10_000) : 200;

        var source = SnapshotIndex(args, root);
        var result = source.Index is { } index
            ? FileSearch.Find(root, index.Under(root), query, limit, FileSearch.AccessDatesTrusted(), DateTime.UtcNow)
            : FileSearch.Find(root, query, limit, FileSearch.AccessDatesTrusted(), DateTime.UtcNow);
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.find/1");
                w.WriteString("folder", result.Root);
                w.WriteString("query", args[1]);
                WriteSource(w, source);
                w.WriteNumber("matchCount", result.MatchCount);
                w.WriteNumber("matchBytes", result.MatchBytes);
                w.WriteBoolean("lastAccessUsed", result.AccessDatesUsed);
                w.WriteBoolean("truncated", result.MatchCount > result.Files.Count);
                w.WriteStartArray("files");
                foreach (var f in result.Files)
                {
                    w.WriteStartObject();
                    w.WriteString("path", f.Path);
                    w.WriteNumber("bytes", f.Bytes);
                    w.WriteString("type", TypeName(f.Type));
                    w.WriteString("lastWriteUtc", f.LastWriteUtc);
                    if (f.LastAccessUtc is { } at) w.WriteString("lastAccessUtc", at);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });

        if (source.Note is { } findNote) Console.WriteLine(findNote);
        if (result.MatchCount == 0) { Console.WriteLine(CliText.T("No file matches.")); return 0; }
        foreach (var f in result.Files)
            Console.WriteLine($"  {Size(f.Bytes),10}  {f.LastWriteUtc.ToLocalTime():yyyy-MM-dd}  {f.Path}");
        Console.WriteLine("  " + CliText.F("{0} files match, {1} in all", result.MatchCount.ToString("N0"), Size(result.MatchBytes)) +
                          (result.MatchCount > result.Files.Count ? "; " + CliText.F("the largest {0} are shown.", result.Files.Count) : ".") + " " + CliText.T("Nothing was changed."));
        return 0;
    }

    private static int TypesReport(string[] args, bool json)
    {
        var root = FolderArg(args, 1);
        if (!Directory.Exists(root)) return Fail($"No such folder: {root}", 2);
        var source = SnapshotIndex(args, root);
        var b = source.Index is { } index ? FileTypes.Breakdown(index, root) : FileTypes.Breakdown(root);
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.types/1");
                w.WriteString("folder", b.Root);
                WriteSource(w, source);
                w.WriteNumber("totalBytes", b.TotalBytes);
                w.WriteNumber("totalFiles", b.TotalCount);
                w.WriteStartArray("types");
                foreach (var t in b.Types)
                {
                    w.WriteStartObject();
                    w.WriteString("type", TypeName(t.Type));
                    w.WriteNumber("bytes", t.Bytes);
                    w.WriteNumber("files", t.Count);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });

        if (source.Note is { } typesNote) Console.WriteLine(typesNote);
        Console.WriteLine(CliText.F("File types in {0}:", b.Root) + "\n");
        foreach (var t in b.Types.Where(t => t.Count > 0))
            Console.WriteLine($"  {Size(t.Bytes),10}  {t.Count,9:N0} {CliText.T("files")}  {TypeName(t.Type)}");
        Console.WriteLine($"  {Size(b.TotalBytes),10}  {b.TotalCount,9:N0} " + CliText.T("files in all. Nothing was changed."));
        return 0;
    }

    /// <summary>ages [FOLDER] [--from-snapshot] [--json]: how much of a folder was last changed when, in five spans.</summary>
    private static int AgesReport(string[] args, bool json)
    {
        var root = FolderArg(args, 1);
        if (!Directory.Exists(root)) return Fail($"No such folder: {root}", 2);
        var source = SnapshotIndex(args, root);
        var now = DateTime.UtcNow;
        var b = source.Index is { } index
            ? FileAges.Summarise(Path.GetFullPath(root), index.Under(root), now)
            : FileAges.Summarise(root, FileTypes.Walk(root), now);
        string Span(FileAge a) => a switch
        {
            FileAge.UnderMonth => "under-1-month",
            FileAge.UnderSixMonths => "1-6-months",
            FileAge.UnderYear => "6-12-months",
            FileAge.UnderThreeYears => "1-3-years",
            _ => "over-3-years"
        };
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.ages/1");
                w.WriteString("folder", b.Root);
                w.WriteString("basis", "lastWrite");
                WriteSource(w, source);
                w.WriteNumber("totalBytes", b.TotalBytes);
                w.WriteNumber("totalFiles", b.TotalCount);
                w.WriteStartArray("ages");
                foreach (var a in b.Ages)
                {
                    w.WriteStartObject();
                    w.WriteString("span", Span(a.Age));
                    w.WriteNumber("bytes", a.Bytes);
                    w.WriteNumber("files", a.Count);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });

        if (source.Note is { } agesNote) Console.WriteLine(agesNote);
        foreach (var a in b.Ages.Where(a => a.Count > 0))
            Console.WriteLine($"  {Size(a.Bytes),10}  {a.Count,9:N0} {CliText.T("files")}  {Span(a.Age)}");
        Console.WriteLine($"  {Size(b.TotalBytes),10}  {b.TotalCount,9:N0} " + CliText.T("files in all. Nothing was changed."));
        return 0;
    }
}
