using System.Text.Json;

namespace DevStorage.Core.Analysis;

public sealed record LocalModel(string Tool, string Name, long Bytes, DateTime? LastUsedUtc, string RemoveCommand)
{
    /// <summary>Older versions of the model kept beside the current one (Hugging Face keeps every revision downloaded).</summary>
    public int OldVersions { get; init; }

    /// <summary>Bytes only those older versions use; removing them leaves the current version whole.</summary>
    public long OldVersionsBytes { get; init; }

    /// <summary>Other models stored in the same files (Ollama tags of one model); empty when none.</summary>
    public IReadOnlyList<string> SharedWith { get; init; } = [];

    /// <summary>What removing only this model frees: less than <see cref="LocalModel.Bytes"/> when it shares files.</summary>
    public long? FreedIfRemovedBytes { get; init; }

    /// <summary>
    /// Other tools that keep a byte-identical copy of this model's main file ("LM Studio: publisher/repo"),
    /// and how many bytes that copy takes. Empty when none was found.
    /// </summary>
    public IReadOnlyList<string> AlsoIn { get; init; } = [];

    /// <summary>The model's own folder when removing it removes exactly this model (Hugging Face, LM Studio); null for Ollama, whose files are shared.</summary>
    public string? Folder { get; init; }
    public long DuplicateBytes { get; init; }
}

/// <summary>One file a tool keeps for a model: its size, and its SHA-256 when the tool's own file name gives it.</summary>
internal sealed record ModelFile(string Tool, string Model, string Path, long Bytes, string? Sha256);

/// <summary>
/// Local AI models one by one (Ollama, Hugging Face), with when each was last
/// loaded and the tool's own command to remove it.
///
/// "Last used" is the access time of the model's largest file, the weights,
/// which is read whenever the model loads. Reading metadata does not change it.
/// Where the system does not record access times, the caller says the dates
/// are modification dates instead. Nothing is removed here; the commands are
/// the tools' own.
/// </summary>
public static class ModelInventory
{
    public static IReadOnlyList<LocalModel> Analyse(string? ollamaModels = null, string? huggingFaceHub = null,
        IReadOnlyList<string>? lmStudioModels = null)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var models = new List<LocalModel>();
        var ollamaRoot = ollamaModels
            ?? (Environment.GetEnvironmentVariable("OLLAMA_MODELS") is { Length: > 0 } custom ? custom : Path.Combine(home, ".ollama", "models"));
        var hubRoot = huggingFaceHub ?? Path.Combine(home, ".cache", "huggingface", "hub");
        // LM Studio 0.3 keeps models in ~/.lmstudio/models; earlier versions in ~/.cache/lm-studio/models.
        var lmRoots = lmStudioModels ?? [Path.Combine(home, ".lmstudio", "models"), Path.Combine(home, ".cache", "lm-studio", "models")];

        models.AddRange(Ollama(ollamaRoot));
        models.AddRange(HuggingFace(hubRoot));
        models.AddRange(LmStudio(lmRoots));

