namespace DevStorage.Core.Advice;

/// <summary>
/// Which of the person's own projects use a cache, so the confirmation before
/// clearing it can say who pays: "2 of your projects use this: api, web. Their
/// next install downloads what they need again."
///
/// A project's language is told from the marker file its tool requires at the top
/// of the project (package.json, Cargo.toml and so on). Only file names in that one
/// folder are looked at; no file is opened. With no projects scanned there is no
/// claim at all, rather than a guess that nothing is affected.
/// </summary>
public static class Consequences
{
    private sealed record Ecosystem(string Name, string[] Markers);

    private static readonly Ecosystem JavaScript = new("JavaScript", ["package.json"]);
    private static readonly Ecosystem Python = new("Python", ["pyproject.toml", "requirements.txt", "setup.py", "Pipfile", "environment.yml"]);
    private static readonly Ecosystem DotNet = new(".NET", ["*.csproj", "*.fsproj", "*.vbproj"]);
    private static readonly Ecosystem Gradle = new("Gradle", ["build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts"]);
    private static readonly Ecosystem Maven = new("Maven", ["pom.xml"]);
    private static readonly Ecosystem Rust = new("Rust", ["Cargo.toml"]);
    private static readonly Ecosystem Go = new("Go", ["go.mod"]);
    private static readonly Ecosystem Dart = new("Dart and Flutter", ["pubspec.yaml"]);
    private static readonly Ecosystem Php = new("PHP", ["composer.json"]);
    private static readonly Ecosystem Ruby = new("Ruby", ["Gemfile"]);

    private static readonly Dictionary<string, Ecosystem> ByLocation = new(StringComparer.OrdinalIgnoreCase)
    {
        ["npm-cache"] = JavaScript, ["pnpm-store"] = JavaScript, ["yarn-cache"] = JavaScript,
        ["bun-cache"] = JavaScript,
        ["pip-cache"] = Python, ["uv-cache"] = Python, ["poetry-cache"] = Python, ["conda-pkgs"] = Python,
        ["nuget-packages"] = DotNet, ["nuget-http-cache"] = DotNet,
        ["gradle-cache"] = Gradle,
        ["maven-repo"] = Maven,
        ["cargo-registry"] = Rust,
        ["go-modcache"] = Go,
        ["pub-cache"] = Dart,
        ["composer-cache"] = Php,
        ["ruby-gems"] = Ruby
    };

    /// <summary>Whether this location belongs to a language whose projects can be recognised.</summary>
    public static bool Knows(string locationId) => ByLocation.ContainsKey(locationId);

    /// <summary>The projects, among those given, that use the cache at this location.</summary>
    public static IReadOnlyList<string> ProjectsUsing(string locationId, IEnumerable<string> projectFolders)
    {
        if (!ByLocation.TryGetValue(locationId, out var ecosystem)) return [];

        return projectFolders
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .Where(folder => HasMarker(folder, ecosystem))
            .OrderBy(folder => folder, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// One plain sentence for the confirmation, or null when there is nothing
    /// honest to say (no projects scanned, or a location with no language).
    /// </summary>
    public static string? Describe(string locationId, string displayName, IReadOnlyCollection<string> projectFolders)
    {
        if (projectFolders.Count == 0 || !ByLocation.TryGetValue(locationId, out var ecosystem)) return null;

        var using_ = ProjectsUsing(locationId, projectFolders);
        if (using_.Count == 0)
            return $"{displayName}: none of the projects you scanned are {ecosystem.Name} projects.";

        var names = using_.Select(f => Path.GetFileName(f.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))).Take(4).ToList();
        var more = using_.Count > names.Count ? $" and {using_.Count - names.Count} more" : "";
        return $"{displayName}: {using_.Count} of your {ecosystem.Name} projects {(using_.Count == 1 ? "uses" : "use")} this ({string.Join(", ", names)}{more}). " +
               "Their next install or build downloads what they need again.";
    }

    private static bool HasMarker(string folder, Ecosystem ecosystem)
    {
        try
        {
            return ecosystem.Markers.Any(pattern =>
                Directory.EnumerateFiles(folder, pattern, SearchOption.TopDirectoryOnly).Any());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }
}
