using DevStorage.Core.Advice;

namespace DevStorage.Tests;

/// <summary>Which scanned projects use a cache. Projects are sandbox folders with marker files.</summary>
public class ConsequencesTests
{
    private static string Project(SandboxDirectory s, string name, params string[] markers)
    {
        var folder = s.CreateDirectory(name);
        foreach (var marker in markers) s.CreateFile(Path.Combine(name, marker), 1);
        return folder;
    }

    [Fact]
    public void Only_projects_of_the_caches_language_are_named()
    {
        using var s = new SandboxDirectory();
        var web = Project(s, "web", "package.json");
        var api = Project(s, "api", "Api.csproj");
        var tool = Project(s, "tool", "package.json", "tsconfig.json");

        Assert.Equal([tool, web], Consequences.ProjectsUsing("npm-cache", [web, api, tool]));
        Assert.Equal([api], Consequences.ProjectsUsing("nuget-packages", [web, api, tool]));
    }

    [Fact]
    public void The_sentence_names_the_projects_and_what_happens()
    {
        using var s = new SandboxDirectory();
        var web = Project(s, "web", "package.json");

        var text = Consequences.Describe("pnpm-store", "pnpm store", [web]);

        Assert.Equal("pnpm store: 1 of your JavaScript projects uses this (web). Their next install or build downloads what they need again.", text);
    }

    [Fact]
    public void Many_projects_are_summarised()
    {
        using var s = new SandboxDirectory();
        var folders = Enumerable.Range(1, 6).Select(i => Project(s, $"p{i}", "Cargo.toml")).ToList();

        var text = Consequences.Describe("cargo-registry", "Cargo registry", folders);

        Assert.Contains("6 of your Rust projects", text);
        Assert.Contains("and 2 more", text);
    }

    [Fact]
    public void Scanned_projects_of_another_language_are_said_plainly()
    {
        using var s = new SandboxDirectory();
        var py = Project(s, "ml", "pyproject.toml");

        Assert.Equal("Go module cache: none of the projects you scanned are Go projects.",
            Consequences.Describe("go-modcache", "Go module cache", [py]));
    }

    [Fact]
    public void Without_scanned_projects_or_a_known_language_there_is_no_claim()
    {
        using var s = new SandboxDirectory();
        var web = Project(s, "web", "package.json");

        Assert.Null(Consequences.Describe("npm-cache", "npm cache", []));
        Assert.Null(Consequences.Describe("chrome-cache", "Chrome cache", [web]));
    }

    [Fact]
    public void A_project_folder_that_is_gone_is_simply_not_counted()
    {
        using var s = new SandboxDirectory();

        Assert.Empty(Consequences.ProjectsUsing("npm-cache", [Path.Combine(s.Root, "deleted")]));
    }

    [Fact]
    public void Every_mapped_location_is_a_real_location()
    {
        var known = DevStorage.Core.Locations.KnownLocations.Windows
            .Concat(DevStorage.Core.Locations.KnownLocations.MacOS)
            .Concat(DevStorage.Core.Locations.KnownLocations.Linux)
            .Select(l => l.Id).ToHashSet();

        foreach (var id in new[] { "npm-cache", "pnpm-store", "yarn-cache", "bun-cache", "pip-cache", "uv-cache", "poetry-cache",
                     "conda-pkgs", "nuget-packages", "nuget-http-cache", "gradle-cache", "maven-repo", "cargo-registry",
                     "go-modcache", "pub-cache", "composer-cache", "ruby-gems" })
        {
            Assert.True(known.Contains(id), $"{id} is not a known location");
            Assert.True(Consequences.Knows(id));
        }
    }
}
