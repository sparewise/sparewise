namespace DevStorage.Core.Engine;

/// <summary>What one look at the PC saw, for <see cref="WatchEvents"/>.</summary>
public sealed record WatchObservation(DateTime Utc, long FreeBytes, long FloorBytes, double? DaysUntilFull, string? LastRunId, string? LastRunBy,
    IReadOnlyDictionary<string, DateTime>? AiWarned = null);

/// <summary>Something worth reacting to, once, when it starts.</summary>
public sealed record WatchEvent(string Kind, DateTime Utc, string Message, long? FreeBytes = null, double? DaysUntilFull = null, string? RunId = null, string? Tool = null);

/// <summary>
/// Turns repeated looks at the PC into events an agent or script can react to instead of polling:
/// free space dropping below the floor (and recovering), the drive forecast to be full within
/// two weeks, a new change made through agents, and an AI tool whose folders grew fast. Each is reported when it starts, not on
/// every look, so a watcher is never flooded.
/// </summary>
public static class WatchEvents
{
    public const double FillWarningDays = 14;

    public static IReadOnlyList<WatchEvent> Next(WatchObservation? previous, WatchObservation now)
    {
        var events = new List<WatchEvent>();
        bool Low(WatchObservation o) => o.FloorBytes > 0 && o.FreeBytes < o.FloorBytes;
        bool Soon(WatchObservation o) => o.DaysUntilFull is < FillWarningDays;

        if (Low(now) && (previous is null || !Low(previous)))
            events.Add(new("drive-low", now.Utc, $"Free space is below the floor ({now.FreeBytes} of {now.FloorBytes} bytes).", now.FreeBytes));
        else if (!Low(now) && previous is not null && Low(previous))
            events.Add(new("drive-ok", now.Utc, "Free space is back above the floor.", now.FreeBytes));

        if (Soon(now) && (previous is null || !Soon(previous)))
            events.Add(new("fill-soon", now.Utc, $"At the current rate the drive is full in about {now.DaysUntilFull:0} days.", DaysUntilFull: now.DaysUntilFull));

        if (now.LastRunId is not null && previous is not null && now.LastRunId != previous.LastRunId)
            events.Add(new("agent-change", now.Utc, $"A change was made by {now.LastRunBy}.", RunId: now.LastRunId));

        // The notification-area copy named an AI tool using space quickly (it saves when, per tool).
        if (previous is not null && now.AiWarned is not null)
            foreach (var (tool, at) in now.AiWarned.OrderBy(w => w.Key, StringComparer.Ordinal))
                if (previous.AiWarned is null || !previous.AiWarned.TryGetValue(tool, out var before) || before != at)
                    events.Add(new("ai-growth", now.Utc, $"{Analysis.AiToolActivity.Tools.FirstOrDefault(t => t.Key == tool)?.Name ?? tool} is using space quickly: its folders grew several GB within an hour.", Tool: tool));

        return events;
    }
}
