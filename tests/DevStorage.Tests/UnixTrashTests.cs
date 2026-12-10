using DevStorage.Core.Cleanup;

namespace DevStorage.Tests;

/// <summary>
/// The Trash logic runs on any OS against a trash folder inside the sandbox,
/// so the Linux and macOS layouts are tested on Windows too.
/// </summary>
public sealed class UnixTrashTests
{
    [Fact]
    public void Freedesktop_writes_the_info_file_and_moves_the_folder()
    {
        using var s = new SandboxDirectory();
        var cache = s.CreateDirectory("npm-cache");
        s.CreateFile(Path.Combine("npm-cache", "a.bin"), 100);
        var trash = Path.Combine(s.Root, "Trash");

        Assert.True(UnixTrash.MoveFreedesktop(cache, trash, new DateTime(2026, 9, 27, 8, 30, 0)));

        Assert.False(Directory.Exists(cache));
        Assert.True(File.Exists(Path.Combine(trash, "files", "npm-cache", "a.bin")));
        var info = File.ReadAllText(Path.Combine(trash, "info", "npm-cache.trashinfo"));
        Assert.StartsWith("[Trash Info]\n", info);
        Assert.Contains("DeletionDate=2026-09-27T08:30:00", info);
        Assert.Contains("Path=", info);
    }

    [Fact]
    public void A_second_item_with_the_same_name_gets_a_unique_name()
    {
        using var s = new SandboxDirectory();
        var trash = Path.Combine(s.Root, "Trash");
        var first = s.CreateDirectory(Path.Combine("a", "cache"));
        var second = s.CreateDirectory(Path.Combine("b", "cache"));

        Assert.True(UnixTrash.MoveFreedesktop(first, trash));
        Assert.True(UnixTrash.MoveFreedesktop(second, trash));

        Assert.True(Directory.Exists(Path.Combine(trash, "files", "cache")));
        Assert.True(Directory.Exists(Path.Combine(trash, "files", "cache 2")));
        Assert.True(File.Exists(Path.Combine(trash, "info", "cache 2.trashinfo")));
    }

    [Fact]
    public void A_missing_folder_is_refused_and_leaves_no_record()
    {
        using var s = new SandboxDirectory();
        var trash = Path.Combine(s.Root, "Trash");

        Assert.False(UnixTrash.MoveFreedesktop(Path.Combine(s.Root, "gone"), trash));
        Assert.False(Directory.Exists(Path.Combine(trash, "info")) &&
                     Directory.EnumerateFiles(Path.Combine(trash, "info")).Any());
    }

    [Fact]
    public void Mac_layout_moves_into_the_trash_folder()
    {
        using var s = new SandboxDirectory();
        var cache = s.CreateDirectory("pip");
        var trash = Path.Combine(s.Root, ".Trash");

        Assert.True(UnixTrash.MoveMac(cache, trash));
        Assert.True(Directory.Exists(Path.Combine(trash, "pip")));
    }

    [Fact]
    public void Paths_are_percent_encoded_except_slashes()
    {
        Assert.Equal("/home/bob/My%20Cache/%C3%A9", UnixTrash.EncodePath("/home/bob/My Cache/é"));
    }
}
