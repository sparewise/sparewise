namespace DevStorage.Core.Models;

/// <summary>Outcome of sizing one <see cref="ArtifactLocation"/>.</summary>
public sealed record ScanResult
{
    public required string LocationId { get; init; }
    public required string DisplayName { get; init; }
    public required ArtifactCategory Category { get; init; }

    /// <summary>Absolute path after environment-variable expansion.</summary>
    public required string ResolvedPath { get; init; }

    /// <summary>False when the tool simply is not installed. Not an error.</summary>
    public required bool Exists { get; init; }

    public long SizeBytes { get; init; }
    public int FileCount { get; init; }

    /// <summary>Newest write time anywhere in the tree, used for the staleness hint.</summary>
    public DateTime? LastWriteUtc { get; init; }

    /// <summary>Newest read or write anywhere in the tree, when Windows records it.</summary>
    public DateTime? LastAccessUtc { get; init; }

    /// <summary>When the largest file here was last read.</summary>
    public DateTime? LargestFileAccessUtc { get; init; }

    public long LargestFileBytes { get; init; }

    public DateTime ScannedAtUtc { get; init; } = DateTime.UtcNow;

    /// <summary>Non-fatal problems (denied subdirectories, vanished files).</summary>
    public string? ErrorNote { get; init; }

    /// <summary>Folders that could not be read; when above zero the size is a lower bound.</summary>
    public int DeniedDirectories { get; init; }

    /// <summary>Directories skipped because they were reparse points.</summary>
    public int SkippedReparsePoints { get; init; }

    /// <summary>How long measuring this location took, so the slow ones can be found.</summary>
    public TimeSpan Elapsed { get; init; }
}
