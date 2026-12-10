using System.Text.Json;
using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>A fake packages folder and fake restored projects, all inside a sandbox.</summary>
public sealed class NuGetReachabilityTests
{
    private static void Package(SandboxDirectory s, string id, string version, int bytes = 2048) =>
        s.CreateFile(Path.Combine("packages", id, version, $"{id}.{version}.nupkg"), bytes);

    private static void Project(SandboxDirectory s, string name, string packagesFolder, params string[] paths)
    {
        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["version"] = 4,
            ["libraries"] = paths.ToDictionary(p => p, p => new Dictionary<string, string> { ["type"] = "package", ["path"] = p }),
            ["packageFolders"] = new Dictionary<string, object> { [packagesFolder + Path.DirectorySeparatorChar] = new { } }
        });

        var obj = s.CreateDirectory(Path.Combine("code", name, "obj"));
        File.WriteAllText(Path.Combine(obj, "project.assets.json"), json);
    }

    [Fact]
    public async Task Versions_no_project_references_are_reported_as_unused()
    {
        using var s = new SandboxDirectory();
        var packages = Path.Combine(s.Root, "packages");
        Package(s, "newtonsoft.json", "13.0.1");
        Package(s, "newtonsoft.json", "13.0.3");
        Package(s, "serilog", "3.1.0", 4096);
        Project(s, "api", packages, "newtonsoft.json/13.0.3");

        var result = await NuGetReachability.AnalyseAsync([Path.Combine(s.Root, "code")], packages);

        Assert.Equal(1, result.ProjectsFound);
        Assert.Equal(3, result.VersionsCached);
        Assert.Equal(["serilog/3.1.0", "newtonsoft.json/13.0.1"],
            result.Unused.Select(u => $"{u.Id}/{u.Version}"));
        Assert.True(result.UnusedBytes > 0);
    }

    [Fact]
    public async Task References_from_several_projects_are_combined()
    {
        using var s = new SandboxDirectory();
        var packages = Path.Combine(s.Root, "packages");
        Package(s, "a", "1.0.0");
        Package(s, "b", "2.0.0");
        Project(s, "one", packages, "a/1.0.0");
        Project(s, "two", packages, "b/2.0.0");

        var result = await NuGetReachability.AnalyseAsync([Path.Combine(s.Root, "code")], packages);

        Assert.Equal(2, result.ProjectsFound);
        Assert.Empty(result.Unused);
    }

    [Fact]
    public async Task A_project_restoring_into_another_folder_does_not_count()
    {
        using var s = new SandboxDirectory();
        var packages = Path.Combine(s.Root, "packages");
        Package(s, "a", "1.0.0");
        Project(s, "elsewhere", Path.Combine(s.Root, "other-packages"), "a/1.0.0");

        var result = await NuGetReachability.AnalyseAsync([Path.Combine(s.Root, "code")], packages);

        Assert.Equal(0, result.ProjectsFound);
        Assert.Single(result.Unused);
    }

    [Fact]
    public async Task A_corrupt_assets_file_is_skipped_not_fatal()
    {
        using var s = new SandboxDirectory();
        var packages = Path.Combine(s.Root, "packages");
        Package(s, "a", "1.0.0");
        var obj = s.CreateDirectory(Path.Combine("code", "broken", "obj"));
        File.WriteAllText(Path.Combine(obj, "project.assets.json"), "{ not json");

        var result = await NuGetReachability.AnalyseAsync([Path.Combine(s.Root, "code")], packages);

        Assert.Equal(0, result.ProjectsFound);
        Assert.Single(result.Unused);
    }

    [Fact]
    public async Task Dependency_folders_are_not_searched_for_projects()
    {
        using var s = new SandboxDirectory();
        var packages = Path.Combine(s.Root, "packages");
        Package(s, "a", "1.0.0");
        var hidden = s.CreateDirectory(Path.Combine("code", "node_modules", "x", "obj"));
        File.WriteAllText(Path.Combine(hidden, "project.assets.json"),
            JsonSerializer.Serialize(new { libraries = new { }, packageFolders = new Dictionary<string, object> { [packages + "\\"] = new { } } }));

        var result = await NuGetReachability.AnalyseAsync([Path.Combine(s.Root, "code")], packages);

        Assert.Equal(0, result.ProjectsFound);
    }

    [Fact]
    public async Task A_missing_packages_folder_gives_an_empty_answer()
    {
        using var s = new SandboxDirectory();

        var result = await NuGetReachability.AnalyseAsync([s.Root], Path.Combine(s.Root, "nope"));

        Assert.Equal(0, result.VersionsCached);
        Assert.Empty(result.Unused);
    }

    [Fact]
    public async Task Packs_the_SDK_manages_are_never_judged_unused()
    {
        using var s = new SandboxDirectory();
        var packages = Path.Combine(s.Root, "packages");
        Package(s, "microsoft.netcore.app.runtime.win-x64", "10.0.12");
        Package(s, "microsoft.windowsdesktop.app.ref", "7.0.20");
        Package(s, "microsoft.build.traversal", "4.1.0");
        Package(s, "serilog", "3.1.0");
        Project(s, "api", packages);

        var result = await NuGetReachability.AnalyseAsync([Path.Combine(s.Root, "code")], packages);

        Assert.Equal(["serilog/3.1.0"], result.Unused.Select(u => $"{u.Id}/{u.Version}"));
        Assert.Equal(3, result.SdkPacks.Count);
    }

    [Fact]
    public async Task Download_dependencies_count_as_used()
    {
        using var s = new SandboxDirectory();
        var packages = Path.Combine(s.Root, "packages");
        Package(s, "some.tool.pack", "2.0.0");

        var json = JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["version"] = 4,
            ["libraries"] = new Dictionary<string, object>(),
            ["packageFolders"] = new Dictionary<string, object> { [packages + Path.DirectorySeparatorChar] = new { } },
            ["project"] = new Dictionary<string, object>
            {
                ["frameworks"] = new Dictionary<string, object>
                {
                    ["net10.0"] = new Dictionary<string, object>
                    {
                        ["downloadDependencies"] = new[] { new { name = "Some.Tool.Pack", version = "[2.0.0, 2.0.0]" } }
                    }
                }
            }
        });
        var obj = s.CreateDirectory(Path.Combine("code", "p", "obj"));
        File.WriteAllText(Path.Combine(obj, "project.assets.json"), json);

        var result = await NuGetReachability.AnalyseAsync([Path.Combine(s.Root, "code")], packages);

        Assert.Empty(result.Unused);
    }
}
