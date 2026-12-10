using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>A map from the drive's saved snapshot: none without a snapshot; the saved one needs no rights.</summary>
public sealed class SnapshotTreeTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "snap-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_folder, true); } catch (IOException) { } }

    [Fact]
    public void No_snapshot_means_no_tree()
    {
        Directory.CreateDirectory(_folder);
        Assert.Null(MftReader.TreeFromSnapshot(@"C:\", _folder));
        Assert.Null(MftReader.SnapshotTimeUtc(@"C:\", _folder));
    }

    [Fact]
    public void A_damaged_snapshot_is_ignored()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "C.mftsnap"), "not a snapshot");
        Assert.Null(MftReader.TreeFromSnapshot(@"C:\", _folder));
    }

    [Fact]
    public void The_real_snapshot_if_any_builds_a_tree_without_rights()
    {
        // Only when this PC already has one (left by an earlier elevated fast map); never makes one.
        if (MftReader.SnapshotTimeUtc(@"C:\") is null) return;
        var tree = MftReader.TreeFromSnapshot(@"C:\");
        Assert.NotNull(tree);
        Assert.True(tree!.Root.Bytes > 0);
        Assert.True(tree.FolderCount > 1000);
    }
}
