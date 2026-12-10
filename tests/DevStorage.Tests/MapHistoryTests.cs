using DevStorage.Core.History;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class MapHistoryTests
{
    private static readonly DateTime Monday = new(2026, 9, 28, 9, 0, 0, DateTimeKind.Utc);

    private static FolderNode Child(FolderNode parent, string name) => parent.Children.Single(c => c.Name == name);

    [Fact]
    public void A_folder_that_grew_shows_how_much_since_the_earlier_map()
    {
        using var s = new SandboxDirectory();
        using var history = new SandboxDirectory();
        s.CreateFile("games/a.bin", 3000);
        s.CreateFile("videos/a.bin", 2000);
        s.CreateFile("tiny/a.bin", 10);

        var first = FolderTreeBuilder.Build(s.Root).Root;
        MapHistory.Save(history.Root, MapHistory.Take(first, Monday, minimumBytes: 1000));

        s.CreateFile("games/b.bin", 5000);          // games grew by 5,000
        File.Delete(Path.Combine(s.Root, "videos", "a.bin"));
        s.CreateFile("videos/small.bin", 500);      // videos shrank by 1,500
        s.CreateFile("newstuff/a.bin", 4000);       // did not exist
        var second = FolderTreeBuilder.Build(s.Root).Root;

        var baseline = MapHistory.Baseline(history.Root, second.FullPath, Monday.AddDays(7));
        Assert.NotNull(baseline);

        var games = MapHistory.Change(baseline!, second, Child(second, "games"));
        Assert.Equal((ChangeKind.Measured, 5000L), (games.Kind, games.Delta));
        Assert.Equal(-1500, MapHistory.Change(baseline!, second, Child(second, "videos")).Delta);
        Assert.Equal(ChangeKind.WasSmall, MapHistory.Change(baseline!, second, Child(second, "newstuff")).Kind);
        Assert.Equal(ChangeKind.WasSmall, MapHistory.Change(baseline!, second, Child(second, "tiny")).Kind);
    }

    [Fact]
    public void Only_a_map_at_least_a_day_old_is_compared_with_and_a_rerun_replaces_the_last_hour()
    {
        using var s = new SandboxDirectory();
        using var history = new SandboxDirectory();
        s.CreateFile("a/x.bin", 2000);
        var tree = FolderTreeBuilder.Build(s.Root).Root;

        MapHistory.Save(history.Root, MapHistory.Take(tree, Monday, 1000));
        Assert.Null(MapHistory.Baseline(history.Root, tree.FullPath, Monday.AddHours(3)));   // too recent to say "this week"

        MapHistory.Save(history.Root, MapHistory.Take(tree, Monday.AddDays(2), 1000));
        MapHistory.Save(history.Root, MapHistory.Take(tree, Monday.AddDays(2).AddMinutes(10), 1000));   // replaces, not adds

        var baseline = MapHistory.Baseline(history.Root, tree.FullPath, Monday.AddDays(2).AddHours(1));
        Assert.Equal(Monday, baseline!.TakenUtc);
        var file = Directory.GetFiles(history.Root).Single();
        Assert.Equal(2, System.Text.Json.JsonSerializer.Deserialize<List<MapSnapshot>>(File.ReadAllText(file))!.Count);
    }

    [Fact]
    public void Folders_deeper_than_kept_are_not_compared_and_a_damaged_history_is_ignored()
    {
        using var s = new SandboxDirectory();
        using var history = new SandboxDirectory();
        s.CreateFile("1/2/3/4/5/6/7/deep.bin", 5000);
        var tree = FolderTreeBuilder.Build(s.Root).Root;
        MapHistory.Save(history.Root, MapHistory.Take(tree, Monday, 1000));
        var baseline = MapHistory.Baseline(history.Root, tree.FullPath, Monday.AddDays(1))!;

        var six = Child(Child(Child(Child(Child(Child(tree, "1"), "2"), "3"), "4"), "5"), "6");
        Assert.Equal(ChangeKind.Measured, MapHistory.Change(baseline, tree, six.Parent!).Kind);   // depth 5: kept
        Assert.Equal(ChangeKind.NotRecorded, MapHistory.Change(baseline, tree, six).Kind);        // depth 6: not

        File.WriteAllText(Directory.GetFiles(history.Root).Single(), "{ not json");
        Assert.Null(MapHistory.Baseline(history.Root, tree.FullPath, Monday.AddDays(1)));
    }

    [Fact]
    public void Two_folders_whose_names_differ_only_by_a_dash_keep_their_own_history()
    {
        // my-app and my_app share a history file name; each must still compare only with its own earlier map.
        using var s = new SandboxDirectory();
        using var history = new SandboxDirectory();
        s.CreateFile("my-app/a.bin", 5000);
        s.CreateFile("my_app/b.bin", 9000);
        var dash = FolderTreeBuilder.Build(Path.Combine(s.Root, "my-app")).Root;
        var underscore = FolderTreeBuilder.Build(Path.Combine(s.Root, "my_app")).Root;

        MapHistory.Save(history.Root, MapHistory.Take(dash, Monday, 1000));
        MapHistory.Save(history.Root, MapHistory.Take(underscore, Monday.AddDays(1), 1000));

        Assert.Equal(Monday, MapHistory.Baseline(history.Root, dash.FullPath, Monday.AddDays(8))!.TakenUtc);
        Assert.Equal(Monday.AddDays(1), MapHistory.Baseline(history.Root, underscore.FullPath, Monday.AddDays(8))!.TakenUtc);
    }
}
