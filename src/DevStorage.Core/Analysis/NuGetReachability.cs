using System.Text.Json;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

public sealed record UnusedPackage(string Id, string Version, string Path, long Bytes);

public sealed record NuGetReachabilityResult
{
    public required string PackagesFolder { get; init; }
    public required IReadOnlyList<string> ProjectRoots { get; init; }
    public required int ProjectsFound { get; init; }
    public required int VersionsCached { get; init; }
    public required int VersionsReferenced { get; init; }
    public required IReadOnlyList<UnusedPackage> Unused { get; init; }

    /// <summary>
    /// Runtime, targeting and apphost packs and IL compilers. The SDK fetches these
    /// for publishing and targeting, and the last restore's assets file often does
    /// not list them, so they are never judged unused.
    /// </summary>
    public required IReadOnlyList<UnusedPackage> SdkPacks { get; init; }

    public long UnusedBytes => Unused.Sum(u => u.Bytes);
    public long SdkPackBytes => SdkPacks.Sum(u => u.Bytes);
}

/// <summary>
/// Which cached NuGet package versions no project on this machine uses.
///
/// Every restored .NET project records the exact packages it resolved in
/// obj/project.assets.json, including the folder it restored them into. The
/// union of those, for projects that restore into this packages folder, is
/// what is in use; every other version folder is not. Deleting a single
/// packages\&lt;id&gt;\&lt;version&gt; folder and restoring is a supported NuGet
/// workflow, so an unused version is removable, and one wrongly judged unused
/// costs only a re-download on that project's next restore.
///
/// The answer is only as complete as the project roots searched: a project
/// elsewhere is invisible, which the result states through ProjectRoots.
/// </summary>
public static class NuGetReachability
{
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", ".git", ".hg", ".svn", ".vs", "bin", "packages"
    };

    public static string DefaultPackagesFolder =>
        Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } custom
            ? custom
            : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");

    public static async Task<NuGetReachabilityResult> AnalyseAsync(
        IReadOnlyList<string> projectRoots, string? packagesFolder = null, CancellationToken ct = default)
    {
        var folder = Normalise(packagesFolder ?? DefaultPackagesFolder);
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var projects = 0;

        foreach (var assets in projectRoots.SelectMany(FindAssetsFiles))
        {
            ct.ThrowIfCancellationRequested();

            if (ReadReferences(assets, folder) is { } refs)
            {
                projects++;
                referenced.UnionWith(refs);
            }
        }

        var unused = new List<UnusedPackage>();
        var sdkPacks = new List<UnusedPackage>();
        var cached = 0;
        var sizer = new DirectorySizer();

        if (Directory.Exists(folder))
        {
            foreach (var idDir in SafeDirectories(folder))
            {
                foreach (var versionDir in SafeDirectories(idDir))
                {
                    ct.ThrowIfCancellationRequested();
                    cached++;

                    var id = System.IO.Path.GetFileName(idDir);
                    var version = System.IO.Path.GetFileName(versionDir);

                    if (referenced.Contains($"{id}/{version}")) continue;

                    var size = await sizer.MeasureAsync(versionDir, ct).ConfigureAwait(false);
                    var package = new UnusedPackage(id, version, versionDir, size.SizeBytes);
                    (IsSdkPack(id) ? sdkPacks : unused).Add(package);
                }
            }
        }

        return new NuGetReachabilityResult
        {
            PackagesFolder = folder,
            ProjectRoots = projectRoots,
            ProjectsFound = projects,
            VersionsCached = cached,
            VersionsReferenced = referenced.Count,
            Unused = unused.OrderByDescending(u => u.Bytes).ToList(),
            SdkPacks = sdkPacks.OrderByDescending(u => u.Bytes).ToList()
        };
    }

    /// <summary>Packs the .NET SDK manages itself (see <see cref="NuGetReachabilityResult.SdkPacks"/>).</summary>
    internal static bool IsSdkPack(string id)
    {
        id = id.ToLowerInvariant();
        return (id.StartsWith("microsoft.", StringComparison.Ordinal) &&
                (id.Contains(".app.runtime.", StringComparison.Ordinal) ||
                 id.EndsWith(".app.ref", StringComparison.Ordinal) ||
                 id.Contains(".app.host.", StringComparison.Ordinal) ||
                 id.Contains(".app.crossgen2", StringComparison.Ordinal) ||
                 id.StartsWith("microsoft.dotnet.ilcompiler", StringComparison.Ordinal) ||
                 id.StartsWith("microsoft.net.illink.tasks", StringComparison.Ordinal))) ||
               (id.StartsWith("runtime.", StringComparison.Ordinal) && id.Contains(".microsoft.dotnet.ilcompiler", StringComparison.Ordinal)) ||
               // MSBuild project SDKs resolve through NuGet but are not listed as libraries.
               id.StartsWith("microsoft.build.", StringComparison.Ordinal) ||
               id.StartsWith("msbuild.sdk.", StringComparison.Ordinal);
    }

    /// <summary>
    /// The "id/version" keys a project resolved into <paramref name="packagesFolder"/>,
    /// or null when the file is unreadable or the project restores somewhere else.
    /// </summary>
    internal static HashSet<string>? ReadReferences(string assetsFile, string packagesFolder)
    {
        try
        {
            // The user's file: read without disturbing its access time.
            using var stream = AccessTimePreservingFile.OpenRead(assetsFile);
            using var doc = JsonDocument.Parse(stream);
            var root = doc.RootElement;

            // A project restoring into a different folder does not use ours.
            if (!root.TryGetProperty("packageFolders", out var folders) ||
                !folders.EnumerateObject().Any(f => string.Equals(Normalise(f.Name), packagesFolder, StringComparison.OrdinalIgnoreCase)))
            {
                return null;
            }

            var refs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (root.TryGetProperty("libraries", out var libraries))
            {
                foreach (var library in libraries.EnumerateObject())
                {
                    if (library.Value.TryGetProperty("type", out var type) && type.GetString() == "package" &&
                        library.Value.TryGetProperty("path", out var path) && path.GetString() is { Length: > 0 } p)
                    {
                        refs.Add(p.Replace('\\', '/').TrimEnd('/'));
                    }
                }
            }

            // Packs downloaded for this project's publish or targeting, listed as
            // exact ranges such as "[10.0.12, 10.0.12]".
            if (root.TryGetProperty("project", out var project) &&
                project.TryGetProperty("frameworks", out var frameworks))
            {
                foreach (var framework in frameworks.EnumerateObject())
                {
                    if (!framework.Value.TryGetProperty("downloadDependencies", out var downloads)) continue;

                    foreach (var download in downloads.EnumerateArray())
                    {
                        var name = download.TryGetProperty("name", out var n) ? n.GetString() : null;
                        var range = download.TryGetProperty("version", out var v) ? v.GetString() : null;
                        if (name is null || range is null) continue;

                        var bounds = range.Trim('[', ']', '(', ')', ' ').Split(',', StringSplitOptions.TrimEntries);
                        if (bounds.Length >= 1 && bounds[0].Length > 0 && (bounds.Length == 1 || bounds[0] == bounds[1]))
                            refs.Add($"{name.ToLowerInvariant()}/{bounds[0].ToLowerInvariant()}");
                    }
                }
            }

            return refs;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>obj/project.assets.json files under a root, skipping reparse points and dependency folders.</summary>
    internal static IEnumerable<string> FindAssetsFiles(string root)
    {
        if (!Directory.Exists(root)) yield break;

        var pending = new Stack<string>();
        pending.Push(root);

        while (pending.Count > 0)
        {
            var dir = pending.Pop();

            var candidate = System.IO.Path.Combine(dir, "obj", "project.assets.json");
            if (File.Exists(candidate)) yield return candidate;

            foreach (var child in SafeDirectories(dir))
            {
                var name = System.IO.Path.GetFileName(child);
                if (!SkippedFolders.Contains(name) && !name.Equals("obj", StringComparison.OrdinalIgnoreCase))
                    pending.Push(child);
            }
        }
    }

    private static IEnumerable<string> SafeDirectories(string dir)
    {
        try
        {
            return Directory.EnumerateDirectories(dir, "*", new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint
            }).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static string Normalise(string path) =>
        System.IO.Path.GetFullPath(path).TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
}
