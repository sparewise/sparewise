using DevStorage.Core.Models;

namespace DevStorage.Core.Scanning;

public interface IProjectScanner
{
    Task<IReadOnlyList<ProjectArtifact>> ScanAsync(
        string projectsRoot,
        IProgress<ScanProgress>? progress = null,
        CancellationToken ct = default);
}

/// <summary>
/// Finds build and dependency directories under a user-chosen projects root.
///
/// Bounded deliberately (MILESTONE-1.md §3): max depth 6, and once a directory
/// matches it is measured but never descended into. Without that second rule a
/// nested node_modules would be counted twice — once on its own and once inside
/// its parent — and the totals would quietly overstate.
/// </summary>
public sealed class ProjectScanner : IProjectScanner
{
    public const int MaxDepth = 6;

    /// <summary>Directory names that mean "this is a rebuildable artifact".</summary>
    public static IReadOnlySet<string> ArtifactNames { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "node_modules", "venv", ".venv", "target", "build", "dist",
            "bin", "obj", ".next", ".nuxt", ".gradle", "__pycache__",
            ".dart_tool", "Pods", ".terraform", ".angular", ".svelte-kit", ".turbo", ".parcel-cache",
            ".pytest_cache", ".mypy_cache", ".ruff_cache", "vendor", ".cxx", ".aider.tags.cache.v3", ".aider.tags.cache.v4",
            "cmake-build-debug", "cmake-build-release", "cmake-build-relwithdebinfo", "cmake-build-minsizerel",
            // Game engines: Unity's imported assets; Unreal's build files and derived data.
            "Library", "Intermediate", "DerivedDataCache"
        };

