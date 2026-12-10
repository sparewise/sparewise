using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class DirectorySizerTests
{
    private readonly DirectorySizer _sizer = new();

    [Fact]
    public async Task Every_file_is_counted_once_however_the_tree_is_split()
    {
        // The walk splits a tree a few levels down to measure it in parallel,
        // counting files in the levels it passes through on the way. A narrow
        // chain, a wide fan-out and files at every level must all add up exactly.
        using var sandbox = new SandboxDirectory();
        var expected = 0L;
        var files = 0;

        void Add(string relative, int size) { sandbox.CreateFile(relative, size); expected += size; files++; }

        Add("root.bin", 11);
        Add(Path.Combine("one", "level1.bin"), 13);
        Add(Path.Combine("one", "two", "level2.bin"), 17);
        Add(Path.Combine("one", "two", "three", "level3.bin"), 19);
        Add(Path.Combine("one", "two", "three", "four", "five", "deep.bin"), 23);

        for (var a = 0; a < 6; a++)
            for (var b = 0; b < 5; b++)
                Add(Path.Combine("wide", $"a{a}", $"b{b}", "leaf.bin"), 100 + a * 5 + b);

        var result = await _sizer.MeasureAsync(sandbox.Root);

        Assert.Equal(files, result.FileCount);
        Assert.Equal(expected, result.SizeBytes);
        Assert.Equal(expected, result.LogicalBytes);
    }

    [Fact]
    public async Task A_hard_link_across_two_parallel_branches_is_counted_once()
    {
        // The two names sit in different top-level folders, which are walked on
        // different threads; they must still share one set of bytes.
        using var sandbox = new SandboxDirectory();
        var size = (int)DirectorySizer.ProbeThresholdBytes + 1024;
        var original = sandbox.CreateFile(Path.Combine("left", "model.bin"), size);
        var link = Path.Combine(sandbox.Root, "right", "model.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);

        if (!TryHardLink(original, link)) return; // filesystem cannot; nothing to assert

        var result = await _sizer.MeasureAsync(sandbox.Root);

        Assert.Equal(2, result.FileCount);
        Assert.Equal(1, result.DeduplicatedLinks);
        Assert.Equal(size, result.SizeBytes);
    }

    [Fact]
    public async Task Small_hard_linked_files_in_uv_cache_are_counted_once()
    {
        // uv links many small files to each other (archive and wheel folders). Below
        // the probe threshold each name used to count, putting a real uv cache a
        // quarter above what it holds.
        using var sandbox = new SandboxDirectory();
        var cache = Path.Combine(sandbox.Root, "uv", "cache");
        var original = sandbox.CreateFile(Path.Combine("uv", "cache", "archive-v0", "a", "mod.py"), 10_000);
        var link = Path.Combine(cache, "wheels-v5", "b", "mod.py");
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        if (!TryHardLink(original, link)) return;

        var result = await _sizer.MeasureAsync(cache);

        Assert.Equal(2, result.FileCount);
        Assert.Equal(1, result.DeduplicatedLinks);
        Assert.Equal(10_000, result.SizeBytes);
    }

    [Theory]
    [InlineData(@"C:\Users\you\AppData\Local\uv\cache", true)]
    [InlineData(@"C:\Users\you\AppData\Local\pnpm\store\", true)]
    [InlineData(@"D:\.pnpm-store", true)]
    [InlineData(@"C:\Users\you\AppData\Local\pip\Cache", false)]
    public void Knows_which_stores_hard_link_small_files(string path, bool expected) =>
        Assert.Equal(expected, DirectorySizer.IsHardLinkStore(path));

    private static bool TryHardLink(string target, string link)
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(OperatingSystem.IsWindows()
                ? new System.Diagnostics.ProcessStartInfo("cmd", ["/c", "mklink", "/H", link, target])
                : new System.Diagnostics.ProcessStartInfo("ln", [target, link]));
            process!.WaitForExit();
            return process.ExitCode == 0 && File.Exists(link);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    [Fact]
    public async Task Sums_sizes_across_nested_directories()
    {
        using var sandbox = new SandboxDirectory();
        sandbox.CreateFile("a.bin", 1000);
        sandbox.CreateFile(Path.Combine("nested", "b.bin"), 2000);
        sandbox.CreateFile(Path.Combine("nested", "deep", "c.bin"), 3000);

        var result = await _sizer.MeasureAsync(sandbox.Root);

        Assert.Equal(6000, result.SizeBytes);
        Assert.Equal(3, result.FileCount);
    }

    [Fact]
    public async Task Counts_empty_directories_as_zero_bytes()
    {
        using var sandbox = new SandboxDirectory();
        sandbox.CreateDirectory("empty");
        sandbox.CreateDirectory(Path.Combine("empty", "alsoEmpty"));

        var result = await _sizer.MeasureAsync(sandbox.Root);

        Assert.Equal(0, result.SizeBytes);
        Assert.Equal(0, result.FileCount);
    }

    [Fact]
    public async Task Missing_directory_returns_empty_rather_than_throwing()
    {
        using var sandbox = new SandboxDirectory();
        var missing = Path.Combine(sandbox.Root, "does-not-exist");

        var result = await _sizer.MeasureAsync(missing);

        Assert.Equal(0, result.SizeBytes);
        Assert.Equal(0, result.FileCount);
    }

    [Fact]
    public async Task Reports_newest_write_time_in_tree()
    {
        using var sandbox = new SandboxDirectory();
        var old = sandbox.CreateFile("old.bin", 10);
        var recent = sandbox.CreateFile("recent.bin", 10);

        File.SetLastWriteTimeUtc(old, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        var expected = new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(recent, expected);

        var result = await _sizer.MeasureAsync(sandbox.Root);

        Assert.Equal(expected, result.LastWriteUtc);
    }

    [Fact]
    public async Task Honours_cancellation()
    {
        using var sandbox = new SandboxDirectory();
        for (var i = 0; i < 50; i++)
            sandbox.CreateFile(Path.Combine($"dir{i}", "f.bin"), 16);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _sizer.MeasureAsync(sandbox.Root, cts.Token));
    }

    [Fact]
    public async Task Skips_junctions_instead_of_following_them()
    {
        using var sandbox = new SandboxDirectory();
        sandbox.CreateFile(Path.Combine("real", "payload.bin"), 4096);

        var target = Path.Combine(sandbox.Root, "real");
        var link = Path.Combine(sandbox.Root, "link");

        Assert.True(TryCreateJunction(link, target), "Could not create the link; the test would prove nothing.");

        var result = await _sizer.MeasureAsync(sandbox.Root);

        // Counted once via "real", not twice via "link".
        Assert.Equal(4096, result.SizeBytes);
        Assert.Equal(1, result.FileCount);
        Assert.Equal(1, result.SkippedReparsePoints);
    }

    // A real junction on Windows (no special rights needed), so the test runs
    // instead of skipping when symbolic links are unavailable.
    private static bool TryCreateJunction(string link, string target) => LinkMaker.TryLink(link, target);
}
