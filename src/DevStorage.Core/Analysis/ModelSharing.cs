using System.Runtime.InteropServices;
using System.Text.Json;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

/// <summary>Two tools keeping byte-identical model weights: one copy can serve both.</summary>
public sealed record ModelCopy(string KeepTool, string KeepModel, string KeepPath, string LinkTool, string LinkModel, string LinkPath, long Bytes, string Sha256);

/// <summary>One shared copy made: what was linked to what, for undo.</summary>
public sealed record ModelLink(string RunId, DateTime WhenUtc, string KeepPath, string LinkPath, long Bytes, string Sha256);

/// <summary>
/// The same model weights pulled in Ollama and downloaded again in LM Studio (or Hugging Face) take the space
/// twice. Instead of deleting either, the second file becomes an NTFS hard link to the first: both tools keep
/// their file where they expect it, and the bytes are stored once. Nothing is lost by construction, because the
/// two files are proved identical by SHA-256 just before, and removing either name later leaves the other whole.
/// Undo copies the bytes back so each tool has its own file again. Only files on the same volume, not already
/// linked, and not open in a running model can be shared. Weights are never written in place by these tools.
/// </summary>
public static class ModelSharing
{
    public static string DefaultLog => Path.Combine(AppPaths.DataDirectory, "model-links.jsonl");

