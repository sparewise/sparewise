using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

public sealed record IdleProject(string Path, DateTime LastChangedUtc, long RebuildableBytes, IReadOnlyList<string> Kinds);

/// <summary>
/// Projects nobody has changed for a long time that still hold folders which rebuild by themselves: the ones worth
/// hibernating. Parts of one git repository (frontend, backend) count as the repository, which must be idle as a
/// whole; a project inside another idle project is part of it; a "project" inside another one's build output (a
/// folder in a venv or node_modules) is not a project. Only from scanned artifacts: nothing is read here.
/// </summary>
public static class IdleProjects
{
    public const long MinimumBytes = 50L * 1024 * 1024;

    public static IReadOnlyList<IdleProject> Find(IReadOnlyList<ProjectArtifact> artifacts, int days, DateTime nowUtc,
        string? root = null, Func<string, string?>? repositoryOf = null)
    {
        repositoryOf ??= RepositoryOrSelf;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/');
        var inside = artifacts.Select(x => x.ArtifactPath.TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar).ToList();

        string Unit(string project)
        {
            var repo = repositoryOf(project)?.TrimEnd('\\', '/');
            var acceptable = repo is not null && System.IO.Path.GetPathRoot(repo)?.TrimEnd('\\', '/') != repo &&
                             !repo.Equals(home, StringComparison.OrdinalIgnoreCase) &&
                             (root is null || (repo + System.IO.Path.DirectorySeparatorChar).StartsWith(root.TrimEnd('\\', '/') + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                                           && !repo.Equals(root.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase));
            return acceptable ? repo! : project;
        }

        var idle = artifacts
            .Where(a => !inside.Any(i => a.ProjectPath.StartsWith(i, StringComparison.OrdinalIgnoreCase)))
            .GroupBy(a => Unit(a.ProjectPath), StringComparer.OrdinalIgnoreCase)
            .Where(g => g.All(a => a.ProjectLastChangedUtc is { } c && nowUtc - c > TimeSpan.FromDays(days)))
            .Select(g => new IdleProject(g.Key, g.Max(a => a.ProjectLastChangedUtc!.Value), g.Sum(a => a.SizeBytes),
                g.Select(a => a.ArtifactKind).Distinct().ToList()))
            .ToList();

        return idle
            .Where(p => !idle.Any(o => o.Path != p.Path && p.Path.StartsWith(o.Path + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            .Select(p =>
            {
                var parts = idle.Where(o => o.Path == p.Path || o.Path.StartsWith(p.Path + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)).ToList();
                return new IdleProject(p.Path, parts.Max(o => o.LastChangedUtc), parts.Sum(o => o.RebuildableBytes), parts.SelectMany(o => o.Kinds).Distinct().ToList());
            })
            .Where(p => p.RebuildableBytes >= MinimumBytes)
            .OrderByDescending(p => p.RebuildableBytes)
            .ToList();
    }

    private static string? RepositoryOrSelf(string project) =>
        Directory.Exists(System.IO.Path.Combine(project, ".git")) || File.Exists(System.IO.Path.Combine(project, ".git"))
            ? project
            : GitTracked.RepositoryOf(project);
}
