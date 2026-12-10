using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>Duplicates in a person's own folders: smaller files, and never a hard link counted as a copy.</summary>
public sealed class FolderDuplicatesTests
{
    private static string Write(SandboxDirectory s, string relative, byte[] content)
    {
        var path = Path.Combine(s.Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        return path;
    }

    private static byte[] Content(int seed, int size)
    {
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    [Fact]
    public async Task Identical_photos_in_two_folders_are_found_and_different_ones_are_not()
    {
        using var s = new SandboxDirectory();
        var photo = Content(1, 2_000_000);
        Write(s, "Phone backup/IMG_001.jpg", photo);
        Write(s, "Holiday/IMG_001 copy.jpg", photo);
        Write(s, "Holiday/IMG_002.jpg", Content(2, 2_000_000));   // same size, other picture

        var sets = await new DuplicateFinder(minimumBytes: 1_000_000).FindAsync([s.Root]);

        var set = Assert.Single(sets);
        Assert.Equal(2, set.Paths.Count);
        Assert.Equal(2_000_000, set.RecoverableBytes);
    }

    [Fact]
    public async Task Files_below_the_minimum_are_not_compared()
    {
        using var s = new SandboxDirectory();
        var small = Content(3, 500_000);
        Write(s, "a/x.bin", small);
        Write(s, "b/x.bin", small);

        Assert.Empty(await new DuplicateFinder(minimumBytes: 1_000_000).FindAsync([s.Root]));
    }

    [Fact]
    public async Task A_hard_link_is_one_file_and_is_never_offered_as_a_duplicate()
    {
        using var s = new SandboxDirectory();
        var original = Write(s, "a/model.bin", Content(4, 2_000_000));
        var link = Path.Combine(s.Root, "b", "model.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        if (OperatingSystem.IsWindows()) CreateHardLink(link, original, IntPtr.Zero);
        else System.Diagnostics.Process.Start("ln", [original, link])!.WaitForExit();
        Assert.True(File.Exists(link), "Could not create the hard link; the test would prove nothing.");

        Assert.Empty(await new DuplicateFinder(minimumBytes: 1_000_000).FindAsync([s.Root]));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern bool CreateHardLink(string newLink, string existing, IntPtr security);

    [Fact]
    public async Task Comparing_files_leaves_their_last_access_time_alone()
    {
        using var s = new SandboxDirectory();
        var photo = Content(5, 1_500_000);
        var a = Write(s, "a/p.jpg", photo);
        var b = Write(s, "b/p.jpg", photo);
        var old = new DateTime(2024, 6, 7, 8, 9, 10, DateTimeKind.Utc);
        File.SetLastAccessTimeUtc(a, old);
        File.SetLastAccessTimeUtc(b, old);

        Assert.Single(await new DuplicateFinder(minimumBytes: 1_000_000).FindAsync([s.Root]));

        Assert.Equal(old, File.GetLastAccessTimeUtc(a));
        Assert.Equal(old, File.GetLastAccessTimeUtc(b));
    }
}
