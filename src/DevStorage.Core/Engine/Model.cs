using DevStorage.Core.Models;

namespace DevStorage.Core.Engine;

/// <summary>Evidence that an item can come back after it is removed.</summary>
public enum RestoreProofKind
{
    /// <summary>The owning tool rebuilds it on next use.</summary>
    Regenerates,

    /// <summary>It can be removed and later reinstalled through its own uninstaller.</summary>
    UninstallRoute
}

public sealed record RestoreProof(RestoreProofKind Kind, string Detail);

/// <summary>A scanned location as the engine sees it: what it is, and why it may or may not go.</summary>
public sealed record Item
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required ArtifactCategory Category { get; init; }
    public required string Path { get; init; }
    public required long Bytes { get; init; }
    public required IReadOnlyList<RestoreProof> Proofs { get; init; }
    public required bool Removable { get; init; }
    public required string Reason { get; init; }

    /// <summary>Of <see cref="Bytes"/>, how much would still be free after 30 days. Null without history.</summary>
    public long? LastingSaving30Days { get; init; }

    /// <summary>When it was last used (or modified, where access times are not recorded).</summary>
    public DateTime? LastUsedUtc { get; init; }

    /// <summary>
    /// Whether getting it back means downloading it again (package caches, test browsers) rather than the
    /// computer rebuilding it offline (temp files, shader and code caches). Downloads cost time and data.
    /// </summary>
    public bool ComesBackByDownload { get; init; }

    /// <summary>
    /// Cheap to free: rebuilt offline, or not used for a month (so not needed again soon). Tried first.
    /// </summary>
    public bool IsCheapToFree(DateTime nowUtc) =>
        !ComesBackByDownload || (LastUsedUtc is { } used && nowUtc - used > TimeSpan.FromDays(30));
}

public enum ActionKind
{
    /// <summary>Moved into the undo window on the same volume. Reversible until expiry.</summary>
    Hold,

    /// <summary>Sent to the Recycle Bin. Reversible from the bin, not by the engine.</summary>
    Recycle,

    /// <summary>Transparently compressed in place. Frees space now; reversible by decompressing.</summary>
    Compress
}

public sealed record PlanStep
{
    public required string ItemId { get; init; }
    public required string Name { get; init; }
    public required string Path { get; init; }
    public required long Bytes { get; init; }
    public required ActionKind Action { get; init; }
    public required string Reason { get; init; }

    /// <summary>Bytes this step frees immediately: the measured estimate for Compress, 0 for Hold and Recycle.</summary>
    public long FreesNowBytes { get; init; }

    /// <summary>For the original of a moved folder: where its verified copy is. Checked again before removal.</summary>
    public string? VerifiedCopy { get; init; }

    /// <summary>
    /// A spare: run only when the steps before it moved less than the plan's target, most often because
    /// a program had files open. Counted in <see cref="Plan.TotalBytes"/>, so a person's confirmation and
    /// the policy cap always cover the most a plan may move.
    /// </summary>
    public bool OnlyIfShort { get; init; }
}

/// <summary>Who a saved plan came from, as written in the plan file.</summary>
public static class PlanSources
{
    /// <summary>An agent, through the MCP server: offered on Home for a person to approve or dismiss.</summary>
    public const string Agent = "agent";

    /// <summary>A person at the command line, who already knows about it.</summary>
    public const string Person = "person";

    /// <summary>Autopilot's routine check, made again on every run.</summary>
    public const string Autopilot = "autopilot";
}

public sealed record Plan
{
    public required string Id { get; init; }
    public required DateTime CreatedUtc { get; init; }
    public required DateTime ExpiresUtc { get; init; }
    public required long TargetBytes { get; init; }
    public required IReadOnlyList<PlanStep> Steps { get; init; }

    /// <summary>Who made the plan (<see cref="PlanSources"/>); only an agent's is offered for approval in the window. Null in plans saved before 0.3.48.</summary>
    public string? Source { get; init; }

    /// <summary>The most the plan may move, spares included: what confirmation and policy are checked against.</summary>
    public long TotalBytes => Steps.Sum(s => s.Bytes);

    /// <summary>What the plan expects to move when nothing is in use: spares left out.</summary>
    public long PlannedBytes => Steps.Where(s => !s.OnlyIfShort).Sum(s => s.Bytes);

    /// <summary>Space returned immediately. Held and recycled bytes return only when released.</summary>
    public long FreesNowBytes => Steps.Sum(s => s.FreesNowBytes);

