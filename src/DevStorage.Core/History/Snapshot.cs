using DevStorage.Core.Models;

namespace DevStorage.Core.History;

/// <summary>One stored scan. The unit of comparison for "what changed?".</summary>
public sealed record Snapshot
{
    public long Id { get; init; }
    public required DateTime TakenAtUtc { get; init; }
    /// <summary>
    /// Every location scanned, including those that were absent (size 0). Storing
    /// the absent ones is what lets a later diff distinguish "appeared on disk"
    /// from "we only started watching this location today".
    /// </summary>
    public required IReadOnlyList<SnapshotEntry> Entries { get; init; }

    /// <summary>Drive capacity when this snapshot was taken, where recorded.
    /// Null for snapshots written before schema version 2.</summary>
    public long? DriveTotalBytes { get; init; }

    public long? DriveFreeBytes { get; init; }

    public long TotalBytes => Entries.Sum(e => e.SizeBytes);

    public IEnumerable<SnapshotEntry> Present => Entries.Where(e => e.SizeBytes > 0);
}

public sealed record SnapshotEntry
{
    public required string LocationId { get; init; }
    public required string DisplayName { get; init; }
    public required ArtifactCategory Category { get; init; }
    public required long SizeBytes { get; init; }
    public int FileCount { get; init; }
}
