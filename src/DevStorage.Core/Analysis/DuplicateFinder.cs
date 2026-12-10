using System.Security.Cryptography;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

/// <summary>Identical content found in more than one place.</summary>
public sealed record DuplicateSet
{
    public required long SizeBytes { get; init; }
    public required IReadOnlyList<string> Paths { get; init; }

    /// <summary>What would be freed by keeping one copy.</summary>
    public long RecoverableBytes => SizeBytes * (Paths.Count - 1);
}

public interface IDuplicateFinder
{
    Task<IReadOnlyList<DuplicateSet>> FindAsync(
        IReadOnlyList<string> roots,
        IProgress<ScanProgress>? progress = null,
        CancellationToken ct = default);
}

/// <summary>
/// Finds byte-identical files across several directories.
///
/// The case this exists for: Ollama, LM Studio, llama.cpp and Hugging Face each
/// keep their own copy of a model. Pull the same weights through two of them and
/// there is 8 GB duplicated that no per-location size will ever reveal, because
/// each location is individually correct.
///
/// Three passes, cheapest first, because hashing tens of gigabytes to discover
/// nothing is the obvious way to make this useless:
///   1. group by exact size — most files are alone and stop here
///   2. hash the first and last 256 KB — separates same-size, different-content
///   3. hash in full — only for what survives, and only to avoid claiming two
///      files are identical when they are not
/// </summary>
public sealed class DuplicateFinder : IDuplicateFinder
{
    /// <summary>
    /// Below this, a duplicate is not worth the syscalls. Model weights and
    /// browser binaries are the target; a thousand identical 2 KB licence files
    /// are noise.
    /// </summary>
    public const long MinimumSizeBytes = 32L * 1024 * 1024;

    private const int EdgeBytes = 256 * 1024;

    private readonly long _minimumBytes;

    /// <param name="minimumBytes">Smallest file compared. Models and media use the default; a
    /// person's own folders use a smaller one, where 5 MB photos add up.</param>
    public DuplicateFinder(long minimumBytes = MinimumSizeBytes) => _minimumBytes = Math.Max(1, minimumBytes);

    public async Task<IReadOnlyList<DuplicateSet>> FindAsync(
        IReadOnlyList<string> roots,
        IProgress<ScanProgress>? progress = null,
        CancellationToken ct = default)
    {
        var candidates = new List<FileInfo>();

        foreach (var root in roots.Where(Directory.Exists))
        {
            ct.ThrowIfCancellationRequested();
            candidates.AddRange(EnumerateLargeFiles(root, _minimumBytes, ct));
        }

        // Pass 1: size. A file with a unique length cannot have a twin.
        var bySize = candidates
            .GroupBy(file => file.Length)
            .Where(group => group.Count() > 1)
            .ToList();

        var sets = new List<DuplicateSet>();
        var examined = 0;

        foreach (var sizeGroup in bySize)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report(new ScanProgress("Comparing files", examined++, bySize.Count));

            // Pass 2: edges. Two different model files of identical length are
            // rare; two that also share their first and last 256 KB are rarer.
            var byEdges = new Dictionary<string, List<FileInfo>>();

            foreach (var file in sizeGroup)
            {
                var edge = await HashEdgesAsync(file, ct).ConfigureAwait(false);
                if (edge is null) continue;

                if (!byEdges.TryGetValue(edge, out var bucket))
                    byEdges[edge] = bucket = [];

                bucket.Add(file);
            }

            foreach (var bucket in byEdges.Values.Where(b => b.Count > 1))
            {
                // Pass 3: full content. Everything before this is a filter; only
                // this justifies telling someone two files are the same.
                var byContent = new Dictionary<string, List<FileInfo>>();

                foreach (var file in bucket)
                {
                    var hash = await HashFullAsync(file, ct).ConfigureAwait(false);
                    if (hash is null) continue;

                    if (!byContent.TryGetValue(hash, out var group))
                        byContent[hash] = group = [];

                    group.Add(file);
                }

                sets.AddRange(byContent.Values
                    .Select(OneLinkPerFile)
                    .Where(group => group.Count > 1)
                    .Select(group => new DuplicateSet
                    {
                        SizeBytes = group[0].Length,
                        Paths = group.Select(f => f.FullName).Order().ToList()
                    }));
            }
        }

        return sets.OrderByDescending(set => set.RecoverableBytes).ToList();
    }

    /// <summary>
    /// Hard links are one file under two names: deleting one frees nothing, so
    /// they must never be offered as a duplicate. Keeps one name per file.
    /// </summary>
    private static List<FileInfo> OneLinkPerFile(List<FileInfo> group)
    {
        var seen = new HashSet<(uint, ulong)>();
        var kept = new List<FileInfo>();
        foreach (var file in group)
        {
            if (FileIdentityProbe.TryProbe(file.FullName, out var id) && id.LinkCount > 1 && !seen.Add(id.Identity)) continue;
            kept.Add(file);
        }
        return kept;
    }

    private static IEnumerable<FileInfo> EnumerateLargeFiles(string root, long minimumBytes, CancellationToken ct)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            // Links are skipped, and so are cloud-only files (OneDrive and similar
            // "files on demand"): reading one to hash it would make Windows download it.
            AttributesToSkip = FileAttributes.ReparsePoint | CloudPlaceholder.Attributes
        };

        IEnumerable<FileInfo> files;

        try
        {
            files = new DirectoryInfo(root).EnumerateFiles("*", options);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            yield break;
        }

        using var enumerator = files.GetEnumerator();

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            FileInfo current;

            try
            {
                if (!enumerator.MoveNext()) break;
                current = enumerator.Current;

                if (current.Length < minimumBytes) continue;
            }
            catch (Exception ex) when (IsExpected(ex))
            {
                break;
            }

            yield return current;
        }
    }

    private static async Task<string?> HashEdgesAsync(FileInfo file, CancellationToken ct)
    {
        try
        {
            await using var stream = AccessTimePreservingFile.OpenRead(file.FullName);
            using var sha = SHA256.Create();

            var buffer = new byte[EdgeBytes];

            var read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            sha.TransformBlock(buffer, 0, read, null, 0);

            if (file.Length > EdgeBytes * 2L)
            {
                stream.Seek(-EdgeBytes, SeekOrigin.End);
                read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false);
            }

            sha.TransformFinalBlock(buffer, 0, read);

            return Convert.ToHexString(sha.Hash!);
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return null;
        }
    }

    private static async Task<string?> HashFullAsync(FileInfo file, CancellationToken ct)
    {
        try
        {
            await using var stream = AccessTimePreservingFile.OpenRead(file.FullName);
            using var sha = SHA256.Create();

            return Convert.ToHexString(await sha.ComputeHashAsync(stream, ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (IsExpected(ex))
        {
            return null;
        }
    }

    private static bool IsExpected(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException;
}
