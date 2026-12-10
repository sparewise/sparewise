using DevStorage.Core.Analysis;
using Xunit;

namespace DevStorage.Tests;

public sealed class GitLooseObjectsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gitloose-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private void Objects(string repo, string folder, int files, int bytes)
    {
        var dir = Path.Combine(_root, repo, ".git", "objects", folder);
        Directory.CreateDirectory(dir);
        for (var i = 0; i < files; i++) File.WriteAllBytes(Path.Combine(dir, $"{i:x38}"), new byte[bytes]);
    }

    [Fact]
    public void Counts_only_loose_object_folders_and_reports_big_ones()
    {
        Objects("busy", "ab", 3, 1000);
        Objects("busy", "0f", 2, 1000);
        Objects("busy", "pack", 1, 50_000);      // packs are not loose
        Objects("busy", "info", 1, 50_000);
        Objects("quiet", "12", 1, 10);
        Directory.CreateDirectory(Path.Combine(_root, "busy", "node_modules", "dep", ".git", "objects"));

        var repos = GitLooseObjects.Find(_root);
        Assert.Equal(2, repos.Count);

        var big = GitLooseObjects.Measure(repos, fromBytes: 1000);
        var busy = Assert.Single(big);
        Assert.Equal((5000L, 5), (busy.LooseBytes, busy.LooseCount));
        Assert.Equal($"git -C \"{Path.Combine(_root, "busy")}\" gc", busy.Command);
    }
}
