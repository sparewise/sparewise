using System.Text.Json;

namespace DevStorage.Core.Analysis;

/// <summary>One measurement of an AI tool's folders.</summary>
public sealed record AiFolderSample(DateTime Utc, string ToolKey, long Bytes);

/// <summary>A tool whose folders grew fast enough to say so once.</summary>
public sealed record AiFastGrowth(AiTool Tool, long GrownBytes, TimeSpan Over);

/// <summary>
/// When to say "an AI tool is using space quickly". Free space is read every minute anyway; only when it falls
/// sharply while an AI tool runs are that tool's folders measured, and only a large growth within an hour is
/// reported, at most once per tool per day (remembered across restarts). Silence beats nagging.
/// </summary>
public sealed class AiGrowthGate
{
    public static readonly TimeSpan Window = TimeSpan.FromHours(1);
    public static readonly TimeSpan DropWindow = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan WarnInterval = TimeSpan.FromDays(1);

    private readonly List<(DateTime Utc, long Free)> _free = [];
    private readonly List<AiFolderSample> _samples = [];
    private readonly Dictionary<string, DateTime> _warned;
    private readonly string? _warnedPath;

    public AiGrowthGate(string? warnedPath = null)
    {
        _warnedPath = warnedPath;
        _warned = LoadWarned(warnedPath);
    }

    public static string DefaultWarnedPath => Path.Combine(AppPaths.DataDirectory, "ai-growth-warned.json");

    /// <summary>A sharp drop: the smaller of 2 GB and 1% of the drive.</summary>
    public static long DropThreshold(long totalBytes) => Math.Min(2L << 30, Math.Max(1, totalBytes / 100));

    /// <summary>A fast grower: the smaller of 5 GB and 5% of the drive, within an hour.</summary>
    public static long GrowthThreshold(long totalBytes) => Math.Min(5L << 30, Math.Max(1, totalBytes / 20));

    /// <summary>The AI tools that can be running now: their own program, or VS Code for an extension.</summary>
    public static IReadOnlyList<AiTool> RunningTools(IEnumerable<string> processNames)
    {
        var names = processNames.ToList();
        var agents = names.Select(MemoryReport.AgentOf).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var code = names.Any(n => n.Equals("Code", StringComparison.OrdinalIgnoreCase));
        return AiToolActivity.Tools.Where(t => (t.Agent is not null && agents.Contains(t.Agent)) || (t.HostedBy is not null && code)).ToList();
    }

    private DateTime? _watchUntilUtc;
    private DateTime? _lastMeasureUtc;
    public static readonly TimeSpan MeasureEvery = TimeSpan.FromMinutes(5);

    /// <summary>
    /// Records this minute's free space. True when folders should be measured now: free space fell sharply in the
    /// last 10 minutes (which starts an hour of watching), or watching continues and 5 minutes have passed.
    /// The caller still checks that an AI tool runs before measuring anything.
    /// </summary>
    public bool DropWorthLooking(DateTime nowUtc, long freeBytes, long totalBytes)
    {
        _free.Add((nowUtc, freeBytes));
        _free.RemoveAll(f => nowUtc - f.Utc > Window);
        var recentMax = _free.Where(f => nowUtc - f.Utc <= DropWindow).Max(f => f.Free);
        if (recentMax - freeBytes >= DropThreshold(totalBytes)) _watchUntilUtc = nowUtc + Window;
        if (_watchUntilUtc is not { } until || nowUtc > until) return false;
        if (_lastMeasureUtc is { } last && nowUtc - last < MeasureEvery) return false;
        _lastMeasureUtc = nowUtc;
        return true;
    }

    /// <summary>Records measurements; samples older than an hour are dropped.</summary>
    public void Record(IEnumerable<AiFolderSample> samples, DateTime nowUtc)
    {
        _samples.AddRange(samples);
        _samples.RemoveAll(s => nowUtc - s.Utc > Window);
    }

    /// <summary>Tools that grew past the threshold within the hour and were not warned about in the last day; marks them warned.</summary>
    public IReadOnlyList<AiFastGrowth> FastGrowers(DateTime nowUtc, long totalBytes)
    {
        var result = new List<AiFastGrowth>();
        foreach (var group in _samples.Where(s => nowUtc - s.Utc <= Window).GroupBy(s => s.ToolKey))
        {
            var ordered = group.OrderBy(s => s.Utc).ToList();
            if (ordered.Count < 2) continue;
            var grown = ordered[^1].Bytes - ordered[0].Bytes;
            if (grown < GrowthThreshold(totalBytes)) continue;
            if (_warned.TryGetValue(group.Key, out var last) && nowUtc - last < WarnInterval) continue;
            if (AiToolActivity.Tools.FirstOrDefault(t => t.Key == group.Key) is not { } tool) continue;
            _warned[group.Key] = nowUtc;
            result.Add(new AiFastGrowth(tool, grown, ordered[^1].Utc - ordered[0].Utc));
        }
        if (result.Count > 0) SaveWarned();
        return result;
    }

    /// <summary>When each tool was last warned about, as saved; empty when there is no readable file.</summary>
    public static Dictionary<string, DateTime> LoadWarned(string? path)
    {
        try
        {
            if (path is not null && File.Exists(path) &&
                JsonSerializer.Deserialize<Dictionary<string, DateTime>>(OwnDataFile.ReadText(path)) is { } saved)
                return new(saved, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new(StringComparer.Ordinal);
    }

    private void SaveWarned()
    {
        if (_warnedPath is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_warnedPath)!);
            File.WriteAllText(_warnedPath, JsonSerializer.Serialize(_warned));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
