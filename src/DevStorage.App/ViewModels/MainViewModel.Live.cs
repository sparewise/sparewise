using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using DevStorage.Core.Analysis;

namespace DevStorage.App.ViewModels;

/// <summary>
/// Home > Right now: processor, memory, free space and network with a one-minute trend line each.
/// Sampled once a second only while the tab is open; read-only, like the memory report.
/// </summary>
public partial class MainViewModel
{
    public const int HomeLiveTab = 4;
    public bool IsHomeLiveTab => HomeTab == HomeLiveTab;

    private const int LivePoints = 60;
    private const double TrendWidth = 240, TrendHeight = 36;
    private readonly Queue<double> _cpuTrend = new(), _memTrend = new(), _netTrend = new(), _diskTrend = new();
    private LiveStats? _live;
    private int _liveReadings;
    private System.Windows.Threading.DispatcherTimer? _liveTimer;

    /// <summary>The sampler; replaceable for tests.</summary>
    public Func<LiveSample>? LiveSampler { get; init; }

    [ObservableProperty] private string _liveCpuText = "";
    [ObservableProperty] private string _liveMemoryText = "";
    [ObservableProperty] private string _liveDriveText = "";
    [ObservableProperty] private string _liveNetworkText = "";
    [ObservableProperty] private string _liveCpuTrend = "";
    [ObservableProperty] private string _liveMemoryTrend = "";
    [ObservableProperty] private string _liveNetworkTrend = "";
    [ObservableProperty] private string _liveDiskText = "";
    [ObservableProperty] private string _liveDiskTrend = "";

    partial void OnHomeTabChanged(int value)
    {
        OnPropertyChanged(nameof(IsHomeLiveTab));
        UpdateLive();
    }

    /// <summary>Samples only while Right now is in view: another tab or another section stops it.</summary>
    private void UpdateLive()
    {
        if (IsHomeLiveTab && IsHomeSection) StartLive(); else StopLive();
    }

    private void StartLive()
    {
        if (_liveTimer is not null) return;
        _live ??= new LiveStats();
        TakeLiveSample();
        if (System.Windows.Application.Current is null) return;   // tests sample by hand
        _liveTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _liveTimer.Tick += (_, _) => TakeLiveSample();
        _liveTimer.Start();
    }

    private void StopLive()
    {
        _liveTimer?.Stop();
        _liveTimer = null;
        // Reopened later, the first reading must not average over the whole time it was closed.
        _live = null;
        _liveReadings = 0;
        _cpuTrend.Clear();
        _memTrend.Clear();
        _netTrend.Clear();
        _diskTrend.Clear();
        LiveCpuTrend = LiveMemoryTrend = LiveNetworkTrend = LiveDiskTrend = "";
    }

    /// <summary>One reading, added to the trend lines.</summary>
    public void TakeLiveSample()
    {
        LiveSample s;
        try { s = (LiveSampler ?? (_live ??= new LiveStats()).Sample)(); }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or InvalidOperationException) { return; }

        var culture = CultureInfo.CurrentCulture;
        // The processor and network rates need two readings: the first says so instead of showing 0 %,
        // and stays off those trend lines, which would otherwise start with a dip that never happened.
        var first = _liveReadings++ == 0;
        LiveCpuText = first
            ? Localizer.T("Processor: measuring...")
            : Localizer.F("Processor: {0}% busy", Math.Round(s.CpuPercent).ToString(culture));
        LiveMemoryText = Localizer.F("Memory: {0} of {1} in use ({2}%)",
            LocationRowViewModel.FormatSize(s.MemoryUsedBytes), LocationRowViewModel.FormatSize(s.MemoryTotalBytes), Math.Round(s.MemoryPercent).ToString(culture));
        LiveDriveText = Localizer.F("Drive: {0} free of {1}",
            LocationRowViewModel.FormatSize(s.DriveFreeBytes), LocationRowViewModel.FormatSize(s.DriveTotalBytes));
        LiveNetworkText = Localizer.F("Network: {0}/s down, {1}/s up",
            LocationRowViewModel.FormatSize((long)s.DownBytesPerSecond), LocationRowViewModel.FormatSize((long)s.UpBytesPerSecond));
        // What is being written to the drive right now: the question behind "why is my disk filling up while I watch?"
        LiveDiskText = first
            ? Localizer.T("Disk activity: measuring...")
            : Localizer.F("Disk activity: {0}/s written, {1}/s read",
                LocationRowViewModel.FormatSize((long)s.DiskWriteBytesPerSecond), LocationRowViewModel.FormatSize((long)s.DiskReadBytesPerSecond));

        LiveMemoryTrend = Push(_memTrend, s.MemoryPercent, 100);
        if (first) return;
        LiveCpuTrend = Push(_cpuTrend, s.CpuPercent, 100);
        LiveNetworkTrend = Push(_netTrend, s.DownBytesPerSecond + s.UpBytesPerSecond, null);
        LiveDiskTrend = Push(_diskTrend, s.DiskWriteBytesPerSecond + s.DiskReadBytesPerSecond, null);
    }

    /// <summary>Adds a value and returns the trend line as polyline points ("x,y x,y ..."), scaled to its maximum.</summary>
    public static string Push(Queue<double> trend, double value, double? max)
    {
        trend.Enqueue(value);
        while (trend.Count > LivePoints) trend.Dequeue();
        var top = max ?? Math.Max(1, trend.Max());
        var step = TrendWidth / (LivePoints - 1);
        var offset = LivePoints - trend.Count;
        return string.Join(" ", trend.Select((v, i) =>
            ((offset + i) * step).ToString("0.#", CultureInfo.InvariantCulture) + "," +
            (TrendHeight - Math.Clamp(v / top, 0, 1) * TrendHeight).ToString("0.#", CultureInfo.InvariantCulture)));
    }
}
