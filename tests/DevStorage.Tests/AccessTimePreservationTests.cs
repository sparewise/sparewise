using DevStorage.Core.Analysis;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>
/// Nothing in this tool may disturb a last-access time, because it reports that
/// timestamp as "last used".
///
/// This was fixed once in FileIdentityProbe and then reintroduced months later
/// by the duplicate finder, which hashed files with File.OpenRead. On a real
/// machine it turned "Ollama models, used 5 months ago" into "used today" and
/// destroyed the evidence permanently. Every component that opens a file is
/// covered here, so the next one to be added fails rather than silently
/// repeating it.
/// </summary>
public sealed class AccessTimePreservationTests
{
    private static readonly DateTime LongAgo = new(2024, 3, 1, 9, 0, 0, DateTimeKind.Utc);

    private static string WriteAged(string path, int bytes, int seed = 1)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var content = new byte[bytes];
        new Random(seed).NextBytes(content);
        File.WriteAllBytes(path, content);

        File.SetLastAccessTimeUtc(path, LongAgo);
        return path;
    }

    [Fact]
    public void The_helper_reads_content_without_touching_the_access_time()
    {
        using var sandbox = new SandboxDirectory();
        var path = WriteAged(Path.Combine(sandbox.Root, "file.bin"), 4096);

        using (var stream = AccessTimePreservingFile.OpenRead(path))
        {
            var buffer = new byte[4096];
            Assert.Equal(4096, stream.Read(buffer));
        }

        Assert.Equal(LongAgo, File.GetLastAccessTimeUtc(path));
    }

    [Fact]
    public void Reading_leaves_the_modified_time_alone()
    {
        // Putting the access time back on macOS and Linux means setting file
        // times. The modified time must come out exactly as it went in.
        using var sandbox = new SandboxDirectory();
        var path = WriteAged(Path.Combine(sandbox.Root, "file.bin"), 4096);
        var modified = new DateTime(2023, 11, 5, 8, 30, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, modified);
        File.SetLastAccessTimeUtc(path, LongAgo);

        using (var stream = AccessTimePreservingFile.OpenRead(path))
            stream.ReadExactly(new byte[4096]);

        Assert.Equal(modified, File.GetLastWriteTimeUtc(path));
        Assert.Equal(LongAgo, File.GetLastAccessTimeUtc(path));
    }

    [Fact]
    public async Task Async_disposal_also_leaves_the_access_time_alone()
    {
        using var sandbox = new SandboxDirectory();
        var path = WriteAged(Path.Combine(sandbox.Root, "file.bin"), 4096);

        await using (var stream = AccessTimePreservingFile.OpenRead(path))
            await stream.ReadExactlyAsync(new byte[4096]);

        Assert.Equal(LongAgo, File.GetLastAccessTimeUtc(path));
    }

    [Fact]
    public async Task The_duplicate_finder_does_not_disturb_model_files()
    {
        // The exact regression: hashing two identical large files to compare
        // them marked both as used today.
        using var sandbox = new SandboxDirectory();
        var size = (int)DuplicateFinder.MinimumSizeBytes + 2048;

        var first = WriteAged(Path.Combine(sandbox.Root, "ollama", "weights.bin"), size, seed: 4);
        var second = WriteAged(Path.Combine(sandbox.Root, "lmstudio", "weights.bin"), size, seed: 4);

        var sets = await new DuplicateFinder().FindAsync([sandbox.Root]);

        Assert.Single(sets); // it really did compare them
        Assert.Equal(LongAgo, File.GetLastAccessTimeUtc(first));
        Assert.Equal(LongAgo, File.GetLastAccessTimeUtc(second));
    }

    [Fact]
    public async Task The_node_analyser_does_not_disturb_package_manifests()
    {
        using var sandbox = new SandboxDirectory();

        var manifest = Path.Combine(sandbox.Root, "app", "node_modules", "lodash", "package.json");
        Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
        File.WriteAllText(manifest, """{"name":"lodash","version":"4.17.21"}""");
        File.SetLastAccessTimeUtc(manifest, LongAgo);

        await new NodeModulesAnalyzer().AnalyseAsync(
        [
            new ProjectArtifact
            {
                ProjectPath = Path.Combine(sandbox.Root, "app"),
                ArtifactPath = Path.Combine(sandbox.Root, "app", "node_modules"),
                ArtifactKind = "node_modules",
                SizeBytes = 0
            }
        ]);

        Assert.Equal(LongAgo, File.GetLastAccessTimeUtc(manifest));
    }

    [Fact]
    public async Task The_python_analyser_does_not_disturb_record_files()
    {
        using var sandbox = new SandboxDirectory();

        var record = Path.Combine(
            sandbox.Root, "app", "venv", "Lib", "site-packages", "numpy-1.26.4.dist-info", "RECORD");

        Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        File.WriteAllLines(record, ["numpy/__init__.py,sha256=x,5000"]);
        File.SetLastAccessTimeUtc(record, LongAgo);

        await new PythonEnvironmentAnalyzer().AnalyseAsync(
        [
            new ProjectArtifact
            {
                ProjectPath = Path.Combine(sandbox.Root, "app"),
                ArtifactPath = Path.Combine(sandbox.Root, "app", "venv"),
                ArtifactKind = "venv",
                SizeBytes = 0
            }
        ]);

        Assert.Equal(LongAgo, File.GetLastAccessTimeUtc(record));
    }

    [Fact]
    public async Task A_full_scan_of_a_tree_does_not_disturb_anything_in_it()
    {
        using var sandbox = new SandboxDirectory();
        var big = WriteAged(
            Path.Combine(sandbox.Root, "models", "weights.bin"),
            (int)DirectorySizer.ProbeThresholdBytes + 4096);

        await new DirectorySizer().MeasureAsync(sandbox.Root);

        Assert.Equal(LongAgo, File.GetLastAccessTimeUtc(big));
    }

    [Fact]
    public void No_component_outside_the_helper_opens_files_for_reading()
    {
        // A source check rather than a behaviour one, because the fault is
        // reintroduced by writing new code, not by the existing code changing.
        var coreRoot = FindCoreSource();
        if (coreRoot is null) return; // sources not alongside the test binaries

        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(coreRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (Path.GetFileName(file) == "AccessTimePreservingFile.cs") continue;
            if (Path.GetFileName(file) == "FileIdentityProbe.cs") continue; // freezes it itself
            if (Path.GetFileName(file) == "OwnDataFile.cs") continue;       // only the tool's own files
            if (Path.GetFileName(file) == "FolderTreeFile.cs") continue;    // only the tool's own saved maps

            var text = File.ReadAllText(file);

            if (text.Contains(".OpenRead(", StringComparison.Ordinal) &&
                !text.Contains("AccessTimePreservingFile.OpenRead", StringComparison.Ordinal))
            {
                offenders.Add(Path.GetFileName(file));
            }

            if (text.Contains("File.ReadAllBytes(", StringComparison.Ordinal) ||
                text.Contains("File.ReadLines(", StringComparison.Ordinal) ||
                text.Contains("File.ReadAllText(", StringComparison.Ordinal))
            {
                offenders.Add(Path.GetFileName(file));
            }
        }

        Assert.True(
            offenders.Count == 0,
            "These read files without preserving the access time, which is the signal this tool " +
            $"reports as 'last used': {string.Join(", ", offenders.Distinct())}");
    }

    private static string? FindCoreSource()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "src", "DevStorage.Core");
            if (Directory.Exists(candidate)) return candidate;

            directory = directory.Parent;
        }

        return null;
    }
}
