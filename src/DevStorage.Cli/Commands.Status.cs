using System.Text.Json;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Engine;
using DevStorage.Core.History;
using DevStorage.Core.Locations;
using DevStorage.Data;

/// <summary>
/// One report per machine for whatever looks after many of them (device management, Ansible,
/// a scheduler, an agent's dashboard): free space now, when the drive may be full, what could
/// be freed, what is set aside, what agents changed last, and what the policy allows. Reads only
/// what is already recorded plus a few quick checks; it does not scan.
/// </summary>
internal static partial class Commands
{
    private static async Task<int> StatusAsync(bool json, UndoWindow undo, bool fresh = false)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var drive = new DriveInfo(Path.GetPathRoot(profile)!);
        var free = drive.AvailableFreeSpace;
        var total = drive.TotalSize;

        var history = await new SqliteSnapshotStore(SqliteSnapshotStore.DefaultDatabasePath).GetAllAsync();
        var latest = history.OrderByDescending(s => s.TakenAtUtc).FirstOrDefault();
        var forecast = FillForecast.Estimate(history, DateTime.UtcNow);

        // Which locations rebuild by themselves: finding every app's caches takes over a second, so the list is kept
        // with the junk and npm totals below and refreshed with them.
        var regenerating = KeptRebuildIds() ?? RebuildIds();
        // Temp rebuilds by itself but is never removed whole; its old files are windowsJunkBytes below. Counted here as
        // well, it added its whole size (15 GB on a developer PC) to what could be freed, and Chocolatey's cache inside it twice.
        var rebuildBytes = latest?.Entries
            .Where(e => regenerating.Contains(e.LocationId) && !DevStorage.Core.Cleanup.CleanupSafety.KeepsFolderItself(e.LocationId))
            .Sum(e => e.SizeBytes) ?? 0;

        var held = undo.List();
        // Windows junk and npm tools take seconds to measure; a measurement from the last day is
        // kept and reused, so monitoring and agents get an answer in well under a second.
        var (junkBytes, npmBytes, npmCount, measuredUtc) = MeasuredOrKept(fresh);
        var lastRun = ActionStore.Runs().FirstOrDefault();
        var policy = PlanStore.LoadPolicy(PlanStore.DefaultPolicyPath);

        var alerts = new List<string>();
        // The same "low" as the tray and Home (under 10% or under the room a Windows update needs), with or without a floor set.
        if (total > 0 && ((double)free / total < 0.10 || free < DevStorage.Core.Scanning.DriveCapacity.UpdateRoomBytes))
            alerts.Add($"Free space is low: {Size(free)} free ({100 - 100 * free / total}% full). Windows slows down, and updates need about {Size(DevStorage.Core.Scanning.DriveCapacity.UpdateRoomBytes)} free.");
        if (policy.AutopilotFloorBytes > 0 && free < policy.AutopilotFloorBytes)
            alerts.Add($"Free space {Size(free)} is below the floor of {Size(policy.AutopilotFloorBytes)}.");
        if (forecast is { DaysUntilFull: < 14 })
            alerts.Add($"At the current rate the drive is full in about {forecast.DaysUntilFull:0} days.");
        if (latest is null || DateTime.UtcNow - latest.TakenAtUtc > TimeSpan.FromDays(7))
            alerts.Add("No scan in the last 7 days; sizes below may be out of date. Run a scan.");

        // Read from Windows Update's own history: only a failure it reported as "disk full" counts.
        var updateRoom = DevStorage.Core.Analysis.UpdateRoom.Check(DevStorage.Core.Analysis.UpdateRoom.ReadHistory(), free, DateTime.UtcNow);
        if (updateRoom is not null)
            alerts.Add(updateRoom.ShortfallBytes > 0
                ? $"Windows Update could not install \"{updateRoom.Title}\" on {updateRoom.FailedUtc.ToLocalTime():d} because the drive was full. " +
                  $"It needs about {Size(updateRoom.NeededFreeBytes)} free, {Size(updateRoom.ShortfallBytes)} more than now. Plan it with: sparewise free {Math.Ceiling(updateRoom.ShortfallBytes / 1073741824.0)}GB"
                : $"Windows Update could not install \"{updateRoom.Title}\" on {updateRoom.FailedUtc.ToLocalTime():d} because the drive was full. There is room now: try Windows Update again.");

