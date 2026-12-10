using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>Media files and duplicates created in a sandbox; personal folders are never read.</summary>
public sealed class MediaReportTests
{
    [Fact]
    public async Task Large_media_is_listed_and_small_or_non_media_files_are_not()
    {
        using var s = new SandboxDirectory();
        s.CreateFile(Path.Combine("Videos", "stream.mp4"), 3000);
        s.CreateFile(Path.Combine("Videos", "tiny.mp4"), 10);
        s.CreateFile(Path.Combine("Videos", "notes.txt"), 5000);

        var report = await MediaReport.AnalyseAsync([Path.Combine(s.Root, "Videos")], minimumBytes: 1000, findDuplicates: false);

        var file = Assert.Single(report.Largest);
        Assert.EndsWith("stream.mp4", file.Path);
        Assert.False(file.CloudOnly);
    }

    [Fact]
    public async Task The_same_export_saved_twice_is_reported_as_a_duplicate()
    {
        using var s = new SandboxDirectory();
        var bytes = new byte[40 * 1024 * 1024];   // above the duplicate finder's minimum
        new Random(7).NextBytes(bytes);
        var a = Path.Combine(s.CreateDirectory("Videos"), "final.mp4");
        var b = Path.Combine(s.CreateDirectory("Desktop"), "final (1).mp4");
        File.WriteAllBytes(a, bytes);
        File.WriteAllBytes(b, bytes);

        var report = await MediaReport.AnalyseAsync(
            [Path.Combine(s.Root, "Videos"), Path.Combine(s.Root, "Desktop")], minimumBytes: 1);

        var set = Assert.Single(report.Duplicates);
        Assert.Equal(2, set.Paths.Count);
        Assert.Equal(bytes.Length, report.DuplicateBytes);
        Assert.True(File.Exists(a) && File.Exists(b));   // report only
    }
}
