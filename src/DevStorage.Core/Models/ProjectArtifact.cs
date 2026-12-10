namespace DevStorage.Core.Models;

/// <summary>A build/dependency directory found under the user's projects root.</summary>
public sealed record ProjectArtifact
{
    public required string ProjectPath { get; init; }
    public required string ArtifactPath { get; init; }

    /// <summary>e.g. "node_modules", "venv", "target".</summary>
    public required string ArtifactKind { get; init; }

    public long SizeBytes { get; init; }
    public int FileCount { get; init; }
    public DateTime? LastWriteUtc { get; init; }

    /// <summary>
    /// When the project's own files last changed (sources, settings), not counting
    /// build output or .git. A project untouched for months is one whose build
    /// folders can go; a busy one would only rebuild them.
    /// </summary>
    public DateTime? ProjectLastChangedUtc { get; init; }
}
