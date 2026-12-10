using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

/// <summary>
/// One next step for an AI agent: an existing tool to call, or something only the person can do.
/// Tool steps go through that tool's own policy; this adds no new way to change the disk.
/// </summary>
public sealed record SpeedStep(SlowCause Cause, string? Tool, IReadOnlyDictionary<string, string> Arguments, bool PersonDecides, string Say);

/// <summary>"Make my PC faster" for agents: each slow-check finding mapped to the tool that addresses it.</summary>
public static class SpeedSteps
{
    /// <summary>Freeing space aims for the drive to be at most this full.</summary>
    public const double TargetUsedFraction = 0.85;

    public static IReadOnlyList<SpeedStep> For(SlowInputs i, IReadOnlyList<SlowFinding> findings)
    {
        var steps = new List<SpeedStep>();
        foreach (var f in findings)
        {
            switch (f.Cause)
            {
                case SlowCause.DriveFull when i.SystemDrive is { TotalBytes: > 0 } d:
                    // Enough for 85% full and for the 10 GB a Windows update needs, whichever asks more.
                    var need = Math.Max(d.UsedBytes - (long)(d.TotalBytes * TargetUsedFraction), DriveCapacity.UpdateRoomBytes - d.FreeBytes);
                    var gb = Math.Max(1, (long)Math.Ceiling(need / (double)(1L << 30)));
                    steps.Add(new(f.Cause, "free_space_goal", new Dictionary<string, string> { ["size"] = $"{gb}GB" }, false,
                        $"Free {gb} GB so the system drive is at most {TargetUsedFraction:P0} full with the 10 GB a Windows update needs. The policy decides whether it runs unattended."));
                    break;
                case SlowCause.ManyStartupApps:
                    steps.Add(new(f.Cause, "plan_system_actions", new Dictionary<string, string> { ["requests"] = "startup-off:NAME" }, true,
                        "Ask the person which of these they do not need at sign-in, then plan startup-off for those only: " + string.Join(", ", i.StartupOn) + "."));
                    break;
                case SlowCause.MemoryShort or SlowCause.MemoryTight:
                    steps.Add(new(f.Cause, "memory_report", new Dictionary<string, string>(), true,
                        "Show the person the programs using the most memory; only they can close programs."));
                    break;
                case SlowCause.MemoryGrowing or SlowCause.BrowserMemory or SlowCause.PowerSaving or SlowCause.RestartForUpdates or SlowCause.LongUptime:
                    steps.Add(new(f.Cause, null, new Dictionary<string, string>(), true, f.Fix));
                    break;
            }
        }
        return steps;
    }
}
