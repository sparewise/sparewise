using DevStorage.Core.Models;

namespace DevStorage.Core.Locations;

/// <summary>
/// The models folders of image-generation tools wherever they were unpacked: ComfyUI (portable, git and the
/// Desktop app's folder), Stable Diffusion WebUI and Forge, Fooocus, InvokeAI and Stability Matrix. These are
/// often copied to C:\AI or D:\ rather than the profile, so the fixed locations miss them.
///
/// An install is recognised by the tool's own files, never by a folder name alone, and only its models folder
/// is reported. Models never rebuild by themselves, so they are listed with the place to remove them and never
/// offered for removal. Only folder names and the existence of a few marker files are read.
/// </summary>
public sealed class ImageAiInstallProvider(IReadOnlyList<string>? roots = null, int depth = 2) : IArtifactLocationProvider
{
    public const string IdPrefix = "image-ai:";

    private sealed record Tool(string Key, string Name, string Models, Func<string, bool> Is);

    private static bool Dir(string root, string name) => Directory.Exists(Path.Combine(root, name));
    private static bool FileIn(string root, string name) => File.Exists(Path.Combine(root, name));

    // Most specific first: a folder matches the first tool whose markers it has.
    private static readonly Tool[] Tools =
    [
        new(Key: "comfyui", Name: "ComfyUI", Models: "models", Is: d => FileIn(d, "main.py") && Dir(d, "comfy") && Dir(d, "models")),
        new(Key: "forge", Name: "Forge", Models: "models", Is: d => FileIn(d, "webui.py") && Dir(d, "modules_forge") && Dir(d, "models")),
        new(Key: "webui", Name: "Stable Diffusion WebUI", Models: "models", Is: d => FileIn(d, "webui.py") && Dir(d, "modules") && Dir(d, "models")),
        new(Key: "fooocus", Name: "Fooocus", Models: "models", Is: d => FileIn(d, "entry_with_update.py") && Dir(d, "models")),
        new(Key: "invokeai", Name: "InvokeAI", Models: "models", Is: d => FileIn(d, "invokeai.yaml") && Dir(d, "models")),
        new(Key: "stabilitymatrix", Name: "Stability Matrix", Models: "Models", Is: d => Dir(d, "Packages") && Dir(d, "Models") && FileIn(d, "settings.json")),
        // text-generation-webui (oobabooga), the local chat model runner: newer versions keep models in user_data.
        new(Key: "textgen", Name: "text-generation-webui", Models: @"user_data\models", Is: d => FileIn(d, "server.py") && Dir(d, "modules") && Dir(d, @"user_data\models")),
        new(Key: "textgen", Name: "text-generation-webui", Models: "models", Is: d => FileIn(d, "server.py") && Dir(d, "modules") && Dir(d, "models") && FileIn(d, "one_click.py")),
        // The ComfyUI Desktop app keeps models in a plain folder (Documents\ComfyUI by default) without main.py.
        new(Key: "comfyui", Name: "ComfyUI", Models: "models", Is: d => Dir(d, "models") && Dir(d, "custom_nodes") && Dir(d, "user") && !FileIn(d, "main.py")),
    ];

    // Folders that never hold these installs and are large to walk.
    private static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "Users", "AppData", "$Recycle.Bin",
        "System Volume Information", "Recovery", "PerfLogs", "node_modules", ".git", "OneDriveTemp", "Config.Msi",
    };

    public IReadOnlyList<ArtifactLocation> GetLocations()
    {
        var found = new List<ArtifactLocation>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fixedPaths = KnownLocations.All.Where(l => l.Id is "comfyui-models" or "automatic1111-models")
            .Select(l => Normal(Environment.ExpandEnvironmentVariables(l.PathTemplate))).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var root in roots ?? DefaultRoots())
            Walk(root, depth);

        return found;

        void Walk(string folder, int left)
        {
            if (!Directory.Exists(folder)) return;
            foreach (var tool in Tools)
            {
                bool match;
                try { match = tool.Is(folder); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { match = false; }
                if (!match) continue;
                var models = Normal(Path.Combine(folder, tool.Models));
                if (fixedPaths.Contains(models) || !seen.Add(models)) return;
                found.Add(new ArtifactLocation(IdPrefix + tool.Key + ":" + models.ToLowerInvariant(),
                    $"{tool.Name} models ({Shorten(folder)})", ArtifactCategory.AiModels, models,
                    CleanupCommand: null, RegeneratesAutomatically: false));
                return;
            }
            if (left == 0) return;
            IEnumerable<string> children;
            try
            {
                children = new DirectoryInfo(folder).EnumerateDirectories()
                    .Where(d => (d.Attributes & (FileAttributes.ReparsePoint | FileAttributes.System)) == 0 && !Skip.Contains(d.Name))
                    .Select(d => d.FullName).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
            foreach (var child in children) Walk(child, left - 1);
        }
    }

    /// <summary>The tool's name for an id this provider made, for explanations and routes.</summary>
    public static string? ToolName(string locationId)
    {
        if (!locationId.StartsWith(IdPrefix, StringComparison.Ordinal)) return null;
        var key = locationId[IdPrefix.Length..].Split(':')[0];
        return Tools.FirstOrDefault(t => t.Key == key)?.Name;
    }

    private static IEnumerable<string> DefaultRoots()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return profile;
        yield return Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        yield return Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
        yield return KnownFolders.Downloads;
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "StabilityMatrix");
        foreach (var drive in DriveInfo.GetDrives())
        {
            bool ok;
            try { ok = drive.DriveType == DriveType.Fixed && drive.IsReady; }
            catch (IOException) { ok = false; }
            if (ok) yield return drive.RootDirectory.FullName;
        }
    }

    private static string Normal(string path) => Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar);

    private static string Shorten(string folder) => folder.Length <= 40 ? folder : "…" + folder[^38..];
}
