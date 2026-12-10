using DevStorage.Core.History;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;
using Microsoft.Data.Sqlite;

namespace DevStorage.Data;

/// <summary>
/// SQLite-backed scan history.
///
/// Stores only aggregates per known location: a name, a category, a size and a
/// file count. No file paths, no filenames, nothing about the user's content.
/// That keeps the history file harmless if it is ever attached to a bug report.
/// </summary>
public sealed class SqliteSnapshotStore : ISnapshotStore
{
    private readonly string _connectionString;
    private readonly string _databasePath;

    public SqliteSnapshotStore(string databasePath)
    {
        _databasePath = Path.GetFullPath(databasePath);
        var directory = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate
        }.ToString();

        try { Initialize(); }
        catch (SqliteException e) when (IsDamaged(e)) { SetAsideDamaged(); Initialize(); }
    }

    /// <summary>SQLite says the file is not a sound database: corrupt (11) or not a database at all (26).</summary>
    private static bool IsDamaged(SqliteException e) => e.SqliteErrorCode is 11 or 26;

    /// <summary>Where a damaged history file was renamed to (kept, never deleted); null when that never happened.</summary>
    public string? SetAsidePath { get; private set; }

    /// <summary>
    /// A damaged history file (a crash or power cut mid-write, or two programs at once on a network drive) must
    /// not stop the app: it is renamed beside itself, kept for anyone who wants to look, and a fresh history is
    /// started. History is only sizes per known location, so what is lost is the trend, never the person's files.
    /// </summary>
    private void SetAsideDamaged()
    {
        SqliteConnection.ClearAllPools();
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var target = Path.Combine(Path.GetDirectoryName(_databasePath)!, $"{Path.GetFileNameWithoutExtension(_databasePath)}.damaged-{stamp}.db");
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var from = _databasePath + suffix;
            if (File.Exists(from)) File.Move(from, target + suffix, overwrite: true);
        }
        SetAsidePath = target;
    }

    /// <summary>Runs one history operation; when the file turns out damaged, sets it aside, starts afresh and tries once more.</summary>
    private async Task<T> Guarded<T>(Func<Task<T>> operation)
    {
        try { return await operation().ConfigureAwait(false); }
        catch (SqliteException e) when (IsDamaged(e))
        {
            SetAsideDamaged();
            Initialize();
            return await operation().ConfigureAwait(false);
        }
    }

    /// <summary>Default location: app-local data, never inside a scanned tree.</summary>
    public static string DefaultDatabasePath => Path.Combine(
        DevStorage.Core.AppPaths.DataDirectory, "history.db");

    private void Initialize()
    {
        using var connection = Open();

        // WAL cannot be switched inside a transaction, so it goes first, on its own.
        using (var wal = connection.CreateCommand())
        {
            wal.CommandText = "PRAGMA journal_mode = WAL;";
            wal.ExecuteNonQuery();
        }

        // Two programs can open a new history file at the same moment. Creating and migrating the
        // schema inside one write transaction (BEGIN IMMEDIATE) makes the second wait for the first
        // and then find the columns already there, instead of both adding them and one failing with
        // "duplicate column name".
        using var transaction = BeginWrite(connection);
        using var command = connection.CreateCommand();

        // Schema version is tracked from the first release so a future migration
        // never has to guess what it is looking at.
        command.CommandText = @"
            CREATE TABLE IF NOT EXISTS schema_version (
                version INTEGER NOT NULL
            );

            CREATE TABLE IF NOT EXISTS snapshot (
                id           INTEGER PRIMARY KEY AUTOINCREMENT,
                taken_at_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS snapshot_entry (
                snapshot_id  INTEGER NOT NULL REFERENCES snapshot(id) ON DELETE CASCADE,
                location_id  TEXT    NOT NULL,
                display_name TEXT    NOT NULL,
                category     TEXT    NOT NULL,
                size_bytes   INTEGER NOT NULL,
                file_count   INTEGER NOT NULL,
                PRIMARY KEY (snapshot_id, location_id)
            );

            CREATE INDEX IF NOT EXISTS ix_snapshot_taken_at ON snapshot(taken_at_utc);

            INSERT INTO schema_version (version)
            SELECT 1 WHERE NOT EXISTS (SELECT 1 FROM schema_version);
        ";
        command.ExecuteNonQuery();

        Migrate(connection);
        transaction.Commit();
    }

    /// <summary>
    /// Version 2 records the drive's own capacity with each snapshot.
    ///
    /// Without it, a forecast would have to extrapolate from the growth of the
    /// scanned locations alone, which silently assumes everything else on the
    /// machine is frozen. Recording free space makes the prediction about the
    /// actual disk rather than about our slice of it.
    ///
    /// Written as add-column steps rather than a rebuild: existing history is
    /// the whole point of this table, and losing it to a migration would be a
    /// poor trade for two columns.
    /// </summary>
    private static void Migrate(SqliteConnection connection)
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        using (var columns = connection.CreateCommand())
        {
            columns.CommandText = "PRAGMA table_info(snapshot);";
            using var reader = columns.ExecuteReader();

            while (reader.Read()) existing.Add(reader.GetString(1));
        }

        foreach (var column in new[] { "drive_total_bytes", "drive_free_bytes" })
        {
            if (existing.Contains(column)) continue;

            using var alter = connection.CreateCommand();
            alter.CommandText = $"ALTER TABLE snapshot ADD COLUMN {column} INTEGER;";
            alter.ExecuteNonQuery();
        }

        using var version = connection.CreateCommand();
        version.CommandText = "UPDATE schema_version SET version = 2 WHERE version < 2;";
        version.ExecuteNonQuery();
    }

    public Task<long> SaveAsync(
        IReadOnlyList<ScanResult> results, DateTime takenAtUtc,
        DriveCapacity? drive = null, CancellationToken ct = default) =>
        Guarded(() => SaveCoreAsync(results, takenAtUtc, drive, ct));

    private async Task<long> SaveCoreAsync(
        IReadOnlyList<ScanResult> results, DateTime takenAtUtc, DriveCapacity? drive, CancellationToken ct)
    {
        await using var connection = Open();
        await using var transaction = BeginWrite(connection);

        await using var insertSnapshot = connection.CreateCommand();
        insertSnapshot.CommandText = @"
            INSERT INTO snapshot (taken_at_utc, drive_total_bytes, drive_free_bytes)
            VALUES ($takenAt, $total, $free);
            SELECT last_insert_rowid();";
        insertSnapshot.Parameters.AddWithValue("$takenAt", takenAtUtc.ToString("O"));
        insertSnapshot.Parameters.AddWithValue("$total", (object?)drive?.TotalBytes ?? DBNull.Value);
        insertSnapshot.Parameters.AddWithValue("$free", (object?)drive?.FreeBytes ?? DBNull.Value);

        var snapshotId = (long)(await insertSnapshot.ExecuteScalarAsync(ct).ConfigureAwait(false))!;

        // Absent locations are stored with size 0 on purpose: a later diff needs
        // to know this location was scanned and found empty, not unwatched.
        foreach (var result in results)
        {
            ct.ThrowIfCancellationRequested();

            await using var insertEntry = connection.CreateCommand();
            insertEntry.CommandText = @"
                INSERT INTO snapshot_entry
                    (snapshot_id, location_id, display_name, category, size_bytes, file_count)
                VALUES ($snapshot, $location, $name, $category, $size, $files);";
            insertEntry.Parameters.AddWithValue("$snapshot", snapshotId);
            insertEntry.Parameters.AddWithValue("$location", result.LocationId);
            insertEntry.Parameters.AddWithValue("$name", result.DisplayName);
            insertEntry.Parameters.AddWithValue("$category", result.Category.ToString());
            insertEntry.Parameters.AddWithValue("$size", result.SizeBytes);
            insertEntry.Parameters.AddWithValue("$files", result.FileCount);

            await insertEntry.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return snapshotId;
    }

    public Task<Snapshot?> GetLatestAsync(CancellationToken ct = default) =>
        Guarded(() => QuerySingleAsync("ORDER BY taken_at_utc DESC, id DESC LIMIT 1", null, ct));

    public Task<Snapshot?> GetNearestBeforeAsync(DateTime instantUtc, CancellationToken ct = default) =>
        Guarded(() => QuerySingleAsync(
            "WHERE taken_at_utc <= $instant ORDER BY taken_at_utc DESC, id DESC LIMIT 1",
            instantUtc, ct));

    public Task<IReadOnlyList<Snapshot>> GetAllAsync(CancellationToken ct = default) => Guarded(() => GetAllCoreAsync(ct));

    private async Task<IReadOnlyList<Snapshot>> GetAllCoreAsync(CancellationToken ct)
    {
        await using var connection = Open();

        await using var command = connection.CreateCommand();
        command.CommandText = SelectSnapshot + " ORDER BY taken_at_utc DESC, id DESC;";

        var headers = new List<(long Id, DateTime TakenAt, long? Total, long? Free)>();
        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                headers.Add((
                    reader.GetInt64(0),
                    ParseUtc(reader.GetString(1)),
                    reader.IsDBNull(2) ? null : reader.GetInt64(2),
                    reader.IsDBNull(3) ? null : reader.GetInt64(3)));
            }
        }

        var snapshots = new List<Snapshot>(headers.Count);
        foreach (var (id, takenAt, total, free) in headers)
        {
            snapshots.Add(new Snapshot
            {
                Id = id,
                TakenAtUtc = takenAt,
                DriveTotalBytes = total,
                DriveFreeBytes = free,
                Entries = await LoadEntriesAsync(connection, id, ct).ConfigureAwait(false)
            });
        }

        return snapshots;
    }

    private const string SelectSnapshot =
        "SELECT id, taken_at_utc, drive_total_bytes, drive_free_bytes FROM snapshot";

    private async Task<Snapshot?> QuerySingleAsync(string clause, DateTime? instant, CancellationToken ct)
    {
        await using var connection = Open();

        await using var command = connection.CreateCommand();
        command.CommandText = $"{SelectSnapshot} {clause};";
        if (instant is { } value)
            command.Parameters.AddWithValue("$instant", value.ToString("O"));

        long id;
        DateTime takenAt;
        long? total;
        long? free;

        await using (var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false))
        {
            if (!await reader.ReadAsync(ct).ConfigureAwait(false)) return null;

            id = reader.GetInt64(0);
            takenAt = ParseUtc(reader.GetString(1));
            total = reader.IsDBNull(2) ? null : reader.GetInt64(2);
            free = reader.IsDBNull(3) ? null : reader.GetInt64(3);
        }

        return new Snapshot
        {
            Id = id,
            TakenAtUtc = takenAt,
            DriveTotalBytes = total,
            DriveFreeBytes = free,
            Entries = await LoadEntriesAsync(connection, id, ct).ConfigureAwait(false)
        };
    }

    private static async Task<IReadOnlyList<SnapshotEntry>> LoadEntriesAsync(
        SqliteConnection connection, long snapshotId, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = @"
            SELECT location_id, display_name, category, size_bytes, file_count
            FROM snapshot_entry WHERE snapshot_id = $id ORDER BY size_bytes DESC;";
        command.Parameters.AddWithValue("$id", snapshotId);

        var entries = new List<SnapshotEntry>();
        await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);

        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            entries.Add(new SnapshotEntry
            {
                LocationId = reader.GetString(0),
                DisplayName = reader.GetString(1),
                Category = Enum.TryParse<ArtifactCategory>(reader.GetString(2), out var parsed)
                    ? parsed
                    : ArtifactCategory.PackageCache,
                SizeBytes = reader.GetInt64(3),
                FileCount = reader.GetInt32(4)
            });
        }

        return entries;
    }

    private static DateTime ParseUtc(string value) =>
        DateTime.Parse(value, null, System.Globalization.DateTimeStyles.RoundtripKind).ToUniversalTime();


    /// <summary>
    /// Starts a write transaction (BEGIN IMMEDIATE), trying again for a while when another program
    /// is writing at that moment. Under contention SQLite can fail BEGIN IMMEDIATE with a bare
    /// "SQL logic error" (code 1) rather than "database is locked", which the busy timeout does not
    /// cover; nothing has been written yet at that point, so starting again is always safe.
    /// </summary>
    private static SqliteTransaction BeginWrite(SqliteConnection connection)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return connection.BeginTransaction(deferred: false);
            }
            catch (SqliteException e) when (e.SqliteErrorCode is 1 or 5 or 6 && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(Math.Min(5 * (attempt + 1), 50));
            }
        }
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        // The window, the CLI, an agent and the tray can write history at the same moment: wait for
        // the other writer instead of failing with "database is locked".
        using var wait = connection.CreateCommand();
        wait.CommandText = "PRAGMA busy_timeout = 10000;";
        wait.ExecuteNonQuery();
        return connection;
    }
}