        var pc = DevStorage.Core.Analysis.MachineProfile.Read();
        if (pc.VirtualMachine is { } vm)
            alerts.Add($"Windows runs in a {vm} virtual machine: space freed here shows inside Windows at once, but the virtual disk file on the host only shrinks after it is compacted on the host.");
        if (pc.ProfileResetsAtSignOut)
            alerts.Add("This profile is reset at sign-out (virtual desktop or temporary profile): space freed in it does not last; the profile container or image is what to size.");

        if (json) return Json(w =>
        {
            w.WriteStartObject();
            w.WriteString("schema", "devstorage.status/1");
            w.WriteString("machine", Environment.MachineName);
            w.WriteString("utc", DateTime.UtcNow);
            w.WriteString("version", typeof(Commands).Assembly.GetName().Version?.ToString() ?? "0");
            w.WriteStartObject("pc");
            w.WriteString("desktop", pc.Desktop.ToString());
            w.WriteBoolean("profileResetsAtSignOut", pc.ProfileResetsAtSignOut);
            w.WriteBoolean("fsLogix", pc.FsLogixProfiles);
            w.WriteString("edition", pc.Edition);
            w.WriteBoolean("windowsSe", pc.WindowsSe);
            w.WriteString("architecture", pc.Architecture);
            w.WriteNumber("memoryBytes", pc.MemoryBytes);
            if (pc.VirtualMachine is null) w.WriteNull("virtualMachine"); else w.WriteString("virtualMachine", pc.VirtualMachine);
            w.WriteStartArray("drives");
            foreach (var d in pc.Drives)
            {
                w.WriteStartObject();
                w.WriteString("name", d.Name);
                w.WriteString("fileSystem", d.FileSystem);
                w.WriteNumber("totalBytes", d.TotalBytes);
                w.WriteBoolean("small", d.Small);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
            w.WriteStartObject("drive");
            w.WriteString("name", drive.Name);
            w.WriteNumber("totalBytes", total);
            w.WriteNumber("freeBytes", free);
            w.WriteEndObject();
            if (forecast is not null)
            {
                w.WriteNumber("daysUntilFull", Math.Round(forecast.DaysUntilFull, 1));
                // The plausible range: steeper and gentler trends in the history (Theil-Sen quartiles).
                w.WriteNumber("daysUntilFullEarliest", Math.Round(forecast.EarliestDays, 1));
                w.WriteNumber("daysUntilFullLatest", Math.Round(forecast.LatestDays, 1));
                w.WriteNumber("bytesPerDay", (long)forecast.BytesPerDay);
            }
            if (latest is not null) w.WriteString("lastScanUtc", latest.TakenAtUtc);
            w.WriteStartObject("couldFree");
            w.WriteNumber("cachesThatRebuildBytes", rebuildBytes);
            w.WriteNumber("windowsJunkBytes", junkBytes);
            w.WriteNumber("npmToolsBytes", npmBytes);
            w.WriteNumber("npmToolsCount", npmCount);
            w.WriteString("measuredUtc", measuredUtc);
            w.WriteEndObject();
            w.WriteStartObject("setAside");
            w.WriteNumber("count", held.Count);
            w.WriteNumber("bytes", held.Sum(h => h.Bytes));
            w.WriteEndObject();
            if (lastRun is not null)
            {
                w.WriteStartObject("lastAgentChange");
                w.WriteString("utc", lastRun.Utc);
                w.WriteString("by", lastRun.By);
                w.WriteString("reason", lastRun.Reason);
                w.WriteString("runId", lastRun.RunId);
                w.WriteEndObject();
            }
            w.WriteStartObject("policy");
            w.WriteBoolean("allowUnattendedReversible", policy.AllowUnattendedReversible);
            w.WriteNumber("maxUnattendedBytes", policy.MaxUnattendedBytes);
            w.WriteNumber("autopilotFloorBytes", policy.AutopilotFloorBytes);
            w.WriteStartArray("unattendedActions");
            foreach (var k in policy.UnattendedActions.OrderBy(k => k)) w.WriteStringValue(SystemActions.Code(k));
            w.WriteEndArray();
            // The organization's registry policy, when there is one (schema only gains fields).
            var managed = ManagedPolicy.Current;
            w.WriteBoolean("managed", !managed.IsEmpty);
            if (managed.Problem is not null) w.WriteString("managedProblem", managed.Problem);
            if (!managed.IsEmpty) w.WriteString("managedSummary", managed.Describe());
            w.WriteEndObject();
            if (updateRoom is not null)
            {
                w.WriteStartObject("updateRoom");
                w.WriteString("failedUtc", updateRoom.FailedUtc);
                w.WriteString("title", updateRoom.Title);
                w.WriteNumber("neededFreeBytes", updateRoom.NeededFreeBytes);
                w.WriteNumber("shortfallBytes", updateRoom.ShortfallBytes);
                w.WriteEndObject();
            }
            w.WriteStartArray("alerts");
            foreach (var a in alerts) w.WriteStringValue(a);
            w.WriteEndArray();
            w.WriteEndObject();
        });

        Console.WriteLine($"{Environment.MachineName}  {drive.Name}  " + CliText.F("{0} free of {1}", Size(free), Size(total)));
        if (forecast is not null) Console.WriteLine("  " + CliText.Forecast(forecast));
        Console.WriteLine("  " + CliText.F("Could free: {0} of caches that rebuild, {1} of Windows junk, {2} npm tools ({3})", Size(rebuildBytes), Size(junkBytes), npmCount, Size(npmBytes)));
        if (held.Count > 0) Console.WriteLine("  " + CliText.F("Set aside, can still be put back: {0} in {1} item(s)", Size(held.Sum(h => h.Bytes)), held.Count));
        if (lastRun is not null) Console.WriteLine("  " + CliText.F("Last agent change: {0} by {1}", lastRun.Utc.ToLocalTime().ToString("g"), lastRun.By));
        foreach (var a in alerts) Console.WriteLine("  ! " + a);
        return 0;
    }

