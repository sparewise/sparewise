using System.Diagnostics;
using DevStorage.Core.Cleanup;
using DevStorage.Core.History;
using DevStorage.Core.Locations;
using DevStorage.Core.Reporting;
using DevStorage.Core.Scanning;
using DevStorage.Data;

internal partial class Program
{
    /// <summary>
    /// The scan as JSON, for the MCP server. Same data as <c>--json</c>: records a
    /// snapshot (history is what makes forecasts and regrowth possible) and
    /// changes nothing else.
    /// </summary>
    internal static async Task<int> ScanForAgentAsync()
    {
        var stopwatch = Stopwatch.StartNew();
        var lastAccess = LastAccessTracking.Detect();
        var locations = CompositeLocationProvider.Default.GetLocations();
        var results = await new KnownLocationScanner(locations).ScanAsync();
        stopwatch.Stop();

        var drives = new DriveCapacityReader().GetFixedDrives();
        var takenAt = DateTime.UtcNow;
        IReadOnlyDictionary<string, RegrowthEstimate>? regrowth = null;

        try
        {
            var store = new SqliteSnapshotStore(SqliteSnapshotStore.DefaultDatabasePath);
            await store.SaveAsync(results, takenAt, drives.FirstOrDefault());
            regrowth = RegrowthAnalyzer.Analyse(await store.GetAllAsync());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            // The scan is still correct without history.
        }

        var version = typeof(Program).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;

        Console.WriteLine(MachineReport.Build(
            results, locations, drives, lastAccess, takenAt, stopwatch.Elapsed, version ?? "unknown", regrowth,
            new UndoWindow(UndoWindow.DefaultRoot).List().Sum(i => i.Bytes)));
        return 0;
    }
}
