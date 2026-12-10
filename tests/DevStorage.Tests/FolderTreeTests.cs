using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class FolderTreeTests
{
    [Fact]
    public void Every_folder_adds_up_its_files_and_subfolders()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("a/one.bin", 1000);
        s.CreateFile("a/deep/two.bin", 3000);
        s.CreateFile("b/three.bin", 500);
        s.CreateFile("top.bin", 100);
        s.CreateDirectory("empty");

        var tree = FolderTreeBuilder.Build(s.Root);
        var root = tree.Root;

        Assert.Equal(4600, root.Bytes);
        Assert.Equal(100, root.OwnFilesBytes);
        Assert.Equal(4, root.FileCount);
        Assert.Equal(5, tree.FolderCount);   // root, a, a/deep, b, empty

        var a = root.Children[0];
        Assert.Equal("a", a.Name);
        Assert.Equal(4000, a.Bytes);
        Assert.Equal(1000, a.OwnFilesBytes);
        Assert.Equal(Path.Combine(s.Root, "a", "deep"), a.Children[0].FullPath);
    }

    [Fact]
    public void Subfolders_are_listed_largest_first()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("small/f.bin", 10);
        s.CreateFile("large/f.bin", 5000);
        s.CreateFile("middle/f.bin", 700);

        var names = FolderTreeBuilder.Build(s.Root).Root.Children.Select(c => c.Name);

        Assert.Equal(["large", "middle", "small"], names);
    }

    [Fact]
    public void A_wide_and_deep_tree_is_counted_exactly_despite_parallel_walks()
    {
        using var s = new SandboxDirectory();
        long expected = 0;
        for (var i = 0; i < 12; i++)
        for (var j = 0; j < 6; j++)
        {
            s.CreateFile($"d{i}/e{j}/f{k(i, j)}/x.bin", 10 + i + j);
            expected += 10 + i + j;
        }

        var tree = FolderTreeBuilder.Build(s.Root);

        Assert.Equal(expected, tree.Root.Bytes);
        Assert.Equal(72, tree.Root.FileCount);

        static int k(int i, int j) => i * 10 + j;
    }

    [Fact]
    public void A_junction_is_not_followed_so_nothing_is_counted_twice()
    {
        using var s = new SandboxDirectory();
        var target = Path.GetDirectoryName(s.CreateFile("real/big.bin", 4000))!;
        var link = Path.Combine(s.Root, "link");
        Assert.True(LinkMaker.TryLink(link, target), "Could not create the link; the test would prove nothing.");

        var tree = FolderTreeBuilder.Build(s.Root);

        Assert.Equal(4000, tree.Root.Bytes);
        Assert.DoesNotContain(tree.Root.Children, c => c.Name == "link");
    }

    [Fact]
    public void Mapping_leaves_every_files_last_access_time_alone()
    {
        using var s = new SandboxDirectory();
        var file = s.CreateFile("a/model.bin", 2048);
        var old = new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastAccessTimeUtc(file, old);

        FolderTreeBuilder.Build(s.Root);

        Assert.Equal(old, File.GetLastAccessTimeUtc(file));
    }

    [Fact]
    public void A_missing_root_maps_to_an_empty_tree()
    {
        var tree = FolderTreeBuilder.Build(Path.Combine(Path.GetTempPath(), "ds-missing-" + Guid.NewGuid().ToString("N")));

        Assert.Equal(0, tree.Root.Bytes);
        Assert.Empty(tree.Root.Children);
    }
}