        var files = OllamaFiles(ollamaRoot).Concat(HuggingFaceFiles(hubRoot)).Concat(LmStudioFiles(lmRoots)).ToList();
        return WithDuplicates(models, files).OrderByDescending(m => m.Bytes).ToList();
    }

    /// <summary>Files under this size are configs and tokenizers, not weights: never worth comparing.</summary>
    internal const long DuplicateMinimumBytes = 256L * 1024 * 1024;

    /// <summary>
    /// The same weights kept by two tools (pulled in Ollama and downloaded in LM Studio, say). Ollama and
    /// Hugging Face name their files by SHA-256, so those compare for free; any other file is hashed only
    /// when its size equals another tool's file exactly, read without changing its last-used date.
    /// </summary>
    internal static IEnumerable<LocalModel> WithDuplicates(IReadOnlyList<LocalModel> models, IReadOnlyList<ModelFile> files,
        long minimumBytes = DuplicateMinimumBytes)
    {
        var big = files.Where(f => f.Bytes >= minimumBytes).ToList();
        var sizesInTwoTools = big.GroupBy(f => f.Bytes).Where(g => g.Select(f => f.Tool).Distinct().Count() > 1)
            .Select(g => g.Key).ToHashSet();
        if (sizesInTwoTools.Count == 0) return models;

        var hashed = big.Where(f => sizesInTwoTools.Contains(f.Bytes))
            .Select(f => f with { Sha256 = f.Sha256 ?? Sha256Of(f.Path) })
            .Where(f => f.Sha256 is not null)
            .ToList();

        var copies = hashed.GroupBy(f => (f.Bytes, f.Sha256)).Where(g => g.Select(f => f.Tool).Distinct().Count() > 1).ToList();
        return models.Select(m =>
        {
            var mine = copies.Where(g => g.Any(f => f.Tool == m.Tool && f.Model == m.Name)).ToList();
            if (mine.Count == 0) return m;
            var others = mine.SelectMany(g => g.Where(f => !(f.Tool == m.Tool && f.Model == m.Name)))
                .Select(f => $"{f.Tool}: {f.Model}").Distinct().OrderBy(s => s).ToList();
            return m with { AlsoIn = others, DuplicateBytes = mine.Sum(g => g.Key.Bytes) };
        });
    }

    internal static string? Sha256Of(string path)
    {
        try
        {
            using var stream = Scanning.AccessTimePreservingFile.OpenRead(path);
            return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).ToLowerInvariant();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Ollama blobs are named sha256-HEX: the name is the hash.</summary>
    internal static IEnumerable<ModelFile> OllamaFiles(string modelsRoot)
    {
        foreach (var (name, blobs, _, _) in OllamaManifests(modelsRoot))
            foreach (var (path, bytes) in blobs)
            {
                var file = Path.GetFileName(path);
                yield return new ModelFile("Ollama", name, path, bytes,
                    file.StartsWith("sha256-", StringComparison.OrdinalIgnoreCase) ? file["sha256-".Length..].ToLowerInvariant() : null);
            }
    }

    /// <summary>Hugging Face keeps large files in blobs/ named by their SHA-256; copies in snapshots/ are hashed if needed.</summary>
    internal static IEnumerable<ModelFile> HuggingFaceFiles(string hub)
    {
        if (!Directory.Exists(hub)) yield break;
        foreach (var repo in SafeDirectories(hub).Where(d => Path.GetFileName(d).StartsWith("models--", StringComparison.Ordinal)))
        {
            var name = Path.GetFileName(repo)["models--".Length..].Replace("--", "/");
            foreach (var path in SafeFiles(repo))
            {
                var info = new FileInfo(path);
                var inBlobs = string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "blobs", StringComparison.OrdinalIgnoreCase);
                var fileName = Path.GetFileName(path);
                yield return new ModelFile("Hugging Face", name, path, info.Length,
                    inBlobs && fileName.Length == 64 && fileName.All(Uri.IsHexDigit) ? fileName.ToLowerInvariant() : null);
            }
        }
    }

    /// <summary>
    /// LM Studio models: publisher/model folders holding .gguf files. LM Studio has no command to remove
    /// one; it is removed in its own My Models screen, which is what the route says.
    /// </summary>
    internal static IEnumerable<LocalModel> LmStudio(IEnumerable<string> roots)
    {
        foreach (var (name, files) in LmStudioModels(roots))
        {
            var weights = files.MaxBy(f => f.Length)!;
            yield return new LocalModel("LM Studio", name, files.Sum(f => f.Length),
                Latest(weights.LastAccessTimeUtc, weights.LastWriteTimeUtc), "LM Studio: My Models, then delete it there")
            { Folder = weights.DirectoryName };
        }
    }

    internal static IEnumerable<ModelFile> LmStudioFiles(IEnumerable<string> roots) =>
        LmStudioModels(roots).SelectMany(m => m.Files.Select(f => new ModelFile("LM Studio", m.Name, f.FullName, f.Length, null)));

    private static IEnumerable<(string Name, List<FileInfo> Files)> LmStudioModels(IEnumerable<string> roots)
    {
        foreach (var root in roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var publisher in SafeDirectories(root))
                foreach (var model in SafeDirectories(publisher))
                {
                    var files = SafeFiles(model).Select(f => new FileInfo(f))
                        .Where(f => f.Extension.Equals(".gguf", StringComparison.OrdinalIgnoreCase)).ToList();
                    if (files.Count > 0) yield return ($"{Path.GetFileName(publisher)}/{Path.GetFileName(model)}", files);
                }
    }

    /// <summary>
    /// Ollama keeps each file once and tags of the same model point at the same files
    /// (llama3:latest and llama3:8b), so each model also says which tags it shares files with and what
    /// removing only it would free; its own size still lists everything it needs.
    /// </summary>
    internal static IEnumerable<LocalModel> Ollama(string modelsRoot)
    {
        var read = OllamaManifests(modelsRoot).ToList();
        var users = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, blobs, _, _) in read)
            foreach (var blob in blobs.Keys)
                (users.TryGetValue(blob, out var list) ? list : users[blob] = []).Add(name);

        foreach (var (name, blobs, bytes, lastUsed) in read)
        {
            var shared = blobs.Keys.SelectMany(b => users[b]).Where(n => n != name).Distinct().OrderBy(n => n).ToList();
            var freed = blobs.Where(b => users[b.Key].Count == 1).Sum(b => b.Value);
            yield return new LocalModel("Ollama", name, bytes, lastUsed, $"ollama rm {name}")
            {
                SharedWith = shared,
                FreedIfRemovedBytes = freed
            };
        }
    }

    private static IEnumerable<(string Name, Dictionary<string, long> Blobs, long Bytes, DateTime? LastUsed)> OllamaManifests(string modelsRoot)
    {
        var manifests = Path.Combine(modelsRoot, "manifests");
        if (!Directory.Exists(manifests)) yield break;

        foreach (var manifest in SafeFiles(manifests))
        {
            // manifests/<registry>/<namespace>/<model>/<tag>
            var relative = Path.GetRelativePath(manifests, manifest).Split(Path.DirectorySeparatorChar);
            if (relative.Length < 4) continue;

            var name = relative[1] == "library"
                ? $"{relative[2]}:{relative[3]}"
                : $"{relative[1]}/{relative[2]}:{relative[3]}";

            long bytes = 0;
            DateTime? lastUsed = null;
            long largest = -1;
            var blobs = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using var doc = JsonDocument.Parse(OwnDataFileLike(manifest));
                if (!doc.RootElement.TryGetProperty("layers", out var layers)) continue;

                foreach (var layer in layers.EnumerateArray())
                {
                    var digest = layer.GetProperty("digest").GetString()?.Replace(':', '-');
                    if (digest is null) continue;

                    var blob = new FileInfo(Path.Combine(modelsRoot, "blobs", digest));
                    if (!blob.Exists || !blobs.TryAdd(blob.FullName, blob.Length)) continue;

                    bytes += blob.Length;
                    if (blob.Length > largest)
                    {
                        largest = blob.Length;
                        lastUsed = Latest(blob.LastAccessTimeUtc, blob.LastWriteTimeUtc);
                    }
                }
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException
                                          or KeyNotFoundException or InvalidOperationException)
            {
                continue;
            }

            if (bytes > 0) yield return (name, blobs, bytes, lastUsed);
        }
    }

    internal static IEnumerable<LocalModel> HuggingFace(string hub)
    {
        if (!Directory.Exists(hub)) yield break;

        foreach (var repo in SafeDirectories(hub).Where(d => Path.GetFileName(d).StartsWith("models--", StringComparison.Ordinal)))
        {
            // With symbolic links the data sits in blobs/ and snapshots/ holds links;
            // without them (common on Windows) the files are copied into snapshots/
            // and blobs/ stays empty. Every real file under the repository, links
            // skipped, counts each byte once either way.
            var files = SafeFiles(repo).Select(f => new FileInfo(f)).ToList();
            if (files.Count == 0) continue;

            var weights = files.MaxBy(f => f.Length)!;
            var name = Path.GetFileName(repo)["models--".Length..].Replace("--", "/");

            var (oldVersions, oldBytes) = OldRevisions(repo);
            yield return new LocalModel("Hugging Face", name, files.Sum(f => f.Length),
                Latest(weights.LastAccessTimeUtc, weights.LastWriteTimeUtc),
                $"hf cache rm model/{name}")
            { OldVersions = oldVersions, OldVersionsBytes = oldBytes, Folder = repo };
        }
    }

    /// <summary>
    /// Revisions of a Hugging Face repository other than the one refs/main points to, and the bytes only
    /// they use. With symbolic links, snapshot files point into blobs/ and a blob the current revision also
    /// uses is not counted; without links, each old snapshot's own files are. No file is opened but
    /// refs/main. Unknown when refs/main is missing: then nothing is called old.
    /// </summary>
    internal static (int Count, long Bytes) OldRevisions(string repo)
    {
        try
        {
            var refFile = Path.Combine(repo, "refs", "main");
            var snapshots = Path.Combine(repo, "snapshots");
            if (!File.Exists(refFile) || !Directory.Exists(snapshots)) return (0, 0);
            var current = OwnDataFileLike(refFile).Trim();
            var revisions = SafeDirectories(snapshots).ToList();
            if (current.Length == 0 || !revisions.Any(r => Path.GetFileName(r) == current)) return (0, 0);

            HashSet<string> BlobsOf(string revision, out long ownBytes)
            {
                ownBytes = 0;
                var blobs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var path in Directory.EnumerateFiles(revision, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                {
                    var file = new FileInfo(path);
                    if (file.LinkTarget is { } target)
                        blobs.Add(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, target)));
                    else ownBytes += file.Length;
                }
                return blobs;
            }

            var currentBlobs = BlobsOf(Path.Combine(snapshots, current), out _);
            var oldBlobs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long bytes = 0;
            var count = 0;
            foreach (var revision in revisions.Where(r => Path.GetFileName(r) != current))
            {
                count++;
                oldBlobs.UnionWith(BlobsOf(revision, out var own));
                bytes += own;
            }
            foreach (var blob in oldBlobs.Where(b => !currentBlobs.Contains(b)))
                if (new FileInfo(blob) is { Exists: true } info) bytes += info.Length;
            return (count, bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return (0, 0); }
    }

    /// <summary>
    /// The files only older revisions use: every file of each old snapshot, and the stored data (blobs) no file of the
    /// current revision points to. Setting these aside leaves the current revision whole. Empty when refs/main is missing
    /// or names no snapshot, so nothing is ever called old on a guess.
    /// </summary>
    public static IReadOnlyList<string> OldRevisionFiles(string repo)
    {
        try
        {
            var refFile = Path.Combine(repo, "refs", "main");
            var snapshots = Path.Combine(repo, "snapshots");
            if (!File.Exists(refFile) || !Directory.Exists(snapshots)) return [];
            var current = OwnDataFileLike(refFile).Trim();
            var revisions = SafeDirectories(snapshots).ToList();
            if (current.Length == 0 || !revisions.Any(r => Path.GetFileName(r) == current)) return [];

            static IEnumerable<string> FilesOf(string revision) =>
                Directory.EnumerateFiles(revision, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true });
            static string? Target(string path) =>
                new FileInfo(path).LinkTarget is { } t ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, t)) : null;

            var currentBlobs = FilesOf(Path.Combine(snapshots, current)).Select(Target).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
            var files = new List<string>();
            var oldBlobs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var revision in revisions.Where(r => Path.GetFileName(r) != current))
                foreach (var path in FilesOf(revision))
                {
                    files.Add(path);
                    if (Target(path) is { } blob) oldBlobs.Add(blob);
                }
            files.AddRange(oldBlobs.Where(b => !currentBlobs.Contains(b) && File.Exists(b) && b.StartsWith(Path.GetFullPath(repo), StringComparison.OrdinalIgnoreCase)));
            return files;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    // Writing is also using, so the later of the two, as elsewhere in the tool.
    private static DateTime Latest(DateTime a, DateTime b) => a > b ? a : b;

    // Manifests are small JSON files; reading them updates only their own
    // access time, not the model's weights, which is what "last used" reports.
    private static string OwnDataFileLike(string path)
    {
        using var stream = Scanning.AccessTimePreservingFile.OpenRead(path);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static IEnumerable<string> SafeFiles(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir, "*", new EnumerationOptions
            {
                RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint
            }).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static IEnumerable<string> SafeDirectories(string dir)
    {
        try { return Directory.EnumerateDirectories(dir).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>
    /// Ollama blobs no model's manifest names any more (left by ollama rm or a model update while pruning was off).
    /// Ollama removes them itself when it starts, unless OLLAMA_NOPRUNE is set. Unfinished downloads and files
    /// written in the last day are left out, and nothing is reported when any manifest cannot be read, because
    /// then it is not known which files the models use. Metadata only; nothing is removed here.
    /// </summary>
    public static (int Files, long Bytes) OllamaUnused(DateTime nowUtc, string? ollamaModels = null)
    {
        var root = ollamaModels
            ?? (Environment.GetEnvironmentVariable("OLLAMA_MODELS") is { Length: > 0 } custom ? custom
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ollama", "models"));
        var manifests = Path.Combine(root, "manifests");
        var blobs = Path.Combine(root, "blobs");
        if (!Directory.Exists(manifests) || !Directory.Exists(blobs)) return (0, 0);

        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var manifest in SafeFiles(manifests))
        {
            try
            {
                using var doc = JsonDocument.Parse(OwnDataFileLike(manifest));
                if (doc.RootElement.TryGetProperty("config", out var config) && config.TryGetProperty("digest", out var c) && c.GetString() is { } cd)
                    used.Add(cd.Replace(':', '-'));
                if (doc.RootElement.TryGetProperty("layers", out var layers))
                    foreach (var layer in layers.EnumerateArray())
                        if (layer.TryGetProperty("digest", out var d) && d.GetString() is { } ld) used.Add(ld.Replace(':', '-'));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                return (0, 0);
            }
        }

        var files = 0;
        long bytes = 0;
        foreach (var f in SafeFiles(blobs, "sha256-*"))
        {
            if (f.Name.Contains("-partial", StringComparison.OrdinalIgnoreCase) || used.Contains(f.Name)) continue;
            if (nowUtc - f.LastWriteTimeUtc < UnfinishedAge) continue;
            files++;
            bytes += f.Length;
        }
        return (files, bytes);
    }

    /// <summary>Whether Ollama is told not to remove unused files when it starts.</summary>
    public static bool OllamaKeepsUnused => Environment.GetEnvironmentVariable("OLLAMA_NOPRUNE") is { Length: > 0 };

    /// <summary>A file a download is still writing is never shown: only ones untouched this long.</summary>
    public static readonly TimeSpan UnfinishedAge = TimeSpan.FromDays(1);

    /// <summary>
    /// Model downloads that stopped part way: Ollama's blobs/sha256-…-partial files and Hugging Face's
    /// blobs/*.incomplete files, untouched for a day or more. They take space but no model can load them;
    /// pulling the same model again resumes or replaces them. Metadata only: nothing is read or removed.
    /// </summary>
    public static IReadOnlyList<UnfinishedDownload> UnfinishedDownloads(DateTime nowUtc, string? ollamaModels = null, string? huggingFaceHub = null)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var ollamaRoot = ollamaModels
            ?? (Environment.GetEnvironmentVariable("OLLAMA_MODELS") is { Length: > 0 } custom ? custom : Path.Combine(home, ".ollama", "models"));
        var hubRoot = huggingFaceHub ?? Path.Combine(home, ".cache", "huggingface", "hub");
        var found = new List<UnfinishedDownload>();

        void Add(string tool, string model, FileInfo f)
        {
            if (nowUtc - f.LastWriteTimeUtc >= UnfinishedAge && f.Length > 0)
                found.Add(new UnfinishedDownload(tool, model, f.FullName, f.Length, f.LastWriteTimeUtc));
        }

        // Ollama writes sha256-HEX-partial and sha256-HEX-partial-N while pulling; the manifest naming the model
        // is written only when the pull completes, so the model is unknown and the file speaks for itself.
        foreach (var f in SafeFiles(Path.Combine(ollamaRoot, "blobs"), "sha256-*-partial*"))
            Add("Ollama", "", f);

        // Hugging Face: models--org--name/blobs/HASH.incomplete.
        foreach (var repo in SafeDirectories(hubRoot))
        {
            var name = Path.GetFileName(repo);
            var kind = name.Split("--", 2)[0];
            if (kind is not ("models" or "datasets" or "spaces")) continue;
            foreach (var f in SafeFiles(Path.Combine(repo, "blobs"), "*.incomplete"))
                Add("Hugging Face", name[(kind.Length + 2)..].Replace("--", "/"), f);
        }

        return found.OrderByDescending(d => d.Bytes).ToList();
    }

    private static IEnumerable<FileInfo> SafeFiles(string dir, string pattern)
    {
        try { return Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles(pattern).ToList() : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}

/// <summary>A model download that stopped part way: which tool, the model when known, the file and its size.</summary>
public sealed record UnfinishedDownload(string Tool, string Model, string Path, long Bytes, DateTime LastWriteUtc)
{
    /// <summary>How to finish or replace it with the tool itself.</summary>
    public string ResumeHint => Tool == "Ollama"
        ? "ollama pull MODEL resumes it; if you no longer want it, the file can go to the Recycle Bin"
        : $"hf download {Model} resumes it; if you no longer want it, the file can go to the Recycle Bin";
}
