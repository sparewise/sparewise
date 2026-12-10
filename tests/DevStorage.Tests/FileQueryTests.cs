using System.Diagnostics;
using System.Text.Json;
using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>The drive map's search language, the file-type kinds, and the find/types commands.</summary>
public sealed class FileQueryTests
{
    private static readonly DateTime Now = new(2026, 10, 12, 12, 0, 0, DateTimeKind.Utc);
    private const long MB = 1024 * 1024, GB = 1024 * MB;

    private static FileFacts F(string path, long bytes, int writtenDaysAgo = 1, int accessedDaysAgo = 1) =>
        new(path, bytes, Now.AddDays(-writtenDaysAgo), Now.AddDays(-accessedDaysAgo));

    private static bool M(string query, FileFacts f, bool accessTrusted = true, string? root = null) =>
        FileQuery.Parse(query).Matches(f, Now, accessTrusted, root);

    [Fact]
    public void Plain_words_match_the_file_name_in_any_case_and_all_must_match()
    {
        Assert.True(M("holiday", F(@"C:\v\Holiday-2024.mp4", 1)));
        Assert.True(M("holiday 2024", F(@"C:\v\Holiday-2024.mp4", 1)));
        Assert.False(M("holiday 2025", F(@"C:\v\Holiday-2024.mp4", 1)));
        Assert.False(M("videos", F(@"C:\videos\x.mp4", 1)));   // words look at the name, not the folders
    }

    [Fact]
    public void Quotes_keep_spaces_in_a_word()
    {
        Assert.True(M("\"my trip\"", F(@"C:\v\my trip.mov", 1)));
        Assert.False(M("\"my trip\"", F(@"C:\v\my-trip.mov", 1)));
    }

    [Theory]
    [InlineData(">1GB", 2 * GB, true)]
    [InlineData(">1GB", GB, false)]
    [InlineData(">=1GB", GB, true)]
    [InlineData("<10MB", 9 * MB, true)]
    [InlineData("<10MB", 10 * MB, false)]
    [InlineData("<=10MB", 10 * MB, true)]
    [InlineData(">1.5GB", 2 * GB, true)]
    [InlineData(">500KB <1MB", 600 * 1024, true)]
    public void Sizes_compare_in_binary_units(string query, long bytes, bool expected) =>
        Assert.Equal(expected, M(query, F(@"C:\a\file.bin", bytes)));

    [Fact]
    public void Name_patterns_and_extensions()
    {
        Assert.True(M("*.iso", F(@"C:\d\ubuntu.ISO", 1)));
        Assert.False(M("*.iso", F(@"C:\d\ubuntu.iso.part", 1)));
        Assert.True(M("report-??.pdf", F(@"C:\d\report-01.pdf", 1)));
        Assert.True(M("ext:iso,zip", F(@"C:\d\a.zip", 1)));
        Assert.True(M("ext:.iso", F(@"C:\d\a.iso", 1)));
        Assert.False(M("ext:iso,zip", F(@"C:\d\a.7z", 1)));
    }

