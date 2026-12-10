using System.Text;
using System.Text.Json;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

/// <summary>One installed browser extension in one browser profile.</summary>
public sealed record BrowserExtension(string Browser, string Profile, string Id, string Name, string Version, long Bytes, int VersionsKept);

/// <summary>
/// Extensions in Chrome, Edge and Brave profiles, read from each extension's own manifest
/// (its name, also when the manifest points to a translated name). Size counts every version
/// folder the browser kept. Report only: an extension is removed in the browser itself, which
/// also tidies its data. Files are read without changing their "last opened" dates.
/// </summary>
public static class BrowserExtensions
{
    public static IReadOnlyList<(string Browser, string UserData)> DefaultRoots()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return
        [
            ("Edge", Path.Combine(local, "Microsoft", "Edge", "User Data")),
            ("Chrome", Path.Combine(local, "Google", "Chrome", "User Data")),
            ("Brave", Path.Combine(local, "BraveSoftware", "Brave-Browser", "User Data"))
        ];
    }

    /// <summary>Where each browser removes an extension, said in words (its own pages cannot be opened from outside).</summary>
    public static string RemoveHow(string browser, Engine.Wording.Say? say = null)
    {
        say ??= Engine.Wording.English;
        return browser switch
        {
            "Edge" => say("Edge: Settings and more > Extensions > Manage extensions"),
            "Brave" => say("Brave: Menu > Extensions"),
            _ => say("Chrome: Menu > Extensions > Manage Extensions")
        };
    }

    public static Task<IReadOnlyList<BrowserExtension>> FindAsync(IReadOnlyList<(string Browser, string UserData)>? roots = null, CancellationToken ct = default) =>
        Task.Run(() => Find(roots, ct), ct);

    public static IReadOnlyList<BrowserExtension> Find(IReadOnlyList<(string Browser, string UserData)>? roots = null, CancellationToken ct = default)
    {
        var found = new List<BrowserExtension>();
        foreach (var (browser, userData) in roots ?? DefaultRoots())
        {
            foreach (var profile in Directories(userData).Where(p => Directory.Exists(Path.Combine(p, "Extensions"))))
            {
                foreach (var ext in Directories(Path.Combine(profile, "Extensions")))
                {
                    ct.ThrowIfCancellationRequested();
                    var versions = Directories(ext).ToList();
                    var newest = versions.OrderByDescending(v => File.Exists(Path.Combine(v, "manifest.json")) ? Directory.GetLastWriteTimeUtc(v) : DateTime.MinValue).FirstOrDefault();
                    if (newest is null || ReadJson(Path.Combine(newest, "manifest.json")) is not { } manifest) continue;

                    using (manifest)
                    {
                        var root = manifest.RootElement;
                        var name = Text(root, "name") ?? Path.GetFileName(ext);
                        if (name.StartsWith("__MSG_", StringComparison.Ordinal)) name = Translated(newest, root, name) ?? Path.GetFileName(ext);
                        // Browsers keep built-in components here too; those have no store id length of 32.
                        if (Path.GetFileName(ext).Length != 32) continue;
                        found.Add(new BrowserExtension(browser, Path.GetFileName(profile), Path.GetFileName(ext), name,
                            Text(root, "version") ?? "", versions.Sum(FolderBytes), versions.Count));
                    }
                }
            }
        }
        return found.OrderByDescending(e => e.Bytes).ToList();
    }

    /// <summary>"__MSG_appName__" names come from _locales/&lt;default_locale or en&gt;/messages.json.</summary>
    private static string? Translated(string folder, JsonElement manifest, string placeholder)
    {
        var key = placeholder["__MSG_".Length..].TrimEnd('_');
        var locale = Text(manifest, "default_locale") ?? "en";
        foreach (var l in new[] { "en", "en_US", locale })
        {
            using var messages = ReadJson(Path.Combine(folder, "_locales", l, "messages.json"));
            if (messages is null) continue;
            foreach (var p in messages.RootElement.EnumerateObject())
                if (p.Name.Equals(key, StringComparison.OrdinalIgnoreCase) && p.Value.ValueKind == JsonValueKind.Object && Text(p.Value, "message") is { } m)
                    return m;
        }
        return null;
    }

    private static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static JsonDocument? ReadJson(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = AccessTimePreservingFile.OpenRead(path);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return JsonDocument.Parse(reader.ReadToEnd(), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static long FolderBytes(string folder)
    {
        long total = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        try { foreach (var f in new DirectoryInfo(folder).EnumerateFiles("*", options)) total += f.Length; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return total;
    }

    private static IEnumerable<string> Directories(string dir)
    {
        if (!Directory.Exists(dir)) return [];
        try { return Directory.GetDirectories(dir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
