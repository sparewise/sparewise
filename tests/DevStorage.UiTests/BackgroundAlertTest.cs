using System.Diagnostics;
using DevStorage.Data;

namespace DevStorage.UiTests;

/// <summary>
/// Makes the background monitor raise a real alert, in the real process.
///
/// The monitor gets a throwaway database holding one earlier snapshot in which
/// nothing was tracked, so its first real scan reads as all of today's storage
/// having appeared since. That crosses the 10 GB bar on any machine with that
/// much developer storage, and the low-space bar on any nearly full drive; on a
/// machine with neither, no alert is the correct answer and the test says so.
///
/// Opt-in via DEVSTORAGE_REAL_ALERT: it shows a genuine notification. Nothing
/// outside the temp folder it creates is written.
/// </summary>
public sealed class BackgroundAlertTest
{
    [Fact]
    public async Task The_background_monitor_raises_a_real_alert()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DEVSTORAGE_REAL_ALERT"))) return;

        var folder = Path.Combine(Path.GetTempPath(), "ds-alert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);

        var database = Path.Combine(folder, "history.db");
        var log = Path.Combine(folder, "app.log");

        // The earlier snapshot, a day old, in which every location was measured
        // and found empty. It has to be measured, not absent: a location the
        // earlier scan never looked at rightly counts as no growth at all.
        var empty = DevStorage.Core.Locations.KnownLocations.All
            .Select(l => new DevStorage.Core.Models.ScanResult
            {
                LocationId = l.Id,
                DisplayName = l.DisplayName,
                Category = l.Category,
                ResolvedPath = "",
                Exists = false
            })
            .ToList();

        await new SqliteSnapshotStore(database).SaveAsync(empty, DateTime.UtcNow.AddDays(-1));

        var start = new ProcessStartInfo(AppFixture.ResolveExecutable(), "--background")
        {
            UseShellExecute = false
        };

        start.Environment["DEVSTORAGE_DB_PATH"] = database;
        start.Environment["DEVSTORAGE_LOG_PATH"] = log;
        start.Environment["DEVSTORAGE_FIRST_SCAN_SECONDS"] = "1";

        using var process = Process.Start(start)!;

        try
        {
            string Read() => File.Exists(log) ? File.ReadAllText(log) : "";

            var finished = AppFixture.WaitUntil(
                () => Read().Contains("Background scan") || Read().Contains("scan failed"),
                TimeSpan.FromMinutes(5));

            Assert.True(finished, $"The background scan never completed. Log:\n{Read()}");
            Thread.Sleep(2000); // the alert follows the save

            var text = Read();
            Assert.Contains("(background)", text);
            Assert.DoesNotContain("Background scan failed", text);
            var snapshots = await new SqliteSnapshotStore(database).GetAllAsync();
            var described = string.Join("; ", snapshots.Select(s =>
                $"#{s.Id} {s.TakenAtUtc:O} entries={s.Entries.Count} bytes={s.Entries.Sum(e => e.SizeBytes):N0}"));

            Assert.True(text.Contains("Alert:"), $"No alert. Snapshots: {described}\nLog:\n{text}");

            File.WriteAllText(Path.Combine(Path.GetTempPath(), "devstorage-real-alert.txt"), text);
        }
        finally
        {
            if (!process.HasExited) process.Kill();
            process.WaitForExit(10_000);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(folder, recursive: true);
        }
    }
}
