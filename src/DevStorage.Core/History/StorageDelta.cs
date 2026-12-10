using DevStorage.Core.Models;

namespace DevStorage.Core.History;

public enum DeltaKind
{
    Grew,
    Shrank,

    /// <summary>Was being watched, was empty or absent, now has content.</summary>
    Appeared,

    Disappeared,
    Unchanged,

    /// <summary>
    /// The previous snapshot never scanned this location, so nothing can be said
    /// about whether it changed. Happens when the known-location table gains a
    /// row: the data may have been on disk for months. Reporting it as "new"
    /// would be a lie, and a tool that cries new about old data burns trust.
    /// </summary>
    NotPreviouslyTracked,

    /// <summary>
    /// The current snapshot did not scan this location, so it cannot be said to
    /// have shrunk to nothing. Happens when a row leaves the known-location
    /// table. The mirror of <see cref="NotPreviouslyTracked"/>, and the same lie
    /// in the opposite direction: reporting it as freed space would credit the
    /// user with a cleanup that never happened.
    /// </summary>
    NoLongerTracked
}

/// <summary>How one location changed between two snapshots.</summary>
public sealed record LocationDelta
{
    public required string LocationId { get; init; }
    public required string DisplayName { get; init; }
    public required ArtifactCategory Category { get; init; }
    public required long PreviousBytes { get; init; }
    public required long CurrentBytes { get; init; }

    /// <summary>False when the previous snapshot did not scan this location.</summary>
    public required bool WasTracked { get; init; }

    /// <summary>False when the current snapshot did not scan this location.</summary>
    public required bool IsTracked { get; init; }

    /// <summary>True only when both snapshots measured this location.</summary>
    public bool IsComparable => WasTracked && IsTracked;

    /// <summary>Zero when incomparable: an unknown change is not a measured one.</summary>
    public long DeltaBytes => IsComparable ? CurrentBytes - PreviousBytes : 0;

    public DeltaKind Kind => (WasTracked, IsTracked) switch
    {
        (false, _) => DeltaKind.NotPreviouslyTracked,
        (_, false) => DeltaKind.NoLongerTracked,
        _ => (PreviousBytes, CurrentBytes) switch
        {
            (0, > 0) => DeltaKind.Appeared,
            ( > 0, 0) => DeltaKind.Disappeared,
            var (p, c) when c > p => DeltaKind.Grew,
            var (p, c) when c < p => DeltaKind.Shrank,
            _ => DeltaKind.Unchanged
        }
    };
}

/// <summary>The answer to "what changed since last week?".</summary>
public sealed record StorageDelta
{
    public required DateTime FromUtc { get; init; }
    public required DateTime ToUtc { get; init; }
    public required IReadOnlyList<LocationDelta> Locations { get; init; }

    /// <summary>
    /// Untracked locations contribute nothing: attributing their whole size to
    /// this period would overstate growth, sometimes by gigabytes.
    /// </summary>
    public long TotalDeltaBytes => Locations.Sum(l => l.DeltaBytes);

    public IEnumerable<LocationDelta> Changed =>
        Locations.Where(l => l.Kind is not (
            DeltaKind.Unchanged or DeltaKind.NotPreviouslyTracked or DeltaKind.NoLongerTracked));

    /// <summary>Locations now being watched for the first time. Reported separately.</summary>
    public IEnumerable<LocationDelta> NewlyTracked =>
        Locations.Where(l => l.Kind == DeltaKind.NotPreviouslyTracked && l.CurrentBytes > 0);

    /// <summary>Locations no longer watched. Never counted as recovered space.</summary>
    public IEnumerable<LocationDelta> NoLongerTracked =>
        Locations.Where(l => l.Kind == DeltaKind.NoLongerTracked);
}