    /// <summary>True when every step can be undone by the engine itself.</summary>
    public bool FullyReversible => Steps.All(s => s.Action is ActionKind.Hold or ActionKind.Compress);

    /// <summary>A short code a person types to confirm this specific plan.</summary>
    public string ConfirmationCode => Id[..6].ToUpperInvariant();
}

/// <summary>What may happen without a person confirming. The default allows nothing.</summary>
public sealed record Policy
{
    public bool AllowUnattendedReversible { get; init; }
    public long MaxUnattendedBytes { get; init; } = 20L * 1024 * 1024 * 1024;
    public IReadOnlyList<string> ExcludedPaths { get; init; } = [];

    /// <summary>
    /// Free space the background monitor keeps by compressing cold folders on its
    /// own. 0 (the default) turns that off. Only acts when unattended reversible
    /// changes are also allowed.
    /// </summary>
    public long AutopilotFloorBytes { get; init; }

    /// <summary>System actions (startup-off, clean-junk, ...) an agent may apply without a person. Empty by default.</summary>
    public IReadOnlySet<SystemActionKind> UnattendedActions { get; init; } = new HashSet<SystemActionKind>();

    public static Policy Default { get; } = new();

    /// <summary>
    /// The safe default for a broken policy, still keeping these never-touch folders: failing closed turns every
    /// permission off, and for protections keeping them is the closed side.
    /// </summary>
    public static Policy ClosedKeeping(IReadOnlyList<string> excludedPaths) =>
        excludedPaths.Count == 0 ? Default : Default with { ExcludedPaths = excludedPaths };
}

public enum StepStatus { Done, Skipped, Failed }

public sealed record StepOutcome(PlanStep Step, StepStatus Status, string? Detail, string? HeldId)
{
    /// <summary>What actually left the folder, measured; null when the whole item went as planned.</summary>
    public long? MovedBytes { get; init; }

    /// <summary>Files and folders left behind because a program had them open.</summary>
    public int LeftInUse { get; init; }

    /// <summary>For compression: the space on disk it saved, measured (size on disk before minus after); null otherwise.</summary>
    public long? SavedBytes { get; init; }

    /// <summary>
    /// The bytes this step removed: measured when known, else the planned size. Compression removes nothing,
    /// so it counts 0 here (its measured saving is <see cref="SavedBytes"/>). Before this, a compressed 5 GB
    /// folder was reported as 5 GB "removed" although it stayed where it was and saved perhaps 2 GB.
    /// </summary>
    public long RemovedBytes => Status != StepStatus.Done || Step.Action == ActionKind.Compress ? 0 : MovedBytes ?? Step.Bytes;

    /// <summary>What this step counts toward a plan's target: the measured saving for compression, else what it removed.</summary>
    public long ProgressBytes => Status != StepStatus.Done ? 0 : Step.Action == ActionKind.Compress ? SavedBytes ?? Step.FreesNowBytes : RemovedBytes;
}

public sealed record ApplyOutcome
{
    public required bool Applied { get; init; }
    public required string? RunId { get; init; }
    public required string? Refusal { get; init; }
    public required IReadOnlyList<StepOutcome> Steps { get; init; }

    /// <summary>Removed from their locations. Not freed disk space: held and recycled items still occupy the drive.</summary>
    public long RemovedBytes => Steps.Sum(s => s.RemovedBytes);

    /// <summary>Free space on the drive before and after the run, measured; null when it could not be read.</summary>
    public long? FreeBytesBefore { get; init; }
    public long? FreeBytesAfter { get; init; }

    /// <summary>The amount the plan was asked to free; null when it had no target.</summary>
    public long? GoalBytes { get; init; }

    /// <summary>What the steps that ran were expected to free at once (compression); moving to the bin or undo window frees nothing yet.</summary>
    public long ExpectedFreedNowBytes => Steps.Where(s => s.Status == StepStatus.Done).Sum(s => s.Step.FreesNowBytes);

    /// <summary>Free space gained, measured. Other programs writing at the same time make this approximate.</summary>
    public long? FreedNowBytes => FreeBytesBefore is { } b && FreeBytesAfter is { } a ? a - b : null;

    /// <summary>Still on the drive until the person empties the Recycle Bin or the undo window ends.</summary>
    public long PendingBytes => Steps.Sum(s => s.RemovedBytes);

    /// <summary>What compression actually saved, measured folder by folder from size on disk (GetCompressedFileSize).</summary>
    public long ShrunkBytes => Steps.Where(s => s.Status == StepStatus.Done && s.Step.Action == ActionKind.Compress).Sum(s => s.SavedBytes ?? 0);
}