    private static string StatusCachePath => Path.Combine(DevStorage.Core.AppPaths.DataDirectory, "status-cache.json");

    /// <summary>
    /// The kept junk and npm totals, answered at once. Measuring takes half a minute on some PCs, and monitoring and
    /// agents poll status: so when the kept totals are over a day old, a hidden second copy measures them again for the
    /// next call (measuredUtc says how old they are). Only the first call ever, or --fresh, measures while waiting.
    /// </summary>
    private static (long JunkBytes, long NpmBytes, int NpmCount, DateTime MeasuredUtc) MeasuredOrKept(bool fresh)
    {
        if (!fresh && File.Exists(StatusCachePath))
        {
            try
            {
                using var doc = JsonDocument.Parse(DevStorage.Core.OwnDataFile.ReadText(StatusCachePath));
                var r = doc.RootElement;
                var at = r.GetProperty("measuredUtc").GetDateTime();
                if (DateTime.UtcNow - at >= TimeSpan.FromDays(1)) RefreshKeptInBackground();
                return (r.GetProperty("junkBytes").GetInt64(), r.GetProperty("npmBytes").GetInt64(), r.GetProperty("npmCount").GetInt32(), at);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or IOException or FormatException) { }
        }
        return MeasureAndKeep();
    }

    /// <summary>Starts "status --refresh-kept" with no window and does not wait for it; nothing happens if it cannot start.</summary>
    private static void RefreshKeptInBackground()
    {
        try
        {
            if (Environment.ProcessPath is not { } self) return;
            using var _ = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(self, "status --refresh-kept")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    private static HashSet<string> RebuildIds() => CompositeLocationProvider.Default.GetLocations()
        .Where(l => l.RegeneratesAutomatically).Select(l => l.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The kept list of locations that rebuild by themselves; null when there is none yet.</summary>
    private static HashSet<string>? KeptRebuildIds()
    {
        try
        {
            if (!File.Exists(StatusCachePath)) return null;
            using var doc = JsonDocument.Parse(DevStorage.Core.OwnDataFile.ReadText(StatusCachePath));
            if (!doc.RootElement.TryGetProperty("rebuildIds", out var ids) || ids.ValueKind != JsonValueKind.Array) return null;
            return ids.EnumerateArray().Select(e => e.GetString()).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or IOException) { return null; }
    }

    /// <summary>"status --refresh-kept": measures junk and npm and keeps the totals; prints nothing.</summary>
    private static int RefreshKept()
    {
        MeasureAndKeep();
        return 0;
    }

    private static (long JunkBytes, long NpmBytes, int NpmCount, DateTime MeasuredUtc) MeasureAndKeep()
    {
        var junk = ActionHost.Junk();
        var npm = ActionHost.Npm();
        var now = DateTime.UtcNow;
        var result = (junk.Sum(j => j.Bytes), npm.Sum(p => p.Bytes), npm.Count, now);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StatusCachePath)!);
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer))
            {
                w.WriteStartObject();
                w.WriteString("measuredUtc", now);
                w.WriteNumber("junkBytes", result.Item1);
                w.WriteNumber("npmBytes", result.Item2);
                w.WriteNumber("npmCount", result.Item3);
                w.WriteStartArray("rebuildIds");
                foreach (var id in RebuildIds()) w.WriteStringValue(id);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            File.WriteAllBytes(StatusCachePath, buffer.ToArray());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return result;
    }
}