    [Fact]
    public void Types_use_the_same_kinds_as_the_breakdown()
    {
        Assert.True(M("type:video|archive", F(@"C:\d\a.mkv", 1)));
        Assert.True(M("type:video|archive", F(@"C:\d\a.7z", 1)));
        Assert.False(M("type:video|archive", F(@"C:\d\a.pdf", 1)));
        foreach (var disk in new[] { "a.vhdx", "a.vmdk", "a.iso", "a.img" })
            Assert.True(M("type:disk", F(@"C:\d\" + disk, 1)), disk);
        Assert.True(M("type:image", F(@"C:\d\a.heic", 1)));
        Assert.True(M("type:model", F(@"C:\m\a.gguf", 1)));
        Assert.True(M("type:installer", F(@"C:\Users\me\Downloads\setup.msi", 1)));
    }

    [Fact]
    public void Old_uses_the_last_write_only()
    {
        Assert.True(M("old:1y", F(@"C:\a\x", 1, writtenDaysAgo: 400, accessedDaysAgo: 1)));
        Assert.False(M("old:1y", F(@"C:\a\x", 1, writtenDaysAgo: 300)));
        Assert.True(M("old:90d", F(@"C:\a\x", 1, writtenDaysAgo: 91)));
        Assert.True(M("old:2w", F(@"C:\a\x", 1, writtenDaysAgo: 15)));
    }

    [Fact]
    public void Unused_uses_last_access_only_when_Windows_keeps_it()
    {
        var readLastWeek = F(@"C:\a\x", 1, writtenDaysAgo: 400, accessedDaysAgo: 7);
        Assert.False(M("unused:6mo", readLastWeek, accessTrusted: true));    // used recently
        Assert.True(M("unused:6mo", readLastWeek, accessTrusted: false));    // access dates frozen: last write decides
        Assert.False(M("unused:6mo", F(@"C:\a\x", 1, writtenDaysAgo: 30, accessedDaysAgo: 400), accessTrusted: true));
    }

    [Fact]
    public void In_matches_a_folder_name_below_the_searched_folder_or_a_full_path()
    {
        Assert.True(M("in:Downloads", F(@"C:\Users\me\Downloads\a.zip", 1)));
        Assert.True(M("in:downloads", F(@"C:\Users\me\Downloads\sub\a.zip", 1)));
        Assert.False(M("in:Downloads", F(@"C:\Users\me\Documents\Downloads-old\a.zip", 1)));
        Assert.True(M(@"in:me\Downloads", F(@"C:\Users\me\Downloads\a.zip", 1)));
        Assert.True(M(@"in:C:\Users\me", F(@"C:\Users\me\Downloads\a.zip", 1)));
        Assert.False(M(@"in:C:\Users\me", F(@"C:\Users\meg\a.zip", 1)));
        // The searched folder's own path does not count: searching C:\Downloads for in:Downloads means a folder below it.
        Assert.False(M("in:Downloads", F(@"C:\Downloads\a.zip", 1), root: @"C:\Downloads"));
    }

    [Fact]
    public void Terms_combine_with_and()
    {
        var q = "type:video >1GB unused:6mo in:Videos";
        Assert.True(M(q, F(@"C:\Users\me\Videos\trip.mp4", 2 * GB, 400, 400)));
        Assert.False(M(q, F(@"C:\Users\me\Videos\trip.mp4", 2 * GB, 10, 10)));
        Assert.False(M(q, F(@"C:\Users\me\Videos\trip.mp4", MB, 400, 400)));
        Assert.False(M(q, F(@"C:\Users\me\Music\trip.mp4", 2 * GB, 400, 400)));
    }

    [Theory]
    [InlineData(">big")]
    [InlineData("type:spreadsheet")]
    [InlineData("old:soon")]
    [InlineData("unused:6")]
    [InlineData("colour:red")]
    [InlineData("ext:")]
    public void Unreadable_terms_say_which_term(string query)
    {
        var ex = Assert.Throws<FormatException>(() => FileQuery.Parse(query));
        Assert.NotEmpty(ex.Message);
    }

    [Fact]
    public void Empty_and_path_like_queries()
    {
        Assert.True(FileQuery.Parse("").IsEmpty);
        Assert.True(FileQuery.Parse("   ").IsEmpty);
        // A drive letter is not a filter key.
        Assert.Equal([@"C:\x"], FileQuery.Parse(@"C:\x").Words);
    }

    [Theory]
    [InlineData(@"C:\v\a.mp4", 1L, FileType.Video)]
    [InlineData(@"C:\p\a.CR3", 1L, FileType.Picture)]
    [InlineData(@"C:\m\a.flac", 1L, FileType.Music)]
    [InlineData(@"C:\d\a.zip", 1L, FileType.Archive)]
    [InlineData(@"C:\d\setup.exe", 1L, FileType.Installer)]
    [InlineData(@"C:\vm\a.vhdx", 1L, FileType.DiskImage)]
    [InlineData(@"C:\anywhere\a.gguf", 1L, FileType.AiModel)]
    [InlineData(@"C:\x\a.safetensors", 1L, FileType.AiModel)]
    [InlineData(@"C:\ai\models\pytorch_model.bin", 200L * 1024 * 1024, FileType.AiModel)]
    [InlineData(@"C:\ai\models\small.bin", 1024L, FileType.Other)]
    [InlineData(@"C:\other\big.bin", 200L * 1024 * 1024, FileType.Other)]
    [InlineData(@"C:\code\app\node_modules\p\logo.png", 1L, FileType.CodeBuild)]
    [InlineData(@"C:\code\app\bin\Release\app.exe", 1L, FileType.CodeBuild)]
    [InlineData(@"C:\code\app\Program.cs", 1L, FileType.CodeBuild)]
    [InlineData(@"C:\d\report.pdf", 1L, FileType.Document)]
    [InlineData(@"C:\d\thing.xyz", 1L, FileType.Other)]
    public void Classifies_by_name_folder_and_size(string path, long bytes, FileType expected) =>
        Assert.Equal(expected, FileTypes.Classify(path, bytes));

    [Fact]
    public void Summary_lists_every_kind_largest_first_with_counts()
    {
        var b = FileTypes.Summarise(@"C:\r", [(@"C:\r\a.mp4", 300), (@"C:\r\b.mp4", 200), (@"C:\r\c.zip", 100), (@"C:\r\d.q", 1)]);
        Assert.Equal(Enum.GetValues<FileType>().Length, b.Types.Count);
        Assert.Equal(FileType.Video, b.Types[0].Type);
        Assert.Equal(500, b.Types[0].Bytes);
        Assert.Equal(2, b.Types[0].Count);
        Assert.Equal(601, b.TotalBytes);
        Assert.Equal(4, b.TotalCount);
    }

    [Fact]
    public void Search_and_types_on_disk_never_change_last_access_and_list_largest_first()
    {
        using var s = new SandboxDirectory();
        var big = Path.GetFullPath(s.CreateFile("Videos/big.mp4", 50_000));
        var small = Path.GetFullPath(s.CreateFile("Videos/small.mp4", 10_000));
        s.CreateFile("Downloads/a.zip", 20_000);
        var old = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (var f in Directory.GetFiles(s.Root, "*", SearchOption.AllDirectories)) File.SetLastAccessTimeUtc(f, old);

        var found = FileSearch.Find(s.Root, FileQuery.Parse("type:video"), 10, accessTrusted: true, DateTime.UtcNow);
        var types = FileTypes.Breakdown(s.Root);

        Assert.Equal([big, small], found.Files.Select(f => f.Path));
        Assert.Equal(2, found.MatchCount);
        Assert.Equal(60_000, found.MatchBytes);
        Assert.Equal(60_000, types.Types.Single(t => t.Type == FileType.Video).Bytes);
        Assert.Equal(20_000, types.Types.Single(t => t.Type == FileType.Archive).Bytes);
        foreach (var f in Directory.GetFiles(s.Root, "*", SearchOption.AllDirectories))
            Assert.Equal(old, File.GetLastAccessTimeUtc(f));

        var limited = FileSearch.Find(s.Root, FileQuery.Parse(">1KB"), 1, accessTrusted: false, DateTime.UtcNow);
        Assert.Equal(big, limited.Files.Single().Path);
        Assert.Equal(3, limited.MatchCount);
        Assert.Null(limited.Files.Single().LastAccessUtc);
    }

    // The built CLI, as CliOutputTests finds it; skipped when it is not built.
    private static string? FindCli()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            foreach (var configuration in new[] { "Release", "Debug" })
            {
                var candidate = Path.Combine(d.FullName, "src", "DevStorage.Cli", "bin", configuration, "net10.0", "sparewise.exe");
                if (File.Exists(candidate)) return candidate;
            }
        return null;
    }

    private static (int Exit, string Output) Cli(params string[] args)
    {
        var exe = FindCli();
        if (exe is null) return (-1, "");
        var info = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) info.ArgumentList.Add(a);
        using var p = Process.Start(info)!;
        var err = p.StandardError.ReadToEndAsync();
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit(120_000);
        err.Wait(10_000);
        return (p.ExitCode, output);
    }

    [Fact]
    public void Cli_find_and_types_write_their_schemas()
    {
        if (FindCli() is null) return;
        using var s = new SandboxDirectory();
        s.CreateFile("Downloads/disk.iso", 30_000);
        s.CreateFile("Downloads/notes.txt", 100);

        var (exit, output) = Cli("find", "type:disk >10KB", s.Root, "--json");
        Assert.Equal(0, exit);
        using var found = JsonDocument.Parse(output);
        Assert.Equal("devstorage.find/1", found.RootElement.GetProperty("schema").GetString());
        Assert.Equal(1, found.RootElement.GetProperty("matchCount").GetInt64());
        var file = found.RootElement.GetProperty("files")[0];
        Assert.EndsWith("disk.iso", file.GetProperty("path").GetString());
        Assert.Equal(30_000, file.GetProperty("bytes").GetInt64());
        Assert.Equal("disk", file.GetProperty("type").GetString());

        var (typesExit, typesOutput) = Cli("types", s.Root, "--json");
        Assert.Equal(0, typesExit);
        using var types = JsonDocument.Parse(typesOutput);
        Assert.Equal("devstorage.types/1", types.RootElement.GetProperty("schema").GetString());
        Assert.Equal(30_100, types.RootElement.GetProperty("totalBytes").GetInt64());
        Assert.Contains(types.RootElement.GetProperty("types").EnumerateArray(),
            t => t.GetProperty("type").GetString() == "document" && t.GetProperty("files").GetInt64() == 1);

        var (badExit, _) = Cli("find", "type:spreadsheet", s.Root, "--json");
        Assert.Equal(2, badExit);
    }

    [Theory]
    [InlineData("old:30000y")]
    [InlineData("unused:99999999d")]
    [InlineData(">9223372036854775807B")]
    [InlineData(">1e30TB")]
    public void A_size_or_age_too_large_is_refused_not_a_crash_or_a_match_for_everything(string query)
    {
        // old:30000y overflowed TimeSpan and crashed the window's search box; >9223372036854775807B wrapped
        // to a negative minimum and matched every file.
        Assert.Throws<FormatException>(() => FileQuery.Parse(query));
    }
}
