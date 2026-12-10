namespace DevStorage.Core.Analysis;

/// <summary>A model file inside a project that is byte for byte the file a model tool already keeps.</summary>
public sealed record ProjectModelCopy(string ProjectFile, long Bytes, string Tool, string Model, string StoredAt);

/// <summary>
/// Model weights copied into project folders (a .gguf beside a script, safetensors in a "models" folder) that are
/// the same file Ollama, LM Studio or the Hugging Face cache already keeps: the second copy takes the space again.
/// Only files of 100 MB or more with a model extension are looked at; a project file is hashed (SHA-256) only when a
/// stored model has exactly its size, and compared with the stored file's hash. Report only: the project decides
/// whether to load the model from the tool's copy instead.
/// </summary>
public static class ProjectModelCopies
{
    public const long MinimumBytes = 100L * 1024 * 1024;

    public static readonly IReadOnlySet<string> ModelExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { ".gguf", ".safetensors", ".bin", ".onnx", ".pt", ".pth", ".ckpt" };

    public static IReadOnlyList<ProjectModelCopy> Find(string projectsRoot) => Find(projectsRoot, StoredModels(), null);

    internal static IReadOnlyList<ProjectModelCopy> Find(string projectsRoot, IReadOnlyList<ModelFile> stored, Func<string, string?>? hash, long minimumBytes = MinimumBytes)
    {
        hash ??= ModelInventory.Sha256Of;
        var bySize = stored.Where(f => f.Bytes >= minimumBytes).GroupBy(f => f.Bytes).ToDictionary(g => g.Key, g => g.ToList());
        if (bySize.Count == 0) return [];

        var storedPaths = new HashSet<string>(stored.Select(f => Path.GetFullPath(f.Path)), StringComparer.OrdinalIgnoreCase);
        var found = new List<ProjectModelCopy>();
        // A stored model is hashed at most once, however many project files share its size.
        var storedHash = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in Candidates(projectsRoot, minimumBytes))
        {
            if (!bySize.TryGetValue(file.Length, out var sameSize) || storedPaths.Contains(file.FullName)) continue;
            if (hash(file.FullName) is not { } mine) continue;
            foreach (var s in sameSize)
            {
                if (!storedHash.TryGetValue(s.Path, out var theirs)) storedHash[s.Path] = theirs = s.Sha256 ?? hash(s.Path);
                if (theirs is null || !theirs.Equals(mine, StringComparison.OrdinalIgnoreCase)) continue;
                found.Add(new ProjectModelCopy(file.FullName, file.Length, s.Tool, s.Model, s.Path));
                break;
            }
        }
        return found.OrderByDescending(f => f.Bytes).ToList();
    }

    /// <summary>Every file Ollama, LM Studio and the Hugging Face cache keep, as the model inventory reads them.</summary>
    internal static IReadOnlyList<ModelFile> StoredModels()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var ollama = Environment.GetEnvironmentVariable("OLLAMA_MODELS") is { Length: > 0 } o ? o : Path.Combine(home, ".ollama", "models");
        var hub = Path.Combine(home, ".cache", "huggingface", "hub");
        IReadOnlyList<string> lm = [Path.Combine(home, ".lmstudio", "models"), Path.Combine(home, ".cache", "lm-studio", "models")];
        return ModelInventory.OllamaFiles(ollama).Concat(ModelInventory.HuggingFaceFiles(hub)).Concat(ModelInventory.LmStudioFiles(lm)).ToList();
    }

    private static IEnumerable<FileInfo> Candidates(string root, long minimumBytes)
    {
        var pending = new Stack<(string Dir, int Depth)>();
        pending.Push((root, 0));
        while (pending.Count > 0)
        {
            var (dir, depth) = pending.Pop();
            List<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos().ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            foreach (var e in entries)
            {
                if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (e is DirectoryInfo d)
                {
                    if (depth < 8 && !d.Name.StartsWith('.') && !d.Name.Equals("node_modules", StringComparison.OrdinalIgnoreCase))
                        pending.Push((d.FullName, depth + 1));
                }
                else if (e is FileInfo f && f.Length >= minimumBytes && ModelExtensions.Contains(f.Extension))
                    yield return f;
            }
        }
    }
}
