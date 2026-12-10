using System.Globalization;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

public sealed record DuplicateDistribution
{
    public required string Name { get; init; }
    public required string Version { get; init; }
    public required int Copies { get; init; }
    public required long BytesPerCopy { get; init; }

    public long RecoverableBytes => BytesPerCopy * (Copies - 1);
}

public sealed record PythonEnvironmentReport
{
    public required int EnvironmentsExamined { get; init; }
    public required IReadOnlyList<DuplicateDistribution> Duplicates { get; init; }

    public long RecoverableBytes => Duplicates.Sum(d => d.RecoverableBytes);

    /// <summary>Environments uv made (links to one copy in its cache): already shared, so not counted.</summary>
    public int AlreadyShared { get; init; }
}

/// <summary>
/// The node_modules problem in Python: every virtual environment installs its
/// own copy of every dependency, so a machine with a dozen projects holds a
/// dozen copies of numpy, torch or pandas.
///
/// Torch in particular is a two gigabyte install, and someone with six
/// environments is carrying twelve gigabytes of it. Nothing tells them.
///
/// Sizes come from each distribution's RECORD file, which lists every installed
/// file with its length. Reading one small text file per package is far cheaper
/// than walking the tree, and it also attributes shared directories correctly:
/// site-packages holds many distributions side by side, so measuring folders
/// would need a mapping from distribution to folder that does not reliably
/// exist.
/// </summary>
public sealed class PythonEnvironmentAnalyzer
{
    private static readonly string[] EnvironmentKinds = ["venv", ".venv"];

    public Task<PythonEnvironmentReport> AnalyseAsync(
        IReadOnlyList<ProjectArtifact> artifacts,
        IProgress<ScanProgress>? progress = null,
        CancellationToken ct = default) =>
        Task.Run(() => Analyse(artifacts, progress, ct), ct);

    private static PythonEnvironmentReport Analyse(
        IReadOnlyList<ProjectArtifact> artifacts,
        IProgress<ScanProgress>? progress,
        CancellationToken ct)
    {
        var all = artifacts
            .Where(a => EnvironmentKinds.Contains(a.ArtifactKind, StringComparer.OrdinalIgnoreCase))
            .ToList();
        // uv links one copy from its cache into every environment it makes: those are already shared.
        var environments = all.Where(a => !MadeByUv(a.ArtifactPath)).ToList();

        var copies = new Dictionary<string, List<long>>(StringComparer.OrdinalIgnoreCase);
        var completed = 0;

        foreach (var environment in environments)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new ScanProgress(environment.ProjectPath, completed++, environments.Count));

            foreach (var sitePackages in FindSitePackages(environment.ArtifactPath, ct))
            {
                foreach (var distInfo in EnumerateDistInfo(sitePackages, ct))
                {
                    ct.ThrowIfCancellationRequested();

                    var (name, version) = ParseDistInfoName(Path.GetFileName(distInfo));
                    if (name is null || version is null) continue;

                    var size = InstalledBytes(distInfo);
                    if (size <= 0) continue;

                    var key = $"{name}@{version}";

                    if (!copies.TryGetValue(key, out var sizes)) copies[key] = sizes = [];
                    sizes.Add(size);
                }
            }
        }

        var duplicates = copies
            .Where(pair => pair.Value.Count > 1)
            .Select(pair =>
            {
                var at = pair.Key.LastIndexOf('@');

                return new DuplicateDistribution
                {
                    Name = pair.Key[..at],
                    Version = pair.Key[(at + 1)..],
                    Copies = pair.Value.Count,
                    BytesPerCopy = pair.Value.Min()
                };
            })
            .Where(d => d.RecoverableBytes > 0)
            .OrderByDescending(d => d.RecoverableBytes)
            .ToList();

        return new PythonEnvironmentReport
        {
            EnvironmentsExamined = environments.Count,
            Duplicates = duplicates,
            AlreadyShared = all.Count - environments.Count
        };
    }

    /// <summary>uv writes "uv = version" into the pyvenv.cfg of environments it creates.</summary>
    private static bool MadeByUv(string environment)
    {
        try
        {
            var cfg = Path.Combine(environment, "pyvenv.cfg");
            if (!File.Exists(cfg)) return false;
            using var stream = AccessTimePreservingFile.OpenRead(cfg);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
                if (line.TrimStart().StartsWith("uv", StringComparison.OrdinalIgnoreCase) && line.Contains('=')) return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return false;
    }

    /// <summary>Lib\site-packages on Windows, lib/pythonX.Y/site-packages elsewhere.</summary>
    private static IEnumerable<string> FindSitePackages(string environmentPath, CancellationToken ct)
    {
        var windows = Path.Combine(environmentPath, "Lib", "site-packages");
        if (Directory.Exists(windows)) yield return windows;

        var lib = Path.Combine(environmentPath, "lib");
        if (!Directory.Exists(lib)) yield break;

        List<string> pythonDirectories;

        try
        {
            pythonDirectories = Directory.EnumerateDirectories(lib).ToList();
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            yield break;
        }

        foreach (var directory in pythonDirectories)
        {
            ct.ThrowIfCancellationRequested();

            var candidate = Path.Combine(directory, "site-packages");
            if (Directory.Exists(candidate)) yield return candidate;
        }
    }

    private static IEnumerable<string> EnumerateDistInfo(string sitePackages, CancellationToken ct)
    {
        List<string> directories;

        try
        {
            directories = Directory.EnumerateDirectories(sitePackages, "*.dist-info").ToList();
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            yield break;
        }

        foreach (var directory in directories)
        {
            ct.ThrowIfCancellationRequested();
            yield return directory;
        }
    }

    /// <summary>"numpy-1.26.4.dist-info" becomes numpy and 1.26.4.</summary>
    private static (string? Name, string? Version) ParseDistInfoName(string directoryName)
    {
        const string suffix = ".dist-info";

        if (!directoryName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return (null, null);

        var stem = directoryName[..^suffix.Length];
        var separator = stem.LastIndexOf('-');

        return separator <= 0
            ? (null, null)
            : (stem[..separator], stem[(separator + 1)..]);
    }

    /// <summary>
    /// Sums the size column of RECORD, which lists every file the distribution
    /// installed. Rows without a size are directories or generated entries and
    /// contribute nothing.
    /// </summary>
    private static long InstalledBytes(string distInfoPath)
    {
        var record = Path.Combine(distInfoPath, "RECORD");

        try
        {
            if (!File.Exists(record)) return 0;

            long total = 0;

            // Read without disturbing the access time; see AccessTimePreservingFile.
            using var stream = AccessTimePreservingFile.OpenRead(record);
            using var reader = new StreamReader(stream);

            while (reader.ReadLine() is { } line)
            {
                var lastComma = line.LastIndexOf(',');
                if (lastComma < 0 || lastComma == line.Length - 1) continue;

                if (long.TryParse(
                        line.AsSpan(lastComma + 1), NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out var size))
                {
                    total += size;
                }
            }

            return total;
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return 0;
        }
    }

    private static bool IsExpected(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException;
}
