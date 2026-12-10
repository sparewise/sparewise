namespace DevStorage.Core.Models;

/// <summary>Raw measurement of a directory tree, independent of any known location.</summary>
public sealed record DirectorySize
{
    /// <summary>Space occupied on disk: hard links counted once, sparse and
    /// compressed files counted at their true size.</summary>
    public long SizeBytes { get; init; }

    /// <summary>Sum of logical file lengths, before those corrections.</summary>
    public long LogicalBytes { get; init; }
    public int FileCount { get; init; }
    public DateTime? LastWriteUtc { get; init; }

    /// <summary>Newest access time in the tree. Only meaningful when the volume
    /// records them; see <see cref="Scanning.LastAccessTracking"/>.</summary>
    public DateTime? LastAccessUtc { get; init; }

    /// <summary>Size of the single largest file in the tree.</summary>
    public long LargestFileBytes { get; init; }

    /// <summary>
    /// When that largest file was last read. A better answer to "is this still
    /// used?" than the newest access anywhere, which any incidental touch resets.
    /// </summary>
    public DateTime? LargestFileAccessUtc { get; init; }
    public int DeniedDirectories { get; init; }
    public int SkippedReparsePoints { get; init; }

    /// <summary>Extra hard links to data already counted.</summary>
    public int DeduplicatedLinks { get; init; }

    public static DirectorySize Empty { get; } = new();
}