internal static partial class Commands
{
    /// <summary>
    /// watch [--every SECONDS] [--floor SIZE] [--once]: one JSON line per event (drive-low,
    /// drive-ok, fill-soon, agent-change, ai-growth), until stopped. --once looks once and exits, for tests
    /// and schedulers. The floor defaults to the policy's autopilot floor.
    /// </summary>
    private static async Task<int> WatchAsync(string[] args)
    {
        var every = int.TryParse(ValueAfter(args, "--every"), out var s) && s >= 5 ? s : 60;
        var policy = PlanStore.LoadPolicy(PlanStore.DefaultPolicyPath);
        var floor = ValueAfter(args, "--floor") is { } f && ParseSize(f) is { } parsed ? parsed : policy.AutopilotFloorBytes;
        var once = args.Contains("--once", StringComparer.OrdinalIgnoreCase);
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        WatchObservation? previous = null;
        while (true)
        {
            var history = await new SqliteSnapshotStore(SqliteSnapshotStore.DefaultDatabasePath).GetAllAsync();
            var run = ActionStore.Runs().FirstOrDefault();
            var now = new WatchObservation(DateTime.UtcNow, new DriveInfo(Path.GetPathRoot(profile)!).AvailableFreeSpace, floor,
                FillForecast.Estimate(history, DateTime.UtcNow)?.DaysUntilFull, run?.RunId, run?.By,
                DevStorage.Core.Analysis.AiGrowthGate.LoadWarned(DevStorage.Core.Analysis.AiGrowthGate.DefaultWarnedPath));

            foreach (var e in WatchEvents.Next(previous, now))
            {
                using var buffer = new MemoryStream();
                using (var w = new Utf8JsonWriter(buffer))
                {
                    w.WriteStartObject();
                    w.WriteString("schema", "devstorage.event/1");
                    w.WriteString("event", e.Kind);
                    w.WriteString("utc", e.Utc);
                    w.WriteString("message", e.Message);
                    if (e.FreeBytes is { } fb) w.WriteNumber("freeBytes", fb);
                    if (e.DaysUntilFull is { } d) w.WriteNumber("daysUntilFull", Math.Round(d, 1));
                    if (e.RunId is not null) w.WriteString("runId", e.RunId);
                    if (e.Tool is not null) w.WriteString("tool", e.Tool);
                    w.WriteEndObject();
                }
                Console.WriteLine(System.Text.Encoding.UTF8.GetString(buffer.ToArray()));
            }
            Console.Out.Flush();

            if (once) return 0;
            previous = now;
            await Task.Delay(TimeSpan.FromSeconds(every));
        }
    }
}

internal static partial class Commands
{
    /// <summary>After a change to junk or npm tools, the kept totals are no longer true.</summary>
    private static void ForgetMeasuredStatus()
    {
        try { File.Delete(StatusCachePath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
