namespace DevStorage.Core.Locations;

public enum SelfCleaningStatus
{
    /// <summary>The tool removes old entries by itself, by default.</summary>
    CleansItself,

    /// <summary>The tool never removes anything by itself; it grows until someone acts.</summary>
    NeverCleans,

    /// <summary>Some parts are limited, others grow without limit.</summary>
    Partly
}

public sealed record SelfCleaning(SelfCleaningStatus Status, string Detail);

/// <summary>
/// Which tools clean up after themselves, from each tool's documented defaults.
///
/// Deliberately incomplete: a location is listed only where the default is
/// documented or certain. Guessing here would tell someone a cache is handled
/// when it is not, or the reverse, so anything uncertain is simply absent.
/// </summary>
public static class SelfCleaningTable
{
    private static readonly Dictionary<string, SelfCleaning> Rows = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cargo-registry"] = new(SelfCleaningStatus.CleansItself,
            "Since Cargo 1.88, downloaded crates unused for about 3 months are removed automatically."),
        ["gradle-cache"] = new(SelfCleaningStatus.CleansItself,
            "Gradle removes downloaded resources unused for 30 days and created ones unused for 7, by default."),
        ["chrome-cache"] = new(SelfCleaningStatus.CleansItself, "Chrome limits its cache size by itself."),
        ["edge-cache"] = new(SelfCleaningStatus.CleansItself, "Edge limits its cache size by itself."),
        ["firefox-cache"] = new(SelfCleaningStatus.CleansItself, "Firefox limits its cache size by itself."),
        ["docker-wsl"] = new(SelfCleaningStatus.Partly,
            "Docker's build cache is trimmed past a size limit (20 GB by default in Docker Desktop); images, " +
            "containers and volumes are never removed automatically, and the virtual disk never shrinks by itself."),
        ["npm-cache"] = new(SelfCleaningStatus.NeverCleans, "npm never removes old package versions; the cache only grows."),
        ["pnpm-store"] = new(SelfCleaningStatus.NeverCleans, "pnpm keeps unreferenced packages until 'pnpm store prune' is run."),
        ["yarn-cache"] = new(SelfCleaningStatus.NeverCleans, "Yarn keeps every downloaded version until 'yarn cache clean'."),
        ["winget-logs"] = new(SelfCleaningStatus.CleansItself, "winget keeps about a week of logs and removes older ones."),
        ["pip-cache"] = new(SelfCleaningStatus.NeverCleans, "pip never prunes its cache by itself."),
        ["uv-cache"] = new(SelfCleaningStatus.NeverCleans, "uv keeps its cache until 'uv cache prune' or 'uv cache clean'."),
        ["maven-repo"] = new(SelfCleaningStatus.NeverCleans, "Maven keeps every downloaded artifact in ~/.m2 indefinitely."),
        ["go-modcache"] = new(SelfCleaningStatus.NeverCleans, "Go keeps modules until 'go clean -modcache'."),
        ["huggingface-xet"] = new(SelfCleaningStatus.CleansItself, "Hugging Face drops upload helpers 3-4 weeks old and keeps the rest under 16 GB."),
        ["huggingface-hub"] = new(SelfCleaningStatus.NeverCleans, "Hugging Face never evicts downloaded models."),
        ["claude-code-history"] = new(SelfCleaningStatus.CleansItself,
            "Claude Code deletes conversations older than 30 days by itself (the cleanupPeriodDays setting)."),
        ["ollama-models"] = new(SelfCleaningStatus.NeverCleans, "Ollama keeps models until 'ollama rm'."),
        ["go-build-cache"] = new(SelfCleaningStatus.CleansItself,
            "Go removes build results unused for 5 days by itself, each time it builds."),
        ["sccache"] = new(SelfCleaningStatus.CleansItself,
            "sccache keeps at most 10 GB by default and removes the least recently used entries past that."),
        ["composer-cache"] = new(SelfCleaningStatus.CleansItself,
            "Composer removes cached files unused for 6 months and keeps the cache under 300 MB by default."),
        ["gradle-wrapper-dists"] = new(SelfCleaningStatus.CleansItself,
            "Gradle removes downloaded Gradle versions that no build has used for 30 days, by default."),
        ["playwright-browsers"] = new(SelfCleaningStatus.Partly,
            "Playwright removes browser builds no installed Playwright version uses, but only when it installs browsers again."),
        ["bun-cache"] = new(SelfCleaningStatus.NeverCleans, "Bun never removes cached packages; 'bun pm cache rm' clears them."),
        ["conda-pkgs"] = new(SelfCleaningStatus.NeverCleans, "conda keeps downloaded packages until 'conda clean --all'."),
        ["poetry-cache"] = new(SelfCleaningStatus.NeverCleans, "Poetry keeps its cache until 'poetry cache clear'."),
        ["deno-cache"] = new(SelfCleaningStatus.NeverCleans, "Deno keeps downloaded modules until 'deno clean'."),
        ["rustup-toolchains"] = new(SelfCleaningStatus.NeverCleans,
            "rustup keeps every installed toolchain until 'rustup toolchain uninstall'.")
    };

    public static SelfCleaning? For(string locationId) =>
        locationId.StartsWith(GeckoAppCacheProvider.IdPrefix, StringComparison.Ordinal)
            ? new(SelfCleaningStatus.CleansItself, "Firefox-family apps limit their cache size by themselves.")
            : Rows.GetValueOrDefault(locationId);

    public static IReadOnlyCollection<string> Ids => Rows.Keys;
}
