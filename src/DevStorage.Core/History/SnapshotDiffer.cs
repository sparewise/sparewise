namespace DevStorage.Core.History;

/// <summary>
/// Compares two snapshots. Pure and deterministic — no I/O, so it is cheap to test
/// exhaustively, which matters because this is the feature the product rests on.
/// </summary>
public static class SnapshotDiffer
{
    public static StorageDelta Compare(Snapshot previous, Snapshot current)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);

        var before = previous.Entries.ToDictionary(e => e.LocationId);
        var after = current.Entries.ToDictionary(e => e.LocationId);

        // Union: a location that appeared and one that vanished are both real
        // answers to "what changed", and dropping either would be a lie.
        var deltas = before.Keys
            .Union(after.Keys)
            .Select(id =>
            {
                before.TryGetValue(id, out var wasEntry);
                after.TryGetValue(id, out var isEntry);

                var reference = isEntry ?? wasEntry!;

                return new LocationDelta
                {
                    LocationId = id,
                    DisplayName = reference.DisplayName,
                    Category = reference.Category,
                    PreviousBytes = wasEntry?.SizeBytes ?? 0,
                    CurrentBytes = isEntry?.SizeBytes ?? 0,

                    // Presence in a snapshot means it was scanned then, whether
                    // or not it held anything.
                    WasTracked = wasEntry is not null,
                    IsTracked = isEntry is not null
                };
            })
            .OrderByDescending(d => Math.Abs(d.DeltaBytes))
            .ToList();

        return new StorageDelta
        {
            FromUtc = previous.TakenAtUtc,
            ToUtc = current.TakenAtUtc,
            Locations = deltas
        };
    }
}
