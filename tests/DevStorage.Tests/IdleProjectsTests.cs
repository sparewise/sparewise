using DevStorage.Core.Analysis;
using DevStorage.Core.Models;
using Xunit;

namespace DevStorage.Tests;

public sealed class IdleProjectsTests
{
    private static readonly DateTime Now = new(2026, 10, 10, 0, 0, 0, DateTimeKind.Utc);
    private const long MB = 1024 * 1024;

    private static ProjectArtifact A(string project, string kind, long mb, int daysAgo) => new()
    {
        ProjectPath = project, ArtifactPath = Path.Combine(project, kind), ArtifactKind = kind,
        SizeBytes = mb * MB, ProjectLastChangedUtc = Now.AddDays(-daysAgo)
    };

    [Fact]
    public void Parts_of_one_repository_are_one_suggestion_and_the_whole_repo_must_be_idle()
    {
        var repo = Path.Combine("C:", "code", "shop");
        var busy = Path.Combine("C:", "code", "busy");
        var artifacts = new[]
        {
            A(Path.Combine(repo, "frontend"), "node_modules", 300, 400),
            A(Path.Combine(repo, "backend"), "venv", 200, 300),
            A(Path.Combine(busy, "web"), "node_modules", 500, 400),
            A(Path.Combine(busy, "api"), "venv", 100, 3),       // changed this week: the repo is not idle
        };
        string? RepoOf(string p) => p.StartsWith(repo) ? repo : p.StartsWith(busy) ? busy : null;

        var idle = IdleProjects.Find(artifacts, 180, Now, repositoryOf: RepoOf);

        var shop = Assert.Single(idle);
        Assert.Equal(repo, shop.Path);
        Assert.Equal(500 * MB, shop.RebuildableBytes);
        Assert.Equal(["node_modules", "venv"], shop.Kinds.OrderBy(k => k).ToArray());
    }

    [Fact]
    public void Nested_projects_fold_into_the_outer_one_and_folders_in_build_output_are_not_projects()
    {
        var platform = Path.Combine("C:", "code", "platform");
        var artifacts = new[]
        {
            A(platform, "node_modules", 40, 400),
            A(Path.Combine(platform, "app"), "dist", 30, 400),
            A(Path.Combine(platform, "node_modules", "pkg"), "__pycache__", 90, 400),   // inside build output
        };

        var idle = IdleProjects.Find(artifacts, 180, Now, repositoryOf: _ => null);

        var p = Assert.Single(idle);
        Assert.Equal(platform, p.Path);
        Assert.Equal(70 * MB, p.RebuildableBytes);
    }

    [Fact]
    public void Small_projects_and_the_home_folder_repository_are_left_out()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var small = Path.Combine(home, "code", "tiny");
        var idle = IdleProjects.Find([A(small, "node_modules", 10, 400)], 180, Now, repositoryOf: _ => home);
        Assert.Empty(idle);
        var big = IdleProjects.Find([A(small, "node_modules", 80, 400)], 180, Now, repositoryOf: _ => home);
        Assert.Equal(small, Assert.Single(big).Path);   // the home folder repository is never the unit
    }
}
