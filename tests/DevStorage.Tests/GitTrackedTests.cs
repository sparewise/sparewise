using DevStorage.Core.Scanning;
using Xunit;

namespace DevStorage.Tests;

[Collection("GitTracked")]
public sealed class GitTrackedTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gittracked-" + Guid.NewGuid().ToString("N"));
    private readonly Func<string, string[], bool?> _original = GitTracked.PrintsAnything;

    public void Dispose()
    {
        GitTracked.PrintsAnything = _original;
        try { Directory.Delete(_root, true); } catch (IOException) { }
    }

    [Fact]
    public void A_committed_dist_folder_is_never_build_output()
    {
        var project = Path.Combine(_root, "app");
        Directory.CreateDirectory(Path.Combine(project, ".git"));
        Directory.CreateDirectory(Path.Combine(project, "dist"));
        Directory.CreateDirectory(Path.Combine(project, "build"));
        File.WriteAllText(Path.Combine(project, "package.json"), "{}");
        string[]? asked = null;
        GitTracked.PrintsAnything = (repo, args) => { asked = args; return args[^1] == "dist"; };

        Assert.False(ProjectScanner.IsArtifact(Path.Combine(project, "dist"), project));
        Assert.Equal(["ls-files", "-z", "--", "dist"], asked);
        Assert.True(ProjectScanner.IsArtifact(Path.Combine(project, "build"), project));
    }

    [Fact]
    public void A_folder_git_tracks_nothing_in_stays_build_output()
    {
        var project = Path.Combine(_root, "plain");
        Directory.CreateDirectory(Path.Combine(project, "dist"));
        File.WriteAllText(Path.Combine(project, "package.json"), "{}");
        GitTracked.PrintsAnything = (_, _) => false;
        Assert.True(ProjectScanner.IsArtifact(Path.Combine(project, "dist"), project));
        GitTracked.PrintsAnything = (_, _) => null;   // git could not be asked: the other rules decide
        Assert.True(ProjectScanner.IsArtifact(Path.Combine(project, "dist"), project));
    }
}
