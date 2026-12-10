using System.Text.Json;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

/// <summary>One package version held by more than one project.</summary>
public sealed record DuplicatePackage
{
    public required string Name { get; init; }
    public required string Version { get; init; }
    public required int Copies { get; init; }
    public required long BytesPerCopy { get; init; }

    /// <summary>What one shared copy instead of many would save.</summary>
    public long RecoverableBytes => BytesPerCopy * (Copies - 1);
}

public sealed record NodeModulesReport
{
    public required int ProjectsExamined { get; init; }
    public required long TotalBytes { get; init; }
    public required IReadOnlyList<DuplicatePackage> Duplicates { get; init; }

    public long RecoverableBytes => Duplicates.Sum(d => d.RecoverableBytes);

    /// <summary>node_modules folders pnpm manages (a .pnpm store inside): already one copy, so not counted.</summary>
    public int AlreadyShared { get; init; }
}

/// <summary>
/// Measures how much of a machine's node_modules is the same package installed
/// again and again.
///
/// This is the waste pnpm was built to remove: it keeps one copy of each package
/// version in a store and hard-links it into each project. Nobody tells you what
/// that would be worth on your own disk, which makes the decision to switch a
/// guess.
///
/// Identity is name plus version read from each package's own package.json, not
/// a content hash. Hashing hundreds of thousands of small files to answer this
/// would cost far more than the answer is worth, and two installs of the same
/// published version are the same bytes in every case that matters here.
/// </summary>
public sealed class NodeModulesAnalyzer
{
    private readonly IDirectorySizer _sizer;

    public NodeModulesAnalyzer(IDirectorySizer? sizer = null) =>
        _sizer = sizer ?? new DirectorySizer();

    public async Task<NodeModulesReport> AnalyseAsync(
        IReadOnlyList<ProjectArtifact> artifacts,
        IProgress<ScanProgress>? progress = null,
        CancellationToken ct = default)
    {
        var all = artifacts
            .Where(a => a.ArtifactKind.Equals("node_modules", StringComparison.OrdinalIgnoreCase))
            .ToList();
        // pnpm hard-links one store into each project: those files are already shared.
        var nodeModules = all.Where(a => !Directory.Exists(Path.Combine(a.ArtifactPath, ".pnpm"))).ToList();

        // name@version -> the folder of each copy seen; only versions found more than once are measured.
        var copies = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var completed = 0;

        foreach (var artifact in nodeModules)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new ScanProgress(artifact.ProjectPath, completed++, nodeModules.Count));

            // Each package's package.json is a separate small read: several at a time, as the measuring below does
            // (one after another this was most of a 2.8-minute run on a developer's projects folder).
            var packages = EnumeratePackages(artifact.ArtifactPath, ct).ToList();
            var versions = new string?[packages.Count];
            Parallel.For(0, packages.Count, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
                i => versions[i] = ReadVersion(packages[i]));

            for (var i = 0; i < packages.Count; i++)
            {
                var package = packages[i];
                if (versions[i] is not { } version) continue;

                // Scoped packages keep their scope: @types/node is not the package called node.
                var parent = Path.GetFileName(Path.GetDirectoryName(package)) ?? "";
                var name = parent.StartsWith('@') ? parent + "/" + Path.GetFileName(package) : Path.GetFileName(package);
                var key = $"{name}@{version}";

                if (!copies.TryGetValue(key, out var paths)) copies[key] = paths = [];
                paths.Add(package);
            }
        }

        // Every copy of every repeated package is its own small folder, often thousands of them: measured one at a
        // time this took over four minutes on a developer's projects folder. Several at a time, each listing waits on
        // the disk rather than the processor.
        var repeated = copies.Where(c => c.Value.Count >= 2).ToList();
        var measured = new System.Collections.Concurrent.ConcurrentDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        await Parallel.ForEachAsync(repeated.SelectMany(c => c.Value),
            new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
            async (path, token) => measured[path] = (await _sizer.MeasureAsync(path, token).ConfigureAwait(false)).SizeBytes)
            .ConfigureAwait(false);

        var duplicates = new List<DuplicatePackage>();
        foreach (var (key, paths) in repeated)
        {
            var sizes = paths.Select(p => measured[p]).ToList();
            var at = key.LastIndexOf('@');
            duplicates.Add(new DuplicatePackage
            {
                Name = key[..at],
                Version = key[(at + 1)..],
                Copies = paths.Count,

                // The smallest copy, so the saving is never overstated: an
                // install can carry extra build output the others lack.
                BytesPerCopy = sizes.Min()
            });
        }

        return new NodeModulesReport
        {
            ProjectsExamined = nodeModules.Count,
            TotalBytes = nodeModules.Sum(a => a.SizeBytes),
            Duplicates = duplicates.Where(d => d.RecoverableBytes > 0).OrderByDescending(d => d.RecoverableBytes).ToList(),
            AlreadyShared = all.Count - nodeModules.Count
        };
    }

    /// <summary>
    /// Top-level packages only, including scoped ones. Nested node_modules are
    /// left alone: they are the duplication rather than a separate instance of
    /// it, and counting them would double the figure.
    /// </summary>
    private static IEnumerable<string> EnumeratePackages(string nodeModulesPath, CancellationToken ct)
    {
        List<DirectoryInfo> entries;

        try
        {
            entries = new DirectoryInfo(nodeModulesPath).EnumerateDirectories().ToList();
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            yield break;
        }

        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();

            if (entry.Name.StartsWith('.')) continue;

            if (entry.Name.StartsWith('@'))
            {
                List<DirectoryInfo> scoped;

                try
                {
                    scoped = entry.EnumerateDirectories().ToList();
                }
                catch (Exception ex) when (IsExpected(ex))
                {
                    continue;
                }

                foreach (var inner in scoped) yield return inner.FullName;
                continue;
            }

            yield return entry.FullName;
        }
    }

    private static string? ReadVersion(string packagePath)
    {
        try
        {
            var manifest = Path.Combine(packagePath, "package.json");
            if (!File.Exists(manifest)) return null;

            // Read without disturbing the access time. Reading a file normally
            // updates it, and this tool reports that timestamp as "last used".
            using var stream = AccessTimePreservingFile.OpenRead(manifest);
            using var document = JsonDocument.Parse(stream);

            return document.RootElement.TryGetProperty("version", out var version)
                ? version.GetString()
                : null;
        }
        catch (Exception ex) when (IsExpected(ex) || ex is JsonException)
        {
            return null;
        }
    }

    private static bool IsExpected(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException;
}
