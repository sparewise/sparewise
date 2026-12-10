using DevStorage.App;
using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>
/// Opt-in (DS_VIDEO_TEST_DIR): runs the real pipeline on generated MP4s whose thumbnails Windows
/// has cached: an original, a smaller re-encoded copy, the same picture at a different length,
/// and a different video. Only the original and its copy may be grouped.
/// </summary>
public sealed class SimilarVideosRealTest
{
    [Fact]
    public void Generated_videos_group_only_the_real_copy()
    {
        if (Environment.GetEnvironmentVariable("DS_VIDEO_TEST_DIR") is not { Length: > 0 } dir) return;
        var videos = Directory.GetFiles(dir, "*.mp4")
            .Select(v => (Path: v, Hash: VideoFingerprint.FromCachedThumbnail(v), Seconds: SimilarVideos.Mp4Seconds(v)))
            .Where(v => Path.GetFileName(v.Path) != "fresh.mp4" || v.Hash is null)   // never previewed: must give no fingerprint
            .ToList();
        File.WriteAllLines(Path.Combine(dir, "result.txt"), videos.Select(v => $"{Path.GetFileName(v.Path)} hash={v.Hash:X16} seconds={v.Seconds}"));
        Assert.Null(videos.Single(v => Path.GetFileName(v.Path) == "fresh.mp4").Hash);
        videos = videos.Where(v => v.Hash is not null).ToList();
        Assert.Equal(4, videos.Count);
        var groups = SimilarVideos.Group(videos.Select(v => (v.Path, v.Hash!.Value, v.Seconds)).ToList());
        var group = Assert.Single(groups);
        Assert.Equal(["holiday-small-copy.mp4", "holiday.mp4"], group.Select(Path.GetFileName).Order());
    }
}
