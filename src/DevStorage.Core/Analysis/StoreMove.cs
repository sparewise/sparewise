namespace DevStorage.Core.Analysis;

/// <summary>A model store or cache that could live on another drive, and the tool's own setting that moves it.</summary>
public sealed record StoreMoveSuggestion(string Tool, string Path, long Bytes, MoveTarget Target, string Setting, string Steps);

/// <summary>
/// AI model stores and big package caches on a full system drive while another internal drive has room. Each
/// tool has its own setting for where it keeps them (OLLAMA_MODELS, HF_HOME, npm's cache, NUGET_PACKAGES...), so
/// the move is the tool's own: quit it, move the folder, point the setting at the new place. This only suggests
/// and gives the exact steps; it moves nothing and changes no setting. Removable drives are left out: a model
/// store on a USB stick breaks the tool whenever the stick is out.
/// </summary>
public static class StoreMove
{
    /// <summary>One store: the tool, where it is now, the setting that moves it, and how to set it.</summary>
    public sealed record Store(string Tool, string Path, string Setting, Func<string, string> Steps);

    /// <summary>The stores this PC uses, each at the folder its setting currently points to.</summary>
    public static IReadOnlyList<Store> Known(Func<string, string?>? env = null, string? home = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = env("LOCALAPPDATA") is { Length: > 0 } l ? l : System.IO.Path.Combine(home, "AppData", "Local");
        string At(string variable, string fallback) => env(variable) is { Length: > 0 } v ? v : fallback;

        return
        [
            new("Ollama", At("OLLAMA_MODELS", System.IO.Path.Combine(home, ".ollama", "models")), "OLLAMA_MODELS",
                to => $"Quit Ollama, move the folder to {to}, then run: setx OLLAMA_MODELS \"{to}\" and start Ollama again"),
            new("Hugging Face", At("HF_HOME", System.IO.Path.Combine(home, ".cache", "huggingface")), "HF_HOME",
                to => $"Close programs using Hugging Face, move the folder to {to}, then run: setx HF_HOME \"{to}\""),
            new("npm cache", At("npm_config_cache", System.IO.Path.Combine(local, "npm-cache")), "npm cache",
                to => $"Move the folder to {to}, then run: npm config set cache \"{to}\""),
            new("pip cache", At("PIP_CACHE_DIR", System.IO.Path.Combine(local, "pip", "Cache")), "PIP_CACHE_DIR",
                to => $"Move the folder to {to}, then run: setx PIP_CACHE_DIR \"{to}\""),
            new("NuGet packages", At("NUGET_PACKAGES", System.IO.Path.Combine(home, ".nuget", "packages")), "NUGET_PACKAGES",
                to => $"Close Visual Studio and stop dotnet builds, move the folder to {to}, then run: setx NUGET_PACKAGES \"{to}\""),
            new("Gradle", At("GRADLE_USER_HOME", System.IO.Path.Combine(home, ".gradle")), "GRADLE_USER_HOME",
                to => $"Run gradle --stop, move the folder to {to}, then run: setx GRADLE_USER_HOME \"{to}\""),
            new("LM Studio models", System.IO.Path.Combine(home, ".lmstudio", "models"), "LM Studio: My Models > Models Directory",
                to => $"In LM Studio open My Models and change the Models Directory to {to}; LM Studio moves the models"),
        ];
    }

    /// <summary>Stores smaller than this are not worth moving.</summary>
    public const long MinimumBytes = 2L << 30;

    /// <summary>
    /// The stores worth moving, largest first, each with the internal drive with the most room that holds it with
    /// <see cref="FolderMove.Headroom"/> to spare. Stores already off the system drive are left out.
    /// </summary>
    public static IReadOnlyList<StoreMoveSuggestion> Suggest(IEnumerable<(Store Store, long Bytes)> stores, string systemRoot, IReadOnlyList<MoveTarget> drives)
    {
        var internalDrives = drives.Where(d => !d.Removable).ToList();
        var list = stores.Where(s => s.Bytes >= MinimumBytes).ToList();
        var picked = FolderMove.Suggest(list.Select(s => (s.Store.Tool, s.Store.Path, s.Bytes)), systemRoot, internalDrives);
        return picked.Select(p =>
        {
            var store = list.First(s => s.Store.Tool == p.Name).Store;
            var to = System.IO.Path.Combine(p.Target.Root, "Sparewise-moved", System.IO.Path.GetFileName(store.Path.TrimEnd('\\', '/')));
            return new StoreMoveSuggestion(store.Tool, store.Path, p.Bytes, p.Target, store.Setting, store.Steps(to));
        }).ToList();
    }

    /// <summary>The suggestions for this PC. Sizes are read from file metadata only; nothing is opened.</summary>
    public static IReadOnlyList<StoreMoveSuggestion> ForThisPc()
    {
        var systemRoot = System.IO.Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "C:\\";
        var stores = Known().Where(s => Directory.Exists(s.Path)
                && s.Path.StartsWith(systemRoot, StringComparison.OrdinalIgnoreCase))
            .Select(s => (s, Cleanup.FolderMover.SizeOf(s.Path)));
        return Suggest(stores, systemRoot, FolderMove.Drives());
    }
}