    /// <summary>Identical weights in two tools, found from the model inventory's own file lists.</summary>
    public static IReadOnlyList<ModelCopy> Find(string? ollamaModels = null, string? huggingFaceHub = null, IReadOnlyList<string>? lmStudioModels = null)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var ollama = ollamaModels ?? (Environment.GetEnvironmentVariable("OLLAMA_MODELS") is { Length: > 0 } c ? c : Path.Combine(home, ".ollama", "models"));
        var hub = huggingFaceHub ?? Path.Combine(home, ".cache", "huggingface", "hub");
        var lm = lmStudioModels ?? [Path.Combine(home, ".lmstudio", "models"), Path.Combine(home, ".cache", "lm-studio", "models")];
        var files = ModelInventory.OllamaFiles(ollama).Concat(ModelInventory.HuggingFaceFiles(hub)).Concat(ModelInventory.LmStudioFiles(lm)).ToList();
        return Pair(files);
    }

    internal static IReadOnlyList<ModelCopy> Pair(IReadOnlyList<ModelFile> files, long minimumBytes = ModelInventory.DuplicateMinimumBytes)
    {
        var big = files.Where(f => f.Bytes >= minimumBytes).ToList();
        var sizes = big.GroupBy(f => f.Bytes).Where(g => g.Select(f => f.Tool).Distinct().Count() > 1).Select(g => g.Key).ToHashSet();
        var hashed = big.Where(f => sizes.Contains(f.Bytes))
            .Select(f => f with { Sha256 = f.Sha256 ?? ModelInventory.Sha256Of(f.Path) })
            .Where(f => f.Sha256 is not null).ToList();

        var copies = new List<ModelCopy>();
        foreach (var group in hashed.GroupBy(f => (f.Bytes, f.Sha256)).Where(g => g.Select(f => f.Tool).Distinct().Count() > 1))
        {
            // Ollama's blob is named by its hash and checked by Ollama, so it is the copy kept when there is one.
            var keep = group.OrderBy(f => f.Tool == "Ollama" ? 0 : f.Tool == "Hugging Face" ? 1 : 2).First();
            foreach (var other in group.Where(f => f.Tool != keep.Tool))
            {
                if (!SameVolume(keep.Path, other.Path) || AlreadyLinked(keep.Path, other.Path)) continue;
                copies.Add(new ModelCopy(keep.Tool, keep.Model, keep.Path, other.Tool, other.Model, other.Path, other.Bytes, group.Key.Sha256!));
            }
        }
        return copies.OrderByDescending(c => c.Bytes).ToList();
    }

    /// <summary>
    /// Replaces <see cref="ModelCopy.LinkPath"/> with a hard link to <see cref="ModelCopy.KeepPath"/>. Returns null on
    /// success, or why it was not done; in every failure case both files are left exactly as they were.
    /// </summary>
    public static string? Share(ModelCopy copy, string runId, string? log = null)
    {
        if (!SameVolume(copy.KeepPath, copy.LinkPath)) return "the two files are on different drives";
        if (AlreadyLinked(copy.KeepPath, copy.LinkPath)) return "already shared";
        // Proved again now, not trusted from the earlier look: both must still be the same bytes.
        if (ModelInventory.Sha256Of(copy.KeepPath) != copy.Sha256 || ModelInventory.Sha256Of(copy.LinkPath) != copy.Sha256)
            return "the files are no longer identical";
        if (InUse(copy.LinkPath)) return "the model is loaded in a running program; close it and try again";

        var temp = copy.LinkPath + ".sparewise-link";
        try
        {
            if (File.Exists(temp)) File.Delete(temp);
            if (!CreateHardLink(temp, copy.KeepPath, 0)) return "Windows did not create the link (" + Marshal.GetLastWin32Error() + ")";
            // One rename swaps the names; the duplicate's bytes are released only once the link is in place.
            File.Move(temp, copy.LinkPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message + Leftover(temp);
        }

        Append(log ?? DefaultLog, new ModelLink(runId, DateTime.UtcNow, copy.KeepPath, copy.LinkPath, copy.Bytes, copy.Sha256));
        return null;
    }

    /// <summary>Gives the linked file its own bytes again. Needs free space equal to the file. Null on success.</summary>
    public static string? Unshare(ModelLink link)
    {
        if (!File.Exists(link.LinkPath)) return "the file is no longer there";
        if (!File.Exists(link.KeepPath) || !AlreadyLinked(link.KeepPath, link.LinkPath)) return "already separate";
        var root = Path.GetPathRoot(Path.GetFullPath(link.LinkPath));
        if (root is not null && new DriveInfo(root).AvailableFreeSpace < link.Bytes + (1L << 30))
            return "not enough free space to give it its own copy again";

        var temp = link.LinkPath + ".sparewise-copy";
        try
        {
            File.Copy(link.KeepPath, temp, overwrite: true);
            if (new FileInfo(temp).Length != link.Bytes) { File.Delete(temp); return "the copy came out a different size"; }
            File.Move(temp, link.LinkPath, overwrite: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ex.Message + Leftover(temp);
        }
    }

    public static IReadOnlyList<ModelLink> ReadLog(string? log = null)
    {
        var path = log ?? DefaultLog;
        if (!File.Exists(path)) return [];
        var links = new List<ModelLink>();
        foreach (var line in OwnDataFile.ReadText(path).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try { if (Parse(line) is { } l) links.Add(l); }
            catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException) { }
        }
        return links;
    }

    // The log is one JSON object per line, with the record's property names. Written and read by hand (Utf8JsonWriter,
    // JsonDocument) rather than with the reflection serializer, which the trimmed command line cannot rely on.
    private static ModelLink? Parse(string line)
    {
        using var doc = JsonDocument.Parse(line);
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object) return null;
        string S(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
        return new ModelLink(
            S(nameof(ModelLink.RunId)),
            r.TryGetProperty(nameof(ModelLink.WhenUtc), out var when) ? when.GetDateTime() : default,
            S(nameof(ModelLink.KeepPath)),
            S(nameof(ModelLink.LinkPath)),
            r.TryGetProperty(nameof(ModelLink.Bytes), out var bytes) && bytes.ValueKind == JsonValueKind.Number ? bytes.GetInt64() : 0,
            S(nameof(ModelLink.Sha256)));
    }

    internal static string Line(ModelLink link)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString(nameof(ModelLink.RunId), link.RunId);
            w.WriteString(nameof(ModelLink.WhenUtc), link.WhenUtc);
            w.WriteString(nameof(ModelLink.KeepPath), link.KeepPath);
            w.WriteString(nameof(ModelLink.LinkPath), link.LinkPath);
            w.WriteNumber(nameof(ModelLink.Bytes), link.Bytes);
            w.WriteString(nameof(ModelLink.Sha256), link.Sha256);
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void Append(string log, ModelLink link)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        File.AppendAllText(log, Line(link) + Environment.NewLine);
    }

    /// <summary>
    /// After a failed step the temporary file is removed; if even that fails, the message says so and names it, so a
    /// full-size leftover copy never takes space unnoticed (the person can delete it; the originals are untouched).
    /// </summary>
    internal static string Leftover(string temp)
    {
        try { if (File.Exists(temp)) File.Delete(temp); return ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $" A temporary file was left behind and can be deleted: {temp}"; }
    }

    internal static bool SameVolume(string a, string b) =>
        string.Equals(Path.GetPathRoot(Path.GetFullPath(a)), Path.GetPathRoot(Path.GetFullPath(b)), StringComparison.OrdinalIgnoreCase);

    internal static bool AlreadyLinked(string a, string b) =>
        FileIdentityProbe.TryProbe(a, out var x) && FileIdentityProbe.TryProbe(b, out var y) && x.Identity.Equals(y.Identity);

    private static bool InUse(string path)
    {
        try { using var _ = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None); return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string newFile, string existingFile, nint securityAttributes);
}
