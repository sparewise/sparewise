using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>The drive map as it fills in, on generated folders.</summary>
public sealed class LiveMapTests
{
    /// <summary>Collects reports on the calling thread, unlike Progress, which posts them later.</summary>
    private sealed class Collect<T> : IProgress<T>
    {
        public List<T> Reports { get; } = [];
        public void Report(T value) { lock (Reports) Reports.Add(value); }
    }

    [Fact]
    public void Live_totals_end_exactly_at_the_finished_map_and_never_shrink()
    {
        using var s = new SandboxDirectory();
        for (var i = 0; i < 200; i++) s.CreateFile($"videos/clips{i % 20}/c{i}.bin", 3000);
        for (var i = 0; i < 100; i++) s.CreateFile($"games/save{i}.bin", 1000);
        s.CreateFile("note.txt", 50);
        var live = new Collect<LiveMap>();

        var tree = FolderTreeBuilder.Build(s.Root, null, default, live);

        var last = live.Reports[^1];
        Assert.Equal(tree.Root.Children.Select(c => (c.Name, c.Bytes)), last.Folders);
        Assert.Equal(50, last.OwnFilesBytes);
        Assert.Equal(("videos", 600_000L), last.Folders[0]);

        // Each folder's running total only grows from one picture to the next.
        foreach (var name in new[] { "videos", "games" })
        {
            var seen = live.Reports.Select(r => r.Folders.FirstOrDefault(f => f.Name == name).Bytes).ToList();
            Assert.Equal(seen.Order(), seen);
        }
    }
}
