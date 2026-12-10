using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.History;

/// <summary>
/// Persistence for scan history. Declared in Core so Core stays free of any
/// database dependency; the SQLite implementation lives in DevStorage.Data.
/// </summary>
public interface ISnapshotStore
{
    /// <param name="drive">
    /// Drive capacity at the time of the scan. Recorded so a forecast can be
    /// about the actual disk rather than about our slice of it; optional so a
    /// caller that cannot read it still gets a usable snapshot.
    /// </param>
    Task<long> SaveAsync(
        IReadOnlyList<ScanResult> results,
        DateTime takenAtUtc,
        DriveCapacity? drive = null,
        CancellationToken ct = default);

    Task<Snapshot?> GetLatestAsync(CancellationToken ct = default);

    /// <summary>Most recent snapshot at or before the given instant, if any.</summary>
    Task<Snapshot?> GetNearestBeforeAsync(DateTime instantUtc, CancellationToken ct = default);

    Task<IReadOnlyList<Snapshot>> GetAllAsync(CancellationToken ct = default);
}
