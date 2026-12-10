using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class AppLeftoversTests
{
    [Fact]
    public void Removed_apps_are_those_seen_before_and_gone_now()
    {
        var removed = AppLeftovers.Removed(
            [new("Game", "Studio"), new("Editor", null), new("Chat", "Chat Inc")],
            [new("Editor", null)]);

        Assert.Equal(["Game", "Chat"], removed.Select(r => r.Name));
    }

    [Fact]
    public void Folders_named_exactly_after_a_removed_app_are_found_with_their_size()
    {
        using var s = new SandboxDirectory();
        var roaming = Path.Combine(s.Root, "Roaming");
        var local = Path.Combine(s.Root, "Local");
        s.CreateFile("Roaming/Game/saves/slot1.dat", 3000);
        s.CreateFile("Local/Studio/Game/shaders.bin", 5000);
        s.CreateFile("Local/Gamer/profile.dat", 900);   // similar name: never matched
        s.AgeAll(TimeSpan.FromDays(90));

        var found = AppLeftovers.Find([new("Game", "Studio")], [], [roaming, local]);

        Assert.Equal([5000L, 3000L], found.Select(f => f.Bytes));
        Assert.DoesNotContain(found, f => f.Path.Contains("Gamer"));
    }

    [Fact]
    public void A_folder_an_installed_app_uses_under_a_longer_name_is_not_a_leftover()
    {
        // An update renamed "Zoom" to "Zoom Workplace", which still keeps its data in the Zoom folder.
        using var s = new SandboxDirectory();
        var roaming = Path.Combine(s.Root, "Roaming");
        s.CreateFile("Roaming/Zoom/data/settings.dat", 100);
        s.AgeAll(TimeSpan.FromDays(90));

        Assert.Empty(AppLeftovers.Find([new("Zoom", null)], [new("Zoom Workplace", "Zoom Video Communications, Inc.")], [roaming]));
        Assert.Single(AppLeftovers.Find([new("Zoom", null)], [new("Zoomify", null)], [roaming]));   // a longer word is not the same name
    }

    [Fact]
    public void A_folder_written_in_the_last_month_is_not_a_leftover()
    {
        using var s = new SandboxDirectory();
        var roaming = Path.Combine(s.Root, "Roaming");
        s.CreateFile("Roaming/Game/old.dat", 100);
        s.AgeAll(TimeSpan.FromDays(90));
        s.CreateFile("Roaming/Game/today.log", 10);           // something still writes here

        Assert.Empty(AppLeftovers.Find([new("Game", null)], [], [roaming]));
    }

    [Fact]
    public void A_name_still_used_by_an_installed_app_is_never_a_leftover()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("Roaming/Tools/settings.json", 100);

        var found = AppLeftovers.Find([new("Tools", null)], [new("Other app", "Tools")], [Path.Combine(s.Root, "Roaming")]);

        Assert.Empty(found);
    }

    [Theory]
    [InlineData("Microsoft", false)]
    [InlineData("Google", false)]
    [InlineData("Temp", false)]
    [InlineData("ab", false)]
    [InlineData("bad/name", false)]
    [InlineData("Blender", true)]
    [InlineData("Some Game 2", true)]
    public void Shared_or_unsafe_names_are_never_matched(string name, bool safe) =>
        Assert.Equal(safe, AppLeftovers.IsSafeName(name));

    [Fact]
    public void A_shared_publisher_folder_alone_is_never_offered()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("Local/Google/Chrome/x.bin", 100);

        var found = AppLeftovers.Find([new("Google", null)], [], [Path.Combine(s.Root, "Local")]);

        Assert.Empty(found);
    }

    [Fact]
    public void Finding_leftovers_changes_nothing()
    {
        using var s = new SandboxDirectory();
        var file = s.CreateFile("Roaming/Game/a.dat", 100);
        var before = Directory.GetFileSystemEntries(s.Root, "*", SearchOption.AllDirectories).Order().ToList();

        AppLeftovers.Find([new("Game", null)], [], [Path.Combine(s.Root, "Roaming")]);

        Assert.Equal(before, Directory.GetFileSystemEntries(s.Root, "*", SearchOption.AllDirectories).Order().ToList());
        Assert.True(File.Exists(file));
    }
}
