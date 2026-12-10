using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>
/// All files are created inside a sandbox and deleted with it. The finder only
/// ever reads.
/// </summary>
public sealed class DuplicateFinderTests
{
    private readonly DuplicateFinder _finder = new();

    private static readonly int Large = (int)DuplicateFinder.MinimumSizeBytes + 4096;

    /// <summary>Deterministic content, so two files with the same seed match.</summary>
    private static string WriteFile(SandboxDirectory sandbox, string relativePath, int size, int seed)
    {
        var path = Path.Combine(sandbox.Root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        File.WriteAllBytes(path, bytes);

        return path;
    }

    [Fact]
    public async Task Finds_the_same_model_stored_by_two_tools()
    {
        using var sandbox = new SandboxDirectory();
        WriteFile(sandbox, Path.Combine("ollama", "weights.bin"), Large, seed: 1);
        WriteFile(sandbox, Path.Combine("lmstudio", "weights.bin"), Large, seed: 1);

        var sets = await _finder.FindAsync([sandbox.Root]);

        var set = Assert.Single(sets);
        Assert.Equal(2, set.Paths.Count);
        Assert.Equal(Large, set.SizeBytes);

        // Keeping one copy is what is actually recoverable.
        Assert.Equal(Large, set.RecoverableBytes);
    }

    [Fact]
    public async Task Same_size_but_different_content_is_not_a_duplicate()
    {
        // The case the edge and full hashes exist to catch. Two model files of
        // identical length are common; claiming they are the same would be a
        // very expensive mistake.
        using var sandbox = new SandboxDirectory();
        WriteFile(sandbox, "a.bin", Large, seed: 1);
        WriteFile(sandbox, "b.bin", Large, seed: 2);

        Assert.Empty(await _finder.FindAsync([sandbox.Root]));
    }

    [Fact]
    public async Task Files_differing_only_in_the_middle_are_not_duplicates()
    {
        // Edge hashing alone would call these identical, which is why the third
        // pass reads the whole file.
        using var sandbox = new SandboxDirectory();
        var first = WriteFile(sandbox, "a.bin", Large, seed: 7);
        var second = WriteFile(sandbox, "b.bin", Large, seed: 7);

        using (var stream = new FileStream(second, FileMode.Open, FileAccess.Write))
        {
            stream.Seek(Large / 2, SeekOrigin.Begin);
            stream.WriteByte(0xFF);
        }

        Assert.Empty(await _finder.FindAsync([sandbox.Root]));
    }

    [Fact]
    public async Task Small_duplicates_are_ignored()
    {
        // A thousand identical licence files are noise, not a finding.
        using var sandbox = new SandboxDirectory();
        WriteFile(sandbox, "a.txt", 4096, seed: 3);
        WriteFile(sandbox, "b.txt", 4096, seed: 3);

        Assert.Empty(await _finder.FindAsync([sandbox.Root]));
    }

    [Fact]
    public async Task Three_copies_report_two_as_recoverable()
    {
        using var sandbox = new SandboxDirectory();
        WriteFile(sandbox, "one.bin", Large, seed: 5);
        WriteFile(sandbox, "two.bin", Large, seed: 5);
        WriteFile(sandbox, "three.bin", Large, seed: 5);

        var set = Assert.Single(await _finder.FindAsync([sandbox.Root]));

        Assert.Equal(3, set.Paths.Count);
        Assert.Equal(Large * 2L, set.RecoverableBytes);
    }

    [Fact]
    public async Task Searches_across_several_roots()
    {
        using var sandbox = new SandboxDirectory();
        var first = sandbox.CreateDirectory("toolA");
        var second = sandbox.CreateDirectory("toolB");

        WriteFile(sandbox, Path.Combine("toolA", "m.bin"), Large, seed: 9);
        WriteFile(sandbox, Path.Combine("toolB", "m.bin"), Large, seed: 9);

        Assert.Single(await _finder.FindAsync([first, second]));
    }

    [Fact]
    public async Task A_missing_root_is_skipped_rather_than_fatal()
    {
        using var sandbox = new SandboxDirectory();
        WriteFile(sandbox, "a.bin", Large, seed: 4);
        WriteFile(sandbox, "b.bin", Large, seed: 4);

        var sets = await _finder.FindAsync(
            [sandbox.Root, Path.Combine(sandbox.Root, "does-not-exist")]);

        Assert.Single(sets);
    }

    [Fact]
    public async Task Honours_cancellation()
    {
        using var sandbox = new SandboxDirectory();
        WriteFile(sandbox, "a.bin", Large, seed: 6);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _finder.FindAsync([sandbox.Root], null, cts.Token));
    }

    [Fact]
    public async Task Finding_duplicates_changes_nothing_on_disk()
    {
        using var sandbox = new SandboxDirectory();
        WriteFile(sandbox, "a.bin", Large, seed: 8);
        WriteFile(sandbox, "b.bin", Large, seed: 8);

        var before = Directory.GetFiles(sandbox.Root, "*", SearchOption.AllDirectories)
            .Select(f => (f, new FileInfo(f).Length, File.GetLastWriteTimeUtc(f)))
            .Order().ToList();

        await _finder.FindAsync([sandbox.Root]);

        var after = Directory.GetFiles(sandbox.Root, "*", SearchOption.AllDirectories)
            .Select(f => (f, new FileInfo(f).Length, File.GetLastWriteTimeUtc(f)))
            .Order().ToList();

        Assert.Equal(before, after);
    }
}