    /// <summary>
    /// Names ordinary people also give folders ("build", "dist", "bin", "target")
    /// count only beside the project file of the tool that makes them. A folder
    /// called "build" holding someone's own work is not a build output.
    /// Names only tools create (node_modules, __pycache__, .next) need no check.
    /// </summary>
    private static readonly Dictionary<string, string[]> RequiredMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        ["target"] = ["Cargo.toml", "pom.xml", "build.sbt", "project.clj"],
        ["build"] = ["package.json", "build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts", "CMakeLists.txt", "pyproject.toml", "setup.py", "pubspec.yaml"],
        ["dist"] = ["package.json", "pyproject.toml", "setup.py", "setup.cfg"],
        ["bin"] = ["*.csproj", "*.fsproj", "*.vbproj"],
        ["obj"] = ["*.csproj", "*.fsproj", "*.vbproj"],
        [".dart_tool"] = ["pubspec.yaml"],
        ["Pods"] = ["Podfile"],
        [".terraform"] = ["*.tf"],
        [".angular"] = ["angular.json"],
        [".svelte-kit"] = ["svelte.config.js", "svelte.config.ts", "package.json"],
        [".turbo"] = ["turbo.json", "package.json"],
        [".parcel-cache"] = ["package.json"],
        // Composer's vendor only: Go projects often commit their vendor folder, so go.mod is not a marker.
        ["vendor"] = ["composer.json"],
        // Android native (NDK) build output.
        [".cxx"] = ["build.gradle", "build.gradle.kts"],
        // CLion's build folders, one per configuration.
        ["cmake-build-debug"] = ["CMakeLists.txt"],
        ["cmake-build-release"] = ["CMakeLists.txt"],
        ["cmake-build-relwithdebinfo"] = ["CMakeLists.txt"],
        ["cmake-build-minsizerel"] = ["CMakeLists.txt"],
        // "Library" is a common folder name: only beside a Unity project's version file.
        ["Library"] = [@"ProjectSettings\ProjectVersion.txt"],
        ["Intermediate"] = ["*.uproject"],
        ["DerivedDataCache"] = ["*.uproject"]
    };

    public static bool IsVirtualEnvironment(string folder) => File.Exists(Path.Combine(folder, "pyvenv.cfg"));

    /// <summary>Whether a folder with an artifact name really is that tool's output.</summary>
    public static bool IsArtifact(string artifactPath, string projectPath)
    {
        var name = Path.GetFileName(artifactPath);

        // A virtual environment always holds the file venv (or virtualenv, or uv) writes, whatever the folder is
        // called (env, .env, myenv...): that file, not the name, is what makes it one.
        if (IsVirtualEnvironment(artifactPath)) return !GitTracked.HasTrackedFiles(artifactPath);
        if (!ArtifactNames.Contains(name)) return false;
        if (name is "venv" or ".venv") return false;

        bool markerOk;
        if (!RequiredMarkers.TryGetValue(name, out var markers)) markerOk = true;
        else
            try
            {
                markerOk = markers.Any(m => m.Contains('*')
                    ? Directory.EnumerateFiles(projectPath, m).Any()
                    : File.Exists(Path.Combine(projectPath, m)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }

        // A folder with files committed to git is the project's own content (some projects commit dist or vendor).
        return markerOk && !GitTracked.HasTrackedFiles(artifactPath);
    }

    /// <summary>
    /// Never descend into these. ".git" in particular is not an artifact: it is
    /// the repository, and treating it as disposable would be catastrophic.
    /// </summary>
    private static readonly HashSet<string> SkipNames =
        new(StringComparer.OrdinalIgnoreCase) { ".git", ".hg", ".svn", "$RECYCLE.BIN" };

    private readonly IDirectorySizer _sizer;

    // Build output is mostly small files, so it is counted in whole disk blocks, as Windows counts "size on disk".
    public ProjectScanner(IDirectorySizer? sizer = null) => _sizer = sizer ?? new DirectorySizer(wholeClusters: true);

    public async Task<IReadOnlyList<ProjectArtifact>> ScanAsync(
        string projectsRoot,
        IProgress<ScanProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(projectsRoot) || !Directory.Exists(projectsRoot))
            return [];

        var matches = CollectInParallel(projectsRoot, ct);

        // A projects folder can hold hundreds of build folders; measured one after another, a developer's took two and
        // a half minutes. A few at a time (each measurement already splits large folders itself).
        var artifacts = new ProjectArtifact[matches.Count];
        var completed = 0;
        var lastChanged = new System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<DateTime?>>(StringComparer.OrdinalIgnoreCase);

        await Parallel.ForEachAsync(Enumerable.Range(0, matches.Count),
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = ct },
            async (i, token) =>
            {
                var (artifactPath, projectPath, kind) = matches[i];
                progress?.Report(new ScanProgress(kind, Volatile.Read(ref completed), matches.Count));

                var size = await _sizer.MeasureAsync(artifactPath, token).ConfigureAwait(false);
                var changed = lastChanged.GetOrAdd(projectPath, p => new Lazy<DateTime?>(() => ProjectLastChanged(p, token))).Value;

                artifacts[i] = new ProjectArtifact
                {
                    ProjectPath = projectPath,
                    ArtifactPath = artifactPath,
                    ArtifactKind = kind,
                    SizeBytes = size.SizeBytes,
                    FileCount = size.FileCount,
                    LastWriteUtc = size.LastWriteUtc,
                    ProjectLastChangedUtc = changed
                };
                Interlocked.Increment(ref completed);
            }).ConfigureAwait(false);

        return artifacts.OrderByDescending(a => a.SizeBytes).ToList();
    }

    /// <summary>Newest write time of the project's own files, a few levels deep, skipping build output and .git.</summary>
    public static DateTime? ProjectLastChanged(string projectPath, CancellationToken ct = default)
    {
        DateTime? newest = null;
        var stack = new Stack<(string Path, int Depth)>();
        stack.Push((projectPath, 0));
        var seen = 0;

        while (stack.Count > 0 && seen < 20_000)
        {
            ct.ThrowIfCancellationRequested();
            var (dir, depth) = stack.Pop();
            try
            {
                foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    seen++;
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                    if (entry is DirectoryInfo d)
                    {
                        if (depth < 3 && !SkipNames.Contains(d.Name) && !(ArtifactNames.Contains(d.Name) && IsArtifact(d.FullName, dir)))
                            stack.Push((d.FullName, depth + 1));
                    }
                    else if (newest is null || entry.LastWriteTimeUtc > newest)
                    {
                        newest = entry.LastWriteTimeUtc;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        // Git writes .git\logs\HEAD on every commit, branch switch, pull and merge, so its date is when someone last
        // worked on the project with git, even when the files changed long ago. Only the date is read, not the file.
        try
        {
            var gitLog = new FileInfo(Path.Combine(projectPath, ".git", "logs", "HEAD"));
            if (gitLog.Exists && (newest is null || gitLog.LastWriteTimeUtc > newest)) newest = gitLog.LastWriteTimeUtc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        return newest;
    }

    /// <summary>
    /// The walk for build folders, one top-level folder per worker: on a developer's projects folder the walk alone
    /// took 47 seconds one folder at a time. Same rules and the same result as one walk from the root, in path order.
    /// </summary>
    private static List<(string ArtifactPath, string ProjectPath, string Kind)> CollectInParallel(string root, CancellationToken ct)
    {
        // A level at a time, each folder's children handled as in Collect (one may itself be a build folder), until
        // there are enough folders to share: projects often sit under one or two folders (C:\code\projects\...), and
        // splitting only the root's children left one worker doing nearly all of the walk.
        var top = new List<(string, string, string)>();
        var frontier = new List<string> { root };
        var depth = 0;
        while (frontier.Count is > 0 and < 24 && depth < 3 && depth < MaxDepth)
        {
            var next = new List<string>();
            foreach (var folder in frontier) Collect(folder, depth, top, ct, descend: next);
            frontier = next;
            depth++;
        }

        var parts = new List<(string, string, string)>[frontier.Count];
        Parallel.For(0, frontier.Count, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, i =>
        {
            var mine = new List<(string, string, string)>();
            Collect(frontier[i], depth, mine, ct);
            parts[i] = mine;
        });

        return top.Concat(parts.SelectMany(p => p)).ToList();
    }

    private static void Collect(
        string directory,
        int depth,
        List<(string, string, string)> matches,
        CancellationToken ct,
        List<string>? descend = null)
    {
        if (depth > MaxDepth) return;
        ct.ThrowIfCancellationRequested();

        IEnumerable<DirectoryInfo> children;
        try
        {
            children = new DirectoryInfo(directory).EnumerateDirectories();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or DirectoryNotFoundException or IOException)
        {
            return;
        }

        foreach (var child in children)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                if (child.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                if (SkipNames.Contains(child.Name)) continue;

                var environment = IsVirtualEnvironment(child.FullName);
                if ((environment || ArtifactNames.Contains(child.Name)) && IsArtifact(child.FullName, directory))
                {
                    // The project is the directory containing the artifact. Every virtual environment counts as "venv",
                    // whatever its folder is called.
                    matches.Add((child.FullName, directory, environment && child.Name is not ".venv" ? "venv" : child.Name));
                    continue; // measured as a unit; do not double-count its insides
                }

                if (descend is not null) descend.Add(child.FullName);   // walked later, by a worker
                else Collect(child.FullName, depth + 1, matches, ct);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or DirectoryNotFoundException or IOException)
            {
                // One unreadable directory must not end the walk.
            }
        }
    }
}
