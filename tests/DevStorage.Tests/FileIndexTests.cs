using System.Diagnostics;
using System.Runtime.InteropServices;
using DevStorage.Core.Analysis;
using DevStorage.Core.Scanning;
using Xunit.Abstractions;

namespace DevStorage.Tests;

/// <summary>
/// The drive map's file index: what the map listed, kept so search and file types need not list the
/// folder again. It must answer exactly as a fresh walk does.
/// </summary>
public sealed class FileIndexTests(ITestOutputHelper output)
{
    private static readonly DateTime Now = new(2026, 10, 12, 12, 0, 0, DateTimeKind.Utc);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string newFile, string existingFile, IntPtr security);

    /// <summary>A tree with every case the rules care about; sizes are all different so "largest first" has no ties.</summary>
    private static SandboxDirectory Tree()
    {
        var s = new SandboxDirectory();
        var size = 1000;
        string F(string path, int daysWritten, int daysAccessed)
        {
            var full = s.CreateFile(path, size += 37);
            File.SetLastWriteTimeUtc(full, Now.AddDays(-daysWritten));
            File.SetLastAccessTimeUtc(full, Now.AddDays(-daysAccessed));
            return full;
        }

        F("Videos/holiday-2024.mp4", 400, 400);
        F("Videos/clips/raw.MOV", 10, 2);
        F("Pictures/IMG_0001.jpg", 800, 30);
        F("Pictures/2019/IMG_0002.heic", 900, 900);
        F("Downloads/ubuntu.iso", 200, 1);
        F("Downloads/setup.exe", 100, 100);
        F("Downloads/old/archive.zip", 500, 500);
        F("Downloads/report-01.pdf", 5, 5);
        F("Music/song.flac", 60, 60);
        F("models/llama.gguf", 20, 20);
        F("project/node_modules/pkg/index.js", 3, 3);
        F("project/src/app.cs", 1, 1);
        F("project/bin/Debug/app.dll", 1, 1);
        F("Documents/notes.txt", 50, 10);
        F("Documents/Downloads/nested.zip", 70, 70);   // "in:Downloads" matches a nested folder too
        F("top-level.bin", 2, 2);
        F("my trip.mov", 3, 3);
        var original = F("linked/original.bin", 30, 30);
        if (OperatingSystem.IsWindows()) CreateHardLink(Path.Combine(s.Root, "linked", "second-name.bin"), original, IntPtr.Zero);
        // Links are not followed by either; creating one needs Developer Mode, so it is best effort.
        try { Directory.CreateSymbolicLink(Path.Combine(s.Root, "link-to-videos"), Path.Combine(s.Root, "Videos")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        try { File.CreateSymbolicLink(Path.Combine(s.Root, "link.mp4"), Path.Combine(s.Root, "Videos", "holiday-2024.mp4")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return s;
    }

    private static FileIndex IndexOf(string root)
    {
        var builder = new FileIndex.Builder(root, "walk");
        FolderTreeBuilder.Build(root, files: builder);
        return builder.Build()!;
    }

    private static List<(string, long, DateTime, DateTime)> Facts(IEnumerable<FileFacts> files) =>
        files.Select(f => (f.Path, f.Bytes, f.LastWriteUtc, f.LastAccessUtc)).OrderBy(f => f.Path, StringComparer.Ordinal).ToList();

    private static List<FoundFile> Order(IEnumerable<FoundFile> files) =>
        files.OrderByDescending(f => f.Bytes).ThenBy(f => f.Path, StringComparer.Ordinal).ToList();

    public static TheoryData<string> Queries =>
    [
        "holiday", "img", ">2KB", "<1100B", ">=1074B <=1200B", "*.iso", "IMG_????.*", "ext:zip,iso", "type:video", "type:picture|music",
        "type:code", "type:archive", "type:installer", "type:model", "type:document", "type:windows", "type:other", "old:1y", "old:6mo type:picture",
        "unused:6mo", "unused:1w", "in:Downloads", "in:Downloads ext:zip", "in:clips", "\"my trip\"", ">1KB in:project"
    ];

    [Theory]
    [MemberData(nameof(Queries))]
    public void Search_over_the_index_equals_a_fresh_walk(string text)
    {
        using var s = Tree();
        var index = IndexOf(s.Root);
        var query = FileQuery.Parse(text);
        foreach (var trusted in new[] { true, false })
            foreach (var folder in new[] { s.Root, Path.Combine(s.Root, "Downloads"), Path.Combine(s.Root, "project") })
            {
                var walked = FileSearch.Find(folder, query, 1000, trusted, Now);
                var fromIndex = FileSearch.Find(folder, index.Under(folder), query, 1000, trusted, Now);
                Assert.Equal(walked.MatchCount, fromIndex.MatchCount);
                Assert.Equal(walked.MatchBytes, fromIndex.MatchBytes);
                // Records: path, size, dates, kind. Largest first; a hard link's two names tie, in either order.
                Assert.Equal(Order(walked.Files), Order(fromIndex.Files));
                Assert.Equal(walked.Files.Select(f => f.Bytes), fromIndex.Files.Select(f => f.Bytes));
                var limited = FileSearch.Find(folder, index.Under(folder), query, 2, trusted, Now);
                Assert.Equal(Order(FileSearch.Find(folder, query, 2, trusted, Now).Files), Order(limited.Files));
            }
    }

    [Fact]
    public void Every_file_and_type_total_equals_a_fresh_walk_at_every_folder()
    {
        using var s = Tree();
        var index = IndexOf(s.Root);
        foreach (var folder in Directory.GetDirectories(s.Root, "*", SearchOption.AllDirectories).Append(s.Root)
                     .Where(d => (File.GetAttributes(d) & FileAttributes.ReparsePoint) == 0 && !IsUnderLink(d, s.Root)))
        {
            Assert.Equal(Facts(FileTypes.Walk(folder)), Facts(index.Under(folder)));
            Assert.Equal(FileTypes.Breakdown(folder), FileTypes.Breakdown(index, folder), new BreakdownComparer());
        }
        if (OperatingSystem.IsWindows())   // a hard link is two files to a walk, and to the walk's index
            Assert.Equal(2, index.Under(Path.Combine(s.Root, "linked")).Count());
        Assert.DoesNotContain(index.Under(s.Root), f => f.Path.Contains("link-to-videos") || f.Path.EndsWith("link.mp4"));
    }

    private static bool IsUnderLink(string dir, string root)
    {
        for (var d = new DirectoryInfo(dir); d is not null && d.FullName.Length > root.Length; d = d.Parent)
            if ((d.Attributes & FileAttributes.ReparsePoint) != 0) return true;
        return false;
    }

    private sealed class BreakdownComparer : IEqualityComparer<FileTypeBreakdown>
    {
        public bool Equals(FileTypeBreakdown? a, FileTypeBreakdown? b) =>
            a is not null && b is not null && a.Root == b.Root && a.TotalBytes == b.TotalBytes && a.TotalCount == b.TotalCount && a.Types.SequenceEqual(b.Types);
        public int GetHashCode(FileTypeBreakdown b) => b.TotalBytes.GetHashCode();
    }

    [Fact]
    public void Building_the_index_reads_listings_only_and_changes_no_last_access_date()
    {
        using var s = Tree();
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var files = Directory.GetFiles(s.Root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint });
        foreach (var f in files) File.SetLastAccessTimeUtc(f, old);
        var index = IndexOf(s.Root);
        FileSearch.Find(s.Root, index.Under(s.Root), FileQuery.Parse("type:video"), 10, true, Now);
        FileTypes.Breakdown(index, s.Root);
        foreach (var f in files) Assert.Equal(old, File.GetLastAccessTimeUtc(f));
        Assert.All(index.Under(s.Root), f => Assert.Equal(old, f.LastAccessUtc));
    }

    [Fact]
    public void A_folder_is_covered_only_when_it_is_the_root_or_inside_it()
    {
        var b = new FileIndex.Builder(@"C:\Data\a", "walk");
        b.AddFolder(@"C:\Data\a", [new("x.bin", 1, Now.Ticks, Now.Ticks)]);
        b.AddFolder(@"C:\Data\a\b", [new("y.bin", 2, Now.Ticks, Now.Ticks)]);
        b.AddFolder(@"C:\Data\a\bc", [new("z.bin", 3, Now.Ticks, Now.Ticks)]);
        var index = b.Build()!;

        Assert.True(index.Covers(@"C:\Data\a"));
        Assert.True(index.Covers(@"C:\Data\A\b\"));
        Assert.False(index.Covers(@"C:\Data"));
        Assert.False(index.Covers(@"C:\Data\ab"));
        Assert.Equal([@"C:\Data\a\b\y.bin"], index.Under(@"C:\Data\a\b").Select(f => f.Path));   // not ...\bc
        Assert.Equal(3, index.Under(@"C:\Data\a").Count());
        Assert.Throws<ArgumentException>(() => index.Under(@"C:\Other").ToList());

        var drive = new FileIndex.Builder(@"C:\", "mft");
        drive.AddFolder(@"C:\", [new("pagefile.sys", 9, Now.Ticks, Now.Ticks)]);
        drive.AddFolder(@"C:\Users", [new("u.bin", 1, Now.Ticks, Now.Ticks)]);
        var whole = drive.Build()!;
        Assert.True(whole.Covers(@"C:\Users\me"));
        Assert.Equal([@"C:\pagefile.sys", @"C:\Users\u.bin"], whole.Under(@"C:\").Select(f => f.Path));
    }

    [Fact]
    public void Past_the_limit_the_index_lets_go_and_says_so()
    {
        var b = new FileIndex.Builder(@"C:\x", "walk", maxFiles: 3);
        b.AddFolder(@"C:\x", [new("a", 1, 0, 0), new("b", 1, 0, 0)]);
        Assert.False(b.Overflowed);
        b.AddFolder(@"C:\x\y", [new("c", 1, 0, 0), new("d", 1, 0, 0)]);
        Assert.True(b.Overflowed);
        Assert.Equal(0, b.Count);
        Assert.Null(b.Build());

        using var s = new SandboxDirectory();
        for (var i = 0; i < 5; i++) s.CreateFile($"f{i}.bin", 10);
        var small = new FileIndex.Builder(s.Root, "walk", maxFiles: 4);
        var tree = FolderTreeBuilder.Build(s.Root, files: small);
        Assert.Equal(5, tree.Root.FileCount);   // the map itself is whole
        Assert.Null(small.Build());
    }

    [Fact]
    public void A_150k_file_index_is_small_and_searched_well_under_a_second()
    {
        const int files = 150_000, folders = 1_500;
        string[] exts = [".mp4", ".jpg", ".zip", ".exe", ".pdf", ".cs", ".txt", ".gguf", ".dll", ".bin"];
        var rnd = new Random(42);
        var before = GC.GetTotalMemory(forceFullCollection: true);
        var b = new FileIndex.Builder(@"C:\Users\me", "walk");
        for (var f = 0; f < folders; f++)
        {
            var folder = $@"C:\Users\me\{(f % 3 == 0 ? "Downloads" : "Projects")}\folder-{f:D4}\sub";
            var list = new List<FileIndex.Builder.Entry>(files / folders);
            for (var i = 0; i < files / folders; i++)
                list.Add(new($"file-{f:D4}-{i:D3}{exts[i % exts.Length]}", rnd.NextInt64(1, 4L << 30),
                    Now.AddDays(-rnd.Next(0, 1500)).Ticks, Now.AddDays(-rnd.Next(0, 300)).Ticks));
            b.AddFolder(folder, list);
        }
        var index = b.Build()!;
        var after = GC.GetTotalMemory(forceFullCollection: true);
        GC.KeepAlive(index);
        var perFile = (after - before) / (double)files;
        output.WriteLine($"Index of {index.Count:N0} files in {index.FolderCount:N0} folders: {perFile:F1} bytes per file measured, {index.ApproximateBytes / (double)files:F1} estimated.");
        Assert.Equal(files, index.Count);
        // The measured figure is for the report only: other tests allocate in parallel, so it is not asserted.
        Assert.True(index.ApproximateBytes / (double)files < 100, $"{index.ApproximateBytes / (double)files:F1} bytes per file");

        FileSearch.Find(@"C:\Users\me\Downloads\folder-0000", index.Under(@"C:\Users\me\Downloads\folder-0000"), FileQuery.Parse("type:video"), 10, true, Now);   // compiled once first
        foreach (var text in new[] { "type:video >1GB unused:6mo", "holiday", "in:Downloads ext:zip", "*.gguf", "old:1y" })
        {
            var query = FileQuery.Parse(text);
            // Best of three: a single run in the full suite, with every other test competing for the processor,
            // once took over a second although alone it takes a fraction of that.
            var best = TimeSpan.MaxValue;
            var matches = 0L;
            for (var run = 0; run < 3; run++)
            {
                var clock = Stopwatch.StartNew();
                matches = FileSearch.Find(@"C:\Users\me", index.Under(@"C:\Users\me"), query, 200, true, Now).MatchCount;
                if (clock.Elapsed < best) best = clock.Elapsed;
            }
            output.WriteLine($"{text}: {matches:N0} matches in {best.TotalMilliseconds:F0} ms");
            Assert.True(best < TimeSpan.FromSeconds(1), $"{text} took {best.TotalMilliseconds:F0} ms");
        }

        var typesBest = TimeSpan.MaxValue;
        FileTypeBreakdown? types = null;
        for (var run = 0; run < 3; run++)
        {
            var typesClock = Stopwatch.StartNew();
            types = FileTypes.Breakdown(index, @"C:\Users\me");
            if (typesClock.Elapsed < typesBest) typesBest = typesClock.Elapsed;
        }
        output.WriteLine($"File types: {types!.TotalCount:N0} files in {typesBest.TotalMilliseconds:F0} ms");
        Assert.Equal(files, types.TotalCount);
        Assert.True(typesBest < TimeSpan.FromSeconds(1), $"types took {typesBest.TotalMilliseconds:F0} ms");
    }

    [Fact]
    public void Index_and_walk_timings_on_a_tree_on_disk()
    {
        using var s = new SandboxDirectory();
        for (var f = 0; f < 40; f++)
            for (var i = 0; i < 100; i++)
                s.CreateFile($@"d{f:D2}\s\file{i:D3}.{(i % 3 == 0 ? "mp4" : "txt")}", i);
        var index = IndexOf(s.Root);
        var query = FileQuery.Parse("type:video >10B");

        var walkClock = Stopwatch.StartNew();
        var walked = FileSearch.Find(s.Root, query, 200, true, Now);
        walkClock.Stop();
        var indexClock = Stopwatch.StartNew();
        var fromIndex = FileSearch.Find(s.Root, index.Under(s.Root), query, 200, true, Now);
        indexClock.Stop();
        output.WriteLine($"4,000 files on disk: walk {walkClock.Elapsed.TotalMilliseconds:F1} ms, index {indexClock.Elapsed.TotalMilliseconds:F1} ms");
        Assert.Equal(walked.MatchCount, fromIndex.MatchCount);
        Assert.Equal(walked.MatchBytes, fromIndex.MatchBytes);
    }
}
