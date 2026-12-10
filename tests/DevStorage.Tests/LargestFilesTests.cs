using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class LargestFilesTests
{
    [Fact]
    public void Only_the_largest_files_are_kept_largest_first_with_their_kind()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("Videos/trip.mp4", 9000);
        s.CreateFile("Downloads/setup.exe", 7000);
        s.CreateFile("Backup/old.zip", 5000);
        s.CreateFile("Notes/todo.txt", 100);
        s.CreateFile("Deep/a/b/c/d/disk.iso", 8000);

        var files = LargestFiles.Find(s.Root, top: 3);

        Assert.Equal(["trip.mp4", "disk.iso", "setup.exe"], files.Select(f => Path.GetFileName(f.Path)));
        Assert.Equal([FileKind.Video, FileKind.DiskImage, FileKind.Installer], files.Select(f => f.Kind));
        Assert.Equal(9000, files[0].Bytes);
    }

    [Fact]
    public void Links_are_not_followed_so_a_file_is_not_listed_twice()
    {
        using var s = new SandboxDirectory();
        var target = Path.GetDirectoryName(s.CreateFile("real/big.mkv", 6000))!;
        Assert.True(LinkMaker.TryLink(Path.Combine(s.Root, "link"), target), "Could not create the link; the test would prove nothing.");

        Assert.Single(LargestFiles.Find(s.Root));
    }

    [Fact]
    public void Finding_large_files_leaves_their_last_access_time_alone()
    {
        using var s = new SandboxDirectory();
        var file = s.CreateFile("a/movie.mp4", 4000);
        var old = new DateTime(2023, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        File.SetLastAccessTimeUtc(file, old);

        LargestFiles.Find(s.Root);

        Assert.Equal(old, File.GetLastAccessTimeUtc(file));
    }

    [Theory]
    [InlineData("a.MP4", FileKind.Video)]
    [InlineData("b.heic", FileKind.Picture)]
    [InlineData("c.vhdx", FileKind.DiskImage)]
    [InlineData("d.unknown", FileKind.Other)]
    public void Kinds_come_from_the_extension(string name, FileKind kind) => Assert.Equal(kind, LargestFiles.KindOf(name));
}
