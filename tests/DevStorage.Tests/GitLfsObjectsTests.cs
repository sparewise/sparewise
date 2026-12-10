using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>Git LFS stores: measured by file sizes only, reported from 50 MB, with git lfs prune for each.</summary>
public sealed class GitLfsObjectsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lfs-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string Repo(string name, long lfsBytes)
    {
        var repo = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.Combine(repo, ".git", "objects"));
        if (lfsBytes > 0)
        {
            var store = Path.Combine(repo, ".git", "lfs", "objects", "ab", "cd");
            Directory.CreateDirectory(store);
            using var f = File.Create(Path.Combine(store, "abcd1234"));
            f.SetLength(lfsBytes);
        }
        return repo;
    }

    [Fact]
    public void Only_stores_from_the_threshold_are_reported_with_the_prune_command()
    {
        var big = Repo("big", 2000);
        Repo("small", 10);
        Repo("none", 0);
        var found = GitLfsObjects.Measure(GitLooseObjects.Find(_root), fromBytes: 1000);
        var r = Assert.Single(found);
        Assert.Equal(big, r.Repository);
        Assert.Equal(2000, r.LfsBytes);
        Assert.Equal(1, r.LfsCount);
        Assert.Equal($"git -C \"{big}\" lfs prune --verify-remote", r.Command);
    }
}
