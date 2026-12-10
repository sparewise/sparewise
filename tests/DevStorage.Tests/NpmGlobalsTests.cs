using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>npm global packages, read from generated folders only; npm is never run.</summary>
public sealed class NpmGlobalsTests
{
    private static void Package(SandboxDirectory box, string folder, string json, int bytes)
    {
        box.CreateFile(Path.Combine("npm", folder, "package.json"), 0);
        File.WriteAllText(Path.Combine(box.Root, "npm", folder, "package.json"), json);
        box.CreateFile(Path.Combine("npm", folder, "dist", "index.js"), bytes);
    }

    [Fact]
    public void Lists_plain_and_scoped_packages_largest_first_with_their_data_folder()
    {
        using var box = new SandboxDirectory();
        Package(box, "openclaw", """{"name":"openclaw","version":"2026.3.31"}""", 3000);
        Package(box, Path.Combine("@openai", "codex"), """{"name":"@openai/codex","version":"1.2.0"}""", 5000);
        Package(box, "npm", """{"name":"npm","version":"10.0.0"}""", 9000);           // part of Node
        Package(box, "broken", "not json", 100);                                      // unreadable: skipped
        box.CreateFile(Path.Combine("home", ".openclaw", "config.json"), 700);

        var found = NpmGlobals.List(Path.Combine(box.Root, "npm"), Path.Combine(box.Root, "home"));

        Assert.Equal(["@openai/codex", "openclaw"], found.Select(p => p.Name));
        var claw = found[1];
        Assert.Equal("2026.3.31", claw.Version);
        Assert.True(claw.Bytes >= 3000);
        Assert.Equal(Path.Combine(box.Root, "home", ".openclaw"), claw.DataFolder);
        Assert.Equal(700, claw.DataBytes);
        Assert.Null(found[0].DataFolder);
    }

    [Theory]
    [InlineData("openclaw", true)]
    [InlineData("@openai/codex", true)]
    [InlineData("a & del x", false)]
    [InlineData("x\" y", false)]
    [InlineData("../evil", false)]
    [InlineData("", false)]
    public void Only_plain_package_names_are_accepted(string name, bool safe) =>
        Assert.Equal(safe, NpmGlobals.IsSafeName(name));

    [Fact]
    public async Task Uninstall_runs_npm_and_succeeds_only_when_the_folder_is_gone()
    {
        using var box = new SandboxDirectory();
        Package(box, "tool", """{"name":"tool","version":"1.0.0"}""", 10);
        var package = NpmGlobals.List(Path.Combine(box.Root, "npm"), box.Root).Single();
        var calls = new List<string>();

        Assert.False(await NpmGlobals.UninstallAsync(package, (p, a) => { calls.Add(p + " " + a); return Task.FromResult(true); }));
        Assert.True(await NpmGlobals.UninstallAsync(package, (_, _) => { Directory.Delete(package.Folder, true); return Task.FromResult(true); }));
        Assert.Equal([NpmGlobals.Shell + " " + NpmGlobals.ShellArgs("npm uninstall -g tool")], calls);

        Assert.False(await NpmGlobals.UninstallAsync(package with { Name = "a & del x" }, (_, _) => throw new InvalidOperationException("never run")));
    }
}
