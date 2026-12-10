using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Analysis;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>Home > Right now: live readings from Windows, read-only, with a one-minute trend line.</summary>
public sealed class LiveStatsTests
{
    [Fact]
    public void Readings_are_in_range_and_the_first_has_no_rate_yet()
    {
        var live = new LiveStats();
        var first = live.Sample();
        Assert.Equal(0, first.CpuPercent);
        Assert.Equal(0, first.DownBytesPerSecond);
        Assert.InRange(first.MemoryPercent, 0, 100);
        Assert.True(first.MemoryTotalBytes > 0);
        Assert.True(first.DriveTotalBytes > 0);

        Thread.Sleep(200);
        var second = live.Sample();
        Assert.InRange(second.CpuPercent, 0, 100);
        Assert.True(second.DownBytesPerSecond >= 0);
        Assert.True(second.DiskWriteBytesPerSecond >= 0);
        Assert.True(second.DiskReadBytesPerSecond >= 0);
    }

    [Fact]
    public void Disk_activity_is_shown_after_two_readings()
    {
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard())
        {
            LiveSampler = () => new LiveSample(10, 50, 8L << 30, 16L << 30, 100L << 30, 500L << 30, 0, 0, DiskReadBytesPerSecond: 2 << 20, DiskWriteBytesPerSecond: 30 << 20)
        };
        vm.HomeTab = MainViewModel.HomeLiveTab;
        Assert.Contains("measuring", vm.LiveDiskText);
        vm.TakeLiveSample();
        Assert.Contains("30", vm.LiveDiskText);   // 30 MB/s written leads the line
        Assert.NotEmpty(vm.LiveDiskTrend);
    }

    [Fact]
    public void The_trend_keeps_one_minute_and_scales_to_its_top()
    {
        var q = new Queue<double>();
        string points = "";
        for (var i = 0; i < 75; i++) points = MainViewModel.Push(q, i, 100);
        Assert.Equal(60, q.Count);
        Assert.Equal(60, points.Split(' ').Length);
        Assert.EndsWith("240,9.4", points);   // 74 of 100 near the top of a 36-high line
    }

    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<DevStorage.Core.Models.ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<DevStorage.Core.Models.ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    [Fact]
    public void Opening_the_tab_shows_the_readings()
    {
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard())
        {
            LiveSampler = () => new LiveSample(42, 50, 8L << 30, 16L << 30, 100L << 30, 500L << 30, 1024 * 1024, 0)
        };
        vm.HomeTab = MainViewModel.HomeLiveTab;

        Assert.True(vm.IsHomeLiveTab);
        Assert.False(vm.IsHomeOverviewTab);
        Assert.Contains("measuring", vm.LiveCpuText);   // the processor rate needs two readings
        vm.TakeLiveSample();
        Assert.Contains("42", vm.LiveCpuText);
        Assert.Contains("50", vm.LiveMemoryText);
        Assert.NotEmpty(vm.LiveCpuTrend);
    }
}
