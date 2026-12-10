namespace DevStorage.Core.Engine;

/// <summary>
/// After a run: what the drive actually gained against what was expected, and why they differ,
/// in one plain sentence for people and agents. Never claims space that is still on the drive.
/// </summary>
public static class Verification
{
    /// <summary>Differences smaller than this are other programs writing at the same time, not a shortfall.</summary>
    public const long Noise = 64L << 20;

    /// <param name="heldOpenBy">The programs holding what stayed in use (InUseBy.Programs on what is left); named when known.</param>
    public static string Describe(ApplyOutcome outcome, long? goalBytes = null, IReadOnlyList<string>? heldOpenBy = null)
    {
        if (!outcome.Applied) return "Nothing ran: " + (outcome.Refusal ?? "refused").TrimEnd('.') + ".";
        var parts = new List<string>();
        var expected = outcome.ExpectedFreedNowBytes;

        if (outcome.FreedNowBytes is { } freed)
        {
            parts.Add($"Free space changed by {Size(freed)} (expected {Size(expected)} now).");
            if (expected > 0 && freed + Noise < expected)
                parts.Add("Less than expected: compression saved less than estimated, or other programs wrote to the drive meanwhile.");
        }
        else parts.Add("Free space could not be measured on this drive.");
        if (outcome.ShrunkBytes > 0)
            parts.Add($"Compression saved {Size(outcome.ShrunkBytes)}, measured folder by folder from size on disk.");

        // Say where it waits: the undo window (freed when it ends or is released) or the Recycle Bin (freed when emptied).
        long Pending(ActionKind a) => outcome.Steps.Where(s => s.Status == StepStatus.Done && s.Step.Action == a).Sum(s => s.RemovedBytes);
        var held = Pending(ActionKind.Hold);
        var recycled = Pending(ActionKind.Recycle);
        if (held > 0) parts.Add($"{Size(held)} is set aside in the undo window (can be put back); it still uses the drive until the window ends or it is released.");
        if (recycled > 0) parts.Add($"{Size(recycled)} is in the Recycle Bin; it still uses the drive until the bin is emptied.");

        var inUse = outcome.Steps.Sum(s => s.LeftInUse);
        if (inUse > 0)
            parts.Add(heldOpenBy is { Count: > 0 } programs
                ? $"{inUse} item(s) were left because {string.Join(", ", programs)} had them open; close it and run again."
                : $"{inUse} item(s) in use were left; close the program using them and run again.");

        var failed = outcome.Steps.Count(s => s.Status == StepStatus.Failed);
        if (failed > 0) parts.Add($"{failed} step(s) failed; see each step's detail.");

        if (goalBytes is { } goal)
        {
            var reached = Math.Max(0, outcome.FreedNowBytes ?? 0) + outcome.PendingBytes;
            // The slack covers other programs writing meanwhile; it must never be larger than a small part of
            // the goal. Found in the VM: with a 5 MB goal, nothing moved and the 64 MB slack said "reached".
            var tolerance = Math.Min(Noise, goal / 10);
            parts.Add(reached + tolerance >= goal
                ? $"Goal of {Size(goal)} reached" + (outcome.PendingBytes > 0 ? " once that space is released." : ".")
                : $"Goal of {Size(goal)} not reached: {Size(Math.Max(0, goal - reached))} short. " + (failed > 0 || inUse > 0
                    ? "Something could not be moved (see above); close the program using it and run again."
                    : "The rest is in your own files and apps, which this tool does not remove."));
        }
        return string.Join(" ", parts);
    }

    private static string Size(long bytes)
    {
        var sign = bytes < 0 ? "-" : "";
        double b = Math.Abs(bytes);
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var u = 0;
        while (b >= 1024 && u < units.Length - 1) { b /= 1024; u++; }
        return sign + (u == 0 ? $"{b:0} B" : $"{b:0.0} {units[u]}");
    }
}
