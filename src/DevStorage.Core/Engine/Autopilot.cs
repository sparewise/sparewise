namespace DevStorage.Core.Engine;

public sealed record AutopilotDecision
{
    public required long FreeBytes { get; init; }
    public required long FloorBytes { get; init; }

    /// <summary>How far below the floor the drive is. 0 when it is above.</summary>
    public long ShortfallBytes => Math.Max(0, FloorBytes - FreeBytes);

    /// <summary>Compression of cold folders: frees space now, removes nothing.</summary>
    public required Plan Compress { get; init; }

    /// <summary>
    /// Moving regenerating caches to the undo window, proposed only when
    /// compression alone cannot reach the floor. Frees space later (on release),
    /// never now, which the message says.
    /// </summary>
    public required Plan? Remove { get; init; }

    public bool Needed => ShortfallBytes > 0;
    public bool CompressionReachesFloor => Compress.FreesNowBytes >= ShortfallBytes;
}

/// <summary>
/// Keeps a drive above a free-space floor, least destructive action first.
///
/// Honest about time: compression is the only action that returns space
/// immediately, so it always comes first. Removal plans are offered only for
/// the remaining shortfall, and are described as returning space on release.
/// The autopilot never applies anything itself; callers apply its plans through
/// the executor, under the same policy as any other plan.
/// </summary>
public static class Autopilot
{
    public static AutopilotDecision Decide(
        long freeBytes, long floorBytes, IReadOnlyList<Item> items,
        Func<string, double> savingFraction, string undoRoot,
        Policy? policy = null, DateTime? nowUtc = null)
    {
        policy ??= Policy.Default;
        var now = nowUtc ?? DateTime.UtcNow;
        var shortfall = Math.Max(0, floorBytes - freeBytes);

        if (shortfall == 0)
        {
            return new AutopilotDecision
            {
                FreeBytes = freeBytes, FloorBytes = floorBytes,
                Compress = Empty(now), Remove = null
            };
        }

        var compress = Planner.CompressCold(items, savingFraction, policy, nowUtc: now);

        // Keep only as much compression as the shortfall needs, largest first.
        var needed = new List<PlanStep>();
        long freed = 0;
        foreach (var step in compress.Steps.OrderByDescending(s => s.FreesNowBytes))
        {
            if (freed >= shortfall) break;
            needed.Add(step);
            freed += step.FreesNowBytes;
        }
        compress = compress with { Steps = needed };

        var remaining = shortfall - freed;
        var compressedPaths = needed.Select(s => s.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var remove = remaining > 0
            ? Planner.FreeBytes(items.Where(i => !compressedPaths.Contains(i.Path)).ToList(),
                remaining, undoRoot, policy, now)
            : null;

        return new AutopilotDecision
        {
            FreeBytes = freeBytes,
            FloorBytes = floorBytes,
            Compress = compress,
            Remove = remove is { Steps.Count: > 0 } ? remove : null
        };
    }

    /// <summary>
    /// The background autopilot: when the policy sets a floor and allows
    /// unattended reversible changes, and the drive is below the floor, apply
    /// only the compression plan (space now, nothing removed). Returns what
    /// happened, or null when it did not act, with the reason.
    /// </summary>
    public static (ApplyOutcome? Outcome, Plan? Plan, string Reason) RunUnattended(
        long freeBytes, Policy policy, IReadOnlyList<Item> items,
        Func<string, double> savingFraction, Executor executor, string undoRoot, DateTime? nowUtc = null)
    {
        if (policy.AutopilotFloorBytes <= 0)
            return (null, null, "Autopilot is off: no minimum free space is set.");

        if (!policy.AllowUnattendedReversible)
            return (null, null, "Your settings do not allow changes without a person confirming.");

        if (freeBytes >= policy.AutopilotFloorBytes)
            return (null, null, "There is enough free space.");

        var decision = Decide(freeBytes, policy.AutopilotFloorBytes, items, savingFraction, undoRoot, policy, nowUtc);
        if (decision.Compress.Steps.Count == 0)
            return (null, null, "Free space is low, but no unused folder would shrink enough to help.");

        if (Executor.UnattendedRefusal(decision.Compress, policy) is { } refusal)
            return (null, decision.Compress, refusal);

        var outcome = executor.Apply(decision.Compress, policy, confirmedByPerson: false, nowUtc);
        return (outcome, decision.Compress, outcome.Applied ? "Shrunk." : outcome.Refusal ?? "Not applied.");
    }

    private static Plan Empty(DateTime now) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        CreatedUtc = now,
        ExpiresUtc = now + Planner.PlanLifetime,
        TargetBytes = 0,
        Steps = []
    };
}
