using System.Text;
using System.Text.Json;
using DevStorage.Core.Analysis;
using DevStorage.Core.Budgets;
using DevStorage.Core.Cleanup;
using DevStorage.Core.History;
using DevStorage.Core.Locations;
using DevStorage.Core.Scanning;
using DevStorage.Data;



/// <summary>
/// The questions people ask about a drive, for scripts and AI agents: can it come
/// back, is it backed up, what is this folder, why is the drive filling, plus
/// phone backups, OneDrive, installers already used and Storage Sense. All read
/// only; every answer is the same engine the window uses.
///
/// Privacy: the person's own files are summarised, not listed. "Only here" is a
/// total, never a list of the person's folders; OneDrive is totals only.
/// </summary>
internal static partial class Commands
{
    private static readonly string[] UnderstandCommands =
        ["ai-tools", "comeback", "backups", "explain", "why-filling", "week", "phone-backups", "onedrive", "installers", "storage-sense", "games", "runtimes", "app-updates", "extensions", "memory", "slow", "test-browsers", "android-sdk", "wsl-caches", "cache-age", "node-copies", "py-copies", "editor-leftovers", "git-loose", "idle-projects", "project-models", "find", "types", "ages", "health"];

    private static async Task<int> UnderstandAsync(string[] args, bool json) => args[0] switch
    {
        "comeback" => await ComebackAsync(args, json),
        "backups" => Backups(json),
        "explain" => Explain(args, json),
        "why-filling" => await WhyFillingAsync(json),
        "week" => await WeekAsync(json),
        "ai-tools" => await AiToolsAsync(json),
        "phone-backups" => PhoneBackupsReport(json),
        "onedrive" => OneDrive(json),
        "installers" => await InstallersAsync(json),
        "games" => GamesReport(json),
        "runtimes" => await RuntimesReport(json),
        "app-updates" => await AppUpdatesReport(json),
        "extensions" => ExtensionsReport(json),
        "memory" => await MemoryReportAsync(json),
        "slow" => await SlowReportAsync(json),
        "test-browsers" => await TestBrowsersReportAsync(json),
        "android-sdk" => await AndroidSdkReportAsync(json),
        "wsl-caches" => await WslCachesReportAsync(json),
        "cache-age" => CacheAgeReport(args, json),
        "node-copies" => await NodeCopiesReportAsync(args, json),
        "py-copies" => await PyCopiesReportAsync(args, json),
        "editor-leftovers" => EditorLeftoversReport(json),
        "git-loose" => GitLooseReport(args, json),
        "idle-projects" => await IdleProjectsReportAsync(args, json),
        "project-models" => ProjectModelsReport(args, json),
        "find" => FindReport(args, json),
        "types" => TypesReport(args, json),
        "ages" => AgesReport(args, json),
        "health" => HealthReport(json),
        _ => StorageSenseReport(json)
    };

    private static int Json(Action<Utf8JsonWriter> write)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true })) write(w);
        Console.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
        return 0;
    }

    private static async Task<int> ComebackAsync(string[] args, bool json)
    {
        var root = args.Length > 1 && !args[1].StartsWith("--", StringComparison.Ordinal)
            ? args[1]
            : Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System)) ?? @"C:\";
        if (!Directory.Exists(root)) return Fail($"{root} is not a folder or drive", 2);

        // A map made in the last day (by the window's drive map) answers at once; --fresh, or none, walks the drive.
        var recent = args.Contains("--fresh") ? null : FolderTreeFile.LoadRecent(root, TimeSpan.FromDays(1));
        var tree = recent?.Tree ?? await FolderTreeBuilder.BuildAsync(root);
        if (recent is null) KeepLastMap(tree);
        var resolver = new PathResolver();
        var known = CompositeLocationProvider.Default.GetLocations()
            .Select(l => (Path: resolver.Resolve(l.PathTemplate), Kind: Replaceability.KindOf(l)))
            .Where(l => l.Path is not null).Select(l => (l.Path!, l.Kind));
        var apps = await InstalledApps.ListAsync();
        var installs = apps.Select(a => a.InstallLocation).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!);
        var downloads = DownloadsProvenance.Analyse(DownloadsProvenance.DefaultFolder, 1024 * 1024).Files
            .Where(f => f.LooksLikeInstaller && f.SourceUrl is not null).Select(f => (f.Path, f.Bytes));
        var r = Replaceability.Measure(tree.Root, Replaceability.RulesFor(root, known, installs), downloads);

        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.comeback/1");
                w.WriteString("root", root);
                // Where the sizes came from: the drive's last map (with when it was made), or a walk just now.
                w.WriteString("source", recent is null ? "walked" : "last-map");
                if (recent is { } m) w.WriteString("mapMadeUtc", m.MadeUtc);
                w.WriteNumber("totalBytes", r.Total);
                w.WriteStartArray("parts");
                foreach (var kind in Enum.GetValues<Comeback>())
                {
                    w.WriteStartObject();
                    w.WriteString("kind", kind.ToString());
                    w.WriteNumber("bytes", r.Of(kind));
                    // The person's own folders are a total only; the other parts name their biggest folders.
                    if (kind != Comeback.OnlyHere)
                    {
                        w.WriteStartArray("biggest");
                        foreach (var (path, bytes) in r.Biggest[kind])
                        {
                            w.WriteStartObject();
                            w.WriteString("path", path);
                            w.WriteNumber("bytes", bytes);
                            w.WriteEndObject();
                        }
                        w.WriteEndArray();
                    }
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteString("meaning", "Rebuilds: comes back by itself. Downloadable: can be installed or downloaded again. Windows: Windows itself. OnlyHere: not known to exist anywhere else; never removed by this tool.");
                w.WriteEndObject();
            });

        Console.WriteLine(CliText.F("Can it come back?  {0}  ({1} read)\n", root, Size(r.Total)));
        Console.WriteLine(CliText.F("  Rebuilds itself          {0,10}", Size(r.Of(Comeback.Rebuilds))));
        Console.WriteLine(CliText.F("  Can be downloaded again  {0,10}", Size(r.Of(Comeback.Downloadable))));
        Console.WriteLine(CliText.F("  Windows itself           {0,10}", Size(r.Of(Comeback.Windows))));
        Console.WriteLine(CliText.F("  Exists only here         {0,10}   (never removed by this tool)", Size(r.Of(Comeback.OnlyHere))));
        if (recent is { } made)
            Console.WriteLine($"\n  From the drive map made {made.MadeUtc.ToLocalTime():g}. Add --fresh to read the drive again.");
        return 0;
    }

    /// <summary>Keeps a fresh walk as the drive's last map (folders only, no file names), as the window's drive map does.</summary>
    private static void KeepLastMap(FolderTree tree)
    {
        try
        {
            var path = FolderTreeFile.LastMapPath(tree.Root.FullPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            FolderTreeFile.Save(tree, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static int Backups(bool json)
    {
        var folders = BackupCheck.Check(BackupCheck.PersonalFolders(), OneDriveSpace.Roots(), BackupCheck.FileHistoryLastBackup(), DateTime.UtcNow);
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.backups/1");
                w.WriteStartArray("folders");
                foreach (var f in folders)
                {
                    w.WriteStartObject();
                    w.WriteString("name", f.Name);
                    w.WriteString("backup", f.Kind.ToString());
                    if (f.LastBackupUtc is { } last) w.WriteString("lastBackupUtc", last);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteString("meaning", "NoneSeen means no backup this tool can see (OneDrive folder backup or File History in the last 30 days); a copy made by hand is not seen.");
                w.WriteEndObject();
            });

        Console.WriteLine(CliText.T("Backups of your own folders, as far as this tool can see\n"));
        foreach (var f in folders)
            Console.WriteLine($"  {f.Name,-10} {f.Kind switch { BackupKind.OneDrive => CliText.T("backed up by OneDrive"), BackupKind.FileHistory => CliText.F("File History, {0:d}", f.LastBackupUtc), _ => CliText.T("no backup the app can see") }}");
        return 0;
    }

    private static int Explain(string[] args, bool json)
    {
        if (args.Length < 2 || args[1].StartsWith("--", StringComparison.Ordinal)) return Fail("explain needs a folder, for example: explain C:\\Windows\\WinSxS", 2);
        var e = FolderGuide.Explain(args[1], CompositeLocationProvider.Default.GetLocations(), new PathResolver());
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.explain/1");
                w.WriteString("path", args[1]);
                w.WriteBoolean("known", e is not null);
                if (e is not null)
                {
                    w.WriteString("title", e.Title);
                    w.WriteString("verdict", e.Verdict.ToString());
                    w.WriteString("what", e.What);
                }
                w.WriteEndObject();
            });

        Console.WriteLine(e is null ? CliText.F("{0}: not a folder this tool knows. No guess is made.", args[1]) : $"{e.Title}  [{e.Verdict}]\n  {e.What}");
        return 0;
    }

    /// <summary>week: the last seven days in a few facts, from stored scans. Read-only.</summary>
    private static async Task<int> WeekAsync(bool json)
    {
        var history = await new SqliteSnapshotStore(SqliteSnapshotStore.DefaultDatabasePath).GetAllAsync();
        var root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System)) ?? @"C:\";
        var free = new DriveInfo(root).AvailableFreeSpace;
        var week = WeeklySummaries.Build(history, free, DevStorage.Core.Analysis.ModelInventory.Analyse(), DateTime.UtcNow);
        var unusedParts = CacheStaleness.MeasureKnown(LastAccessTracking.Detect(), DateTime.UtcNow).Where(a => CacheStaleness.PartlyClearable.Contains(a.LocationId)).ToList();
        var growsBack = RegrowthAdvice.Find(history);
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.week/1");
                w.WriteBoolean("modifiesDisk", false);
                if (week is null) { w.WriteString("note", "No scans yet. Run a scan first."); w.WriteEndObject(); return; }
                w.WriteNumber("days", Math.Round(week.Days, 1));
                w.WriteNumber("freeBytes", week.FreeBytes);
                if (week.FreeChangeBytes is { } change) w.WriteNumber("freeChangeBytes", change);
                w.WriteStartArray("grewMost");
                foreach (var g in week.Growers)
                {
                    w.WriteStartObject();
                    w.WriteString("id", g.LocationId);
                    w.WriteString("name", DevStorage.Core.Locations.ChromiumAppCacheProvider.Describe(g.LocationId, g.DisplayName));
                    w.WriteNumber("bytes", g.Bytes);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteNumber("unusedModels", week.UnusedModels);
                w.WriteNumber("unusedModelBytes", week.UnusedModelBytes);
                w.WriteBoolean("lowForUpdates", week.LowForUpdates);
                w.WriteNumber("unusedCachePartBytes", unusedParts.Sum(a => a.StaleBytes));
                w.WriteStartArray("growsBack");
                foreach (var g in growsBack)
                {
                    w.WriteStartObject();
                    w.WriteString("id", g.LocationId);
                    w.WriteNumber("daysToRefill", Math.Round(g.DaysToRefill, 1));
                    w.WriteString("advice", g.Advice);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });

        if (week is null) { Console.WriteLine(CliText.T("No scans yet. Run a scan first.")); return 0; }
        var span = week.Days >= 6.5 ? "This week" : $"Over the last {Math.Max(1, Math.Round(week.Days))} day(s)";
        if (week.FreeChangeBytes is { } c)
            Console.WriteLine(c < 0 ? CliText.F("{0} the drive lost {1} of free space.", span, Size(-c)) : CliText.F("{0} the drive gained {1} of free space.", span, Size(c)));
        foreach (var g in week.Growers) Console.WriteLine(CliText.F("  Grew most: {0}, +{1}", DevStorage.Core.Locations.ChromiumAppCacheProvider.Describe(g.LocationId, g.DisplayName), Size(g.Bytes)));
        if (week.UnusedModels > 0)
            Console.WriteLine(CliText.F("  {0} AI model(s) not used for {1} days take {2}.", week.UnusedModels, WeeklySummaries.UnusedModelDays, Size(week.UnusedModelBytes)));
        if (week.LowForUpdates) Console.WriteLine(CliText.F("  Only {0} free: under the 10 GB a monthly Windows update needs.", Size(week.FreeBytes)));
        if (unusedParts.Sum(a => a.StaleBytes) is > 0 and var stale)
            Console.WriteLine(CliText.F("  {0} of package caches nothing has used for 90 days can be cleared on its own: sparewise cache-age", Size(stale)));
        foreach (var g in growsBack) Console.WriteLine(CliText.F("  {0} fills up again in about {1} days. {2}", g.Name, Math.Max(1, Math.Round(g.DaysToRefill)), g.Advice));
        return 0;
    }

    /// <summary>
    /// ai-tools [--json]: each AI tool on this PC, whether it is running, what its folders hold, and how that changed
    /// over the last 7 days of scans. From the recorded history and running program names only; nothing is changed.
    /// </summary>
    private static async Task<int> AiToolsAsync(bool json)
    {
        var history = await new SqliteSnapshotStore(SqliteSnapshotStore.DefaultDatabasePath).GetAllAsync();
        var latest = history.OrderBy(s => s.TakenAtUtc).LastOrDefault();
        var window = DevStorage.Core.History.GrowthWindow.Select(history, 7);
        var running = System.Diagnostics.Process.GetProcesses().Select(p => { using (p) return p.ProcessName; }).ToList();
        var tools = AiToolActivity.Report(latest, window?.Baseline, running);

        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.ai-tools/1");
                w.WriteBoolean("modifiesDisk", false);
                if (latest is null) w.WriteString("note", "No scans yet. Run a scan first.");
                else w.WriteString("scannedUtc", latest.TakenAtUtc);
                w.WriteStartArray("tools");
                foreach (var t in tools)
                {
                    w.WriteStartObject();
                    w.WriteString("key", t.Tool.Key);
                    w.WriteString("name", t.Tool.Name);
                    w.WriteBoolean("running", t.Running);
                    if (t.Tool.HostedBy is { } host) { w.WriteString("hostedBy", host); w.WriteBoolean("hostRunning", t.HostRunning); }
                    w.WriteNumber("bytes", t.Bytes);
                    if (t.GrowthBytes is { } g) { w.WriteNumber("growthBytes", g); w.WriteNumber("growthDays", Math.Round(t.GrowthDays ?? 0, 1)); }
                    w.WriteStartArray("locations");
                    foreach (var id in t.LocationIds) w.WriteStringValue(id);
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });

        if (latest is null) { Console.WriteLine(CliText.T("No scans yet. Run a scan first.")); return 0; }
        foreach (var t in tools)
        {
            var state = t.Running ? CliText.T("running now") : t.HostRunning ? CliText.T("inside VS Code") : "";
            var growth = t.GrowthBytes is > 0 and var g ? CliText.F("+{0} in the last {1} days", Size(g), Math.Max(1, Math.Round(t.GrowthDays ?? 0))) : "";
            Console.WriteLine($"  {Size(t.Bytes),10}  {t.Tool.Name}" + string.Concat(new[] { state, growth }.Where(s => s.Length > 0).Select(s => "  ·  " + s)));
        }
        return 0;
    }

    private static async Task<int> WhyFillingAsync(bool json)
    {
        var history = await new SqliteSnapshotStore(SqliteSnapshotStore.DefaultDatabasePath).GetAllAsync();
        var estimate = FillForecast.Estimate(history, DateTime.UtcNow);
        var cause = FillCause.Explain(history, DateTime.UtcNow);
        var days = FreeSpaceHistory.Daily(history, DateTime.UtcNow);
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.why-filling/1");
                if (estimate is not null)
                {
                    w.WriteNumber("daysUntilFull", Math.Round(estimate.DaysUntilFull, 1));
                    w.WriteNumber("daysUntilFullEarliest", Math.Round(estimate.EarliestDays, 1));
                    w.WriteNumber("daysUntilFullLatest", Math.Round(estimate.LatestDays, 1));
                    w.WriteNumber("bytesPerDay", (long)estimate.BytesPerDay);
                }
                if (cause is not null)
                {
                    w.WriteNumber("observedDays", Math.Round(cause.ObservedDays, 1));
                    w.WriteNumber("driveFreeLostBytes", cause.DriveFreeLostBytes);
                    w.WriteBoolean("mostlyElsewhere", cause.MostlyElsewhere);
                    w.WriteStartArray("growingFastest");
                    foreach (var c in cause.Causes)
                    {
                        w.WriteStartObject();
                        w.WriteString("id", c.LocationId);
                        w.WriteString("name", DevStorage.Core.Locations.ChromiumAppCacheProvider.Describe(c.LocationId, c.DisplayName));
                        w.WriteNumber("bytesPerWeek", c.BytesPerWeek);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                if (estimate is null && cause is null) w.WriteString("note", "Not enough scan history yet (needs at least 3 scans over 3 days).");
                // Free space day by day (last scan of each day, local date), so a clean-up's real effect can be seen.
                w.WriteStartArray("freeSpaceByDay");
                foreach (var d in days)
                {
                    w.WriteStartObject();
                    w.WriteString("day", d.Day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
                    w.WriteNumber("freeBytes", d.FreeBytes);
                    w.WriteNumber("totalBytes", d.TotalBytes);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });

        if (days.Count >= 2)
            Console.WriteLine(CliText.F("Free space over the last {0} days: {1} on {2:yyyy-MM-dd}, ", FreeSpaceHistory.DefaultDays, Size(days[0].FreeBytes), days[0].Day) +
                CliText.F("{0} on {1:yyyy-MM-dd} (lowest {2}).", Size(days[^1].FreeBytes), days[^1].Day, Size(days.Min(d => d.FreeBytes))));
        if (estimate is null && cause is null) { Console.WriteLine(CliText.T("Not enough scan history yet: scan on a few different days.")); return 0; }
        if (estimate is not null) Console.WriteLine(CliText.Forecast(estimate));
        if (cause is not null)
        {
            foreach (var c in cause.Causes) Console.WriteLine(CliText.F("  Growing fastest: {0}, +{1} a week", DevStorage.Core.Locations.ChromiumAppCacheProvider.Describe(c.LocationId, c.DisplayName), Size(c.BytesPerWeek)));
            if (cause.MostlyElsewhere) Console.WriteLine(CliText.T("  Most of the space went to your own files or other programs; `map` shows where."));
        }
        return 0;
    }

    private static int PhoneBackupsReport(bool json)
    {
        var found = PhoneBackups.Find(PhoneBackups.DefaultRoots());
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.phone-backups/1");
                w.WriteStartArray("backups");
                foreach (var b in found)
                {
                    w.WriteStartObject();
                    if (b.DeviceName is not null) w.WriteString("device", b.DeviceName);
                    if (b.ProductType is not null) w.WriteString("model", b.ProductType);
                    if (b.LastBackupUtc is { } last) w.WriteString("lastBackupUtc", last);
                    w.WriteNumber("bytes", b.Bytes);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteString("howToRemove", "Only in Apple's own screens: iTunes (Edit > Preferences > Devices) or the Apple Devices app (Manage backups). A backup may be the only copy of an old phone.");
                w.WriteEndObject();
            });

        if (found.Count == 0) { Console.WriteLine(CliText.T("No iPhone or iPad backups on this PC.")); return 0; }
        foreach (var b in found) Console.WriteLine($"  {b.DeviceName ?? CliText.T("iPhone or iPad"),-30} {b.LastBackupUtc:d}  {Size(b.Bytes),10}");
        Console.WriteLine(CliText.T("\n  Remove only in iTunes (Edit > Preferences > Devices) or Apple Devices (Manage backups)."));
        return 0;
    }

    private static int OneDrive(bool json)
    {
        var reports = OneDriveSpace.Roots().Select(r => OneDriveSpace.Analyse(r, DateTime.UtcNow)).ToList();
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.onedrive/1");
                w.WriteStartArray("folders");
                foreach (var r in reports)
                {
                    w.WriteStartObject();
                    w.WriteBoolean("filesOnDemand", r.FilesOnDemand);
                    w.WriteNumber("downloadedBytes", r.DownloadedBytes);
                    w.WriteNumber("onlineOnlyBytes", r.OnlineOnlyBytes);
                    w.WriteNumber("canFreeBytes", r.CanFreeBytes);
                    w.WriteNumber("canFreeFiles", r.CanFree.Count);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                // iCloud Drive and Photos downloaded to this PC: the person's own files; iCloud's own route keeps them online only.
                w.WriteStartArray("icloud");
                foreach (var f in ICloudSpace.Measure())
                {
                    w.WriteStartObject();
                    w.WriteString("name", f.Name);
                    w.WriteString("path", f.Path);
                    w.WriteNumber("downloadedBytes", f.LocalBytes);
                    w.WriteString("route", ICloudSpace.Route);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteString("note", "Totals only. Making files online-only is done by the person in the window (Windows extras).");
                w.WriteEndObject();
            });

        if (reports.Count == 0) { Console.WriteLine(CliText.T("No OneDrive folder on this PC.")); return 0; }
        foreach (var r in reports)
            Console.WriteLine(r.FilesOnDemand
                ? CliText.F("  OneDrive: {0} of files unchanged for a month could stay in the cloud only.", Size(r.CanFreeBytes))
                : CliText.T("  OneDrive: Files On-Demand is off, so every file is kept on this PC."));
        return 0;
    }

    private static async Task<int> InstallersAsync(bool json)
    {
        var found = UsedInstallers.Find(DownloadsProvenance.DefaultFolder, await InstalledApps.ListAsync());
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.installers/1");
                w.WriteStartArray("installers");
                foreach (var f in found)
                {
                    w.WriteStartObject();
                    w.WriteString("file", Path.GetFileName(f.Path));
                    w.WriteString("forApp", f.AppName);
                    w.WriteNumber("bytes", f.Bytes);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });

        if (found.Count == 0) { Console.WriteLine(CliText.T("No installers in Downloads for programs already installed.")); return 0; }
        foreach (var f in found) Console.WriteLine(CliText.F("  {0,-40} for {1,-30} {2,10}", Path.GetFileName(f.Path), f.AppName, Size(f.Bytes)));
        return 0;
    }

    private static int ExtensionsReport(bool json)
    {
        var found = BrowserExtensions.Find();
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.extensions/1");
                w.WriteStartArray("extensions");
                foreach (var e in found)
                {
                    w.WriteStartObject();
                    w.WriteString("browser", e.Browser);
                    w.WriteString("profile", e.Profile);
                    w.WriteString("id", e.Id);
                    w.WriteString("name", e.Name);
                    w.WriteString("version", e.Version);
                    w.WriteNumber("bytes", e.Bytes);
                    w.WriteNumber("versionsKept", e.VersionsKept);
                    w.WriteString("removeIn", BrowserExtensions.RemoveHow(e.Browser));
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });

        if (found.Count == 0) { Console.WriteLine(CliText.T("No browser extensions found in Edge, Chrome or Brave.")); return 0; }
        foreach (var e in found) Console.WriteLine($"  {Size(e.Bytes),10}  {e.Browser,-6} {e.Profile,-10} {e.Name}");
        Console.WriteLine(CliText.F("  {0} extensions, {1} in total. Remove one in its browser.", found.Count, Size(found.Sum(e => e.Bytes))));
        return 0;
    }

    private static async Task<int> AppUpdatesReport(bool json)
    {
        var updates = await AppUpdates.ListAsync();
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.app-updates/1");
                w.WriteBoolean("wingetAnswered", updates is not null);
                w.WriteStartArray("updates");
                foreach (var u in updates ?? [])
                {
                    w.WriteStartObject();
                    w.WriteString("name", u.Name);
                    w.WriteString("id", u.Id);
                    w.WriteString("version", u.Version);
                    w.WriteString("available", u.Available);
                    w.WriteString("command", $"winget upgrade --id {u.Id} --exact --source winget");
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteString("note", "Listing changes nothing. Updates are run by the person, in the window or with the command shown.");
                w.WriteEndObject();
            });

        if (updates is null) { Console.WriteLine(CliText.T("Could not check: winget is missing or did not answer.")); return 3; }
        if (updates.Count == 0) { Console.WriteLine(CliText.T("Every app winget knows is up to date.")); return 0; }
        foreach (var u in updates) Console.WriteLine($"  {u.Name,-45} {u.Version,-16} -> {u.Available}");
        Console.WriteLine(CliText.F("  {0} apps have a newer version. Update one with: winget upgrade --id <Id> --exact --source winget", updates.Count));
        return 0;
    }

    private static async Task<int> RuntimesReport(bool json)
    {
        var found = await RuntimeVersions.FindAsync();
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.runtimes/1");
                w.WriteStartArray("versions");
                foreach (var r in found)
                {
                    w.WriteStartObject();
                    w.WriteString("kind", r.Kind.ToString());
                    w.WriteString("version", r.Version);
                    w.WriteString("manager", r.Manager);
                    w.WriteString("path", r.Path);
                    w.WriteNumber("bytes", r.Bytes);
                    w.WriteBoolean("inUse", r.InUse);
                    w.WriteBoolean("newerPatchInstalled", r.Superseded);
                    w.WriteString("removeWith", r.RemoveWith);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteString("note", "A project may still need an older version. Remove a version only with the tool that installed it.");
                w.WriteEndObject();
            });

        if (found.Count == 0) { Console.WriteLine(CliText.T("No Node versions from nvm, fnm or Volta, no JDKs in the usual folders, no Python from pyenv, uv or the python.org installer, and no Rust toolchains from rustup.")); return 0; }
        foreach (var r in found)
            Console.WriteLine($"  {Size(r.Bytes),10}  {r.Kind} {r.Version,-14} {r.Manager,-9}" + (r.InUse ? CliText.T(" in use") : r.Superseded ? CliText.T(" newer patch installed") : "") + CliText.F("  remove with: {0}", r.RemoveWith));
        return 0;
    }

    private static int GamesReport(bool json)
    {
        var games = GameLibraries.Find();
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.games/1");
                w.WriteStartArray("games");
                foreach (var g in games)
                {
                    w.WriteStartObject();
                    w.WriteString("store", g.Store.ToString());
                    w.WriteString("name", g.Name);
                    w.WriteString("path", g.InstallPath);
                    w.WriteNumber("bytes", g.Bytes);
                    if (g.LastPlayedUtc is { } played) w.WriteString("lastPlayedUtc", played);
                    if (g.RemoveRoute is not null) w.WriteString("removeRoute", g.RemoveRoute);
                    w.WriteString("removeWith", g.RemoveHow);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteString("note", "Remove a game with its own launcher; deleting its folder leaves the launcher thinking it is installed.");
                w.WriteEndObject();
            });

        if (games.Count == 0) { Console.WriteLine(CliText.T("No Steam, Epic Games or Xbox games found on this PC.")); return 0; }
        foreach (var g in games)
            Console.WriteLine($"  {Size(g.Bytes),10}  {g.Store,-5}  {g.Name}" + (g.LastPlayedUtc is { } p ? CliText.F("  (last played {0:yyyy-MM-dd})", p) : ""));
        Console.WriteLine(CliText.F("  {0,10}  in total. Remove a game with its own launcher.", Size(games.Sum(g => g.Bytes))));
        return 0;
    }

    /// <summary>Crashes, freezes, unexpected shutdowns and failed updates in the last 30 days, and battery wear. Read-only.</summary>
    private static int HealthReport(bool json)
    {
        var groups = StabilityTimeline.Summarize(StabilityTimeline.Read(30));
        var batteries = BatteryHealth.Read();
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.health/1");
                w.WriteBoolean("modifiesDisk", false);
                w.WriteNumber("days", 30);
                w.WriteStartArray("problems");
                foreach (var g in groups)
                {
                    w.WriteStartObject();
                    w.WriteString("kind", g.Kind.ToString());
                    w.WriteString("subject", g.Subject);
                    w.WriteNumber("count", g.Count);
                    w.WriteString("firstUtc", g.FirstUtc);
                    w.WriteString("lastUtc", g.LastUtc);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteStartArray("batteries");
                foreach (var b in batteries)
                {
                    w.WriteStartObject();
                    w.WriteString("name", b.Name);
                    w.WriteNumber("designMilliwattHours", b.DesignMilliwattHours);
                    w.WriteNumber("fullChargeMilliwattHours", b.FullChargeMilliwattHours);
                    if (b.HealthPercent is { } h) w.WriteNumber("healthPercent", h);
                    if (b.CycleCount is { } c) w.WriteNumber("cycleCount", c);
                    w.WriteBoolean("worn", b.HealthPercent < BatteryHealth.WornBelowPercent);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });

        Console.WriteLine(groups.Count == 0
            ? "No crashes, freezes or failed updates recorded in the last 30 days."
            : "In the last 30 days, Windows recorded:");
        foreach (var g in groups)
            Console.WriteLine($"  {g.Count,4} x  {HealthKind(g.Kind)}: {g.Subject}  (last {g.LastUtc.ToLocalTime():d})");
        foreach (var b in batteries)
        {
            if (b.HealthPercent is not { } h) { Console.WriteLine($"Battery {b.Name}: Windows gave no capacity when new."); continue; }
            var cycles = b.CycleCount is { } c ? $", {c} charge cycles" : "";
            var worn = h < BatteryHealth.WornBelowPercent ? " It is worn: it runs out sooner whatever the settings; a new battery is the fix." : "";
            Console.WriteLine($"Battery {b.Name}: holds {h}% of its charge when new{cycles}.{worn}");
        }
        return 0;
    }

    private static string HealthKind(StabilityKind k) => k switch
    {
        StabilityKind.SystemCrash => "Blue screen (Windows stopped)",
        StabilityKind.UnexpectedShutdown => "Shut down without warning (power lost or forced off)",
        StabilityKind.AppCrash => "Program crashed",
        StabilityKind.AppHang => "Program stopped responding",
        _ => "Windows update failed"
    };

    private static int StorageSenseReport(bool json)
    {
        var state = StorageSense.Read();
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.storage-sense/1");
                w.WriteString("state", state.ToString());
                w.WriteString("settingsPage", StorageSense.SettingsPage);
                w.WriteEndObject();
            });
        Console.WriteLine(CliText.F("Windows Storage Sense: {0}. Change it in {1}.", state, StorageSense.SettingsPage));
        return 0;
    }

    private static async Task<int> MemoryReportAsync(bool json)
    {
        var r = await MemoryReport.ReadAsync();
        var tree = AgentSessions.Snapshot();
        var sessions = AgentSessions.Sessions(tree, ListeningPorts.Read());
        var leftRunning = AgentSessions.Orphans(tree, AgentSessions.StartedAfter);
        var advice = r.Pressure switch
        {
            MemoryPressure.Short => "Memory is short: Windows is moving memory to disk, which slows the PC. Close programs you are not using, or turn off startup programs you do not need.",
            MemoryPressure.Tight => "Memory is getting tight. Closing a large program you are not using will help.",
            _ => "Memory has room. Clearing memory or its cache would not make this PC faster."
        };
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.memory/1");
                w.WriteNumber("totalBytes", r.State.TotalBytes);
                w.WriteNumber("availableBytes", r.State.AvailableBytes);
                w.WriteNumber("committedBytes", r.State.CommittedBytes);
                w.WriteNumber("commitLimitBytes", r.State.CommitLimitBytes);
                w.WriteString("pressure", r.Pressure.ToString());
                w.WriteString("advice", advice);
                w.WriteStartArray("aiAgents");
                foreach (var s in sessions)
                {
                    w.WriteStartObject();
                    w.WriteString("agent", s.Agent);
                    w.WriteNumber("bytes", s.Bytes);
                    w.WriteNumber("processes", s.Processes);
                    w.WriteStartArray("started");
                    foreach (var n in s.Started) w.WriteStringValue(n);
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteStartArray("leftRunning");
                foreach (var o in leftRunning)
                {
                    w.WriteStartObject();
                    w.WriteNumber("processId", o.Id);
                    w.WriteString("name", o.Name);
                    w.WriteNumber("bytes", o.Bytes);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteStartArray("programs");
                foreach (var u in r.Top)
                {
                    w.WriteStartObject();
                    w.WriteString("name", u.Name);
                    w.WriteNumber("bytes", u.Bytes);
                    w.WriteNumber("processes", u.Processes);
                    w.WriteBoolean("startsWithWindows", u.StartsWithWindows);
                    w.WriteBoolean("aiAgent", u.AiAgent);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });
        Console.WriteLine(CliText.F("Memory: {0} free of {1}. {2}", Size(r.State.AvailableBytes), Size(r.State.TotalBytes), advice));
        // Two views of the same memory, so each gets a heading: an agent's total includes programs listed again below.
        if (sessions.Count > 0) Console.WriteLine("\n" + CliText.T("AI agents, with everything they started:"));
        foreach (var s in sessions)
            Console.WriteLine(CliText.F("  {0,10}  AI agent {1} ({2} {3}", Size(s.Bytes), s.Agent, s.Processes, s.Processes == 1 ? CliText.T("process") : CliText.T("processes")) + (s.Started.Count > 0 ? CliText.T(", started ") + string.Join(", ", s.Started) : "") + ")");
        foreach (var o in leftRunning)
            Console.WriteLine(CliText.F("  {0,10}  {1} (process {2}) is still running after what started it closed", Size(o.Bytes), o.Name, o.Id));
        if (sessions.Count > 0 && r.Top.Count > 0) Console.WriteLine("\n" + CliText.T("Programs using the most memory:"));
        foreach (var u in r.Top)
            Console.WriteLine($"  {Size(u.Bytes),10}  {u.Name}" + (u.Processes > 1 ? CliText.F(" ({0} processes)", u.Processes) : "") + (u.StartsWithWindows ? CliText.T("  starts with Windows") : "") + (u.AiAgent ? CliText.T("  AI agent") : ""));
        return 0;
    }

    private static async Task<int> SlowReportAsync(bool json)
    {
        var (inputs, findings) = await SlowCheck.RunAsync();
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.slow/1");
                w.WriteNumber("uptimeDays", Math.Round(inputs.Uptime.TotalDays, 1));
                w.WriteString("memory", inputs.Memory.ToString());
                w.WriteBoolean("restartPending", inputs.RestartPending);
                w.WriteBoolean("powerSavingPluggedIn", inputs.PowerSavingPluggedIn);
                w.WriteStartArray("memoryGrowing");
                foreach (var g in inputs.Growing ?? [])
                {
                    w.WriteStartObject();
                    w.WriteString("name", g.Name);
                    w.WriteNumber("fromBytes", g.FromBytes);
                    w.WriteNumber("nowBytes", g.NowBytes);
                    w.WriteNumber("overHours", Math.Round(g.Over.TotalHours));
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                if (inputs.SystemDrive is { } d) { w.WriteString("systemDrive", d.Name); w.WriteNumber("systemDriveFreeBytes", d.FreeBytes); }
                w.WriteStartArray("startupOn");
                foreach (var n in inputs.StartupOn) w.WriteStringValue(n);
                w.WriteEndArray();
                w.WriteStartArray("nextSteps");
                foreach (var s in SpeedSteps.For(inputs, findings))
                {
                    w.WriteStartObject();
                    w.WriteString("cause", s.Cause.ToString());
                    if (s.Tool is null) w.WriteNull("tool"); else w.WriteString("tool", s.Tool);
                    w.WriteStartObject("arguments");
                    foreach (var (k, v) in s.Arguments) w.WriteString(k, v);
                    w.WriteEndObject();
                    w.WriteBoolean("personDecides", s.PersonDecides);
                    w.WriteString("say", s.Say);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteStartArray("findings");
                foreach (var f in findings)
                {
                    w.WriteStartObject();
                    w.WriteString("cause", f.Cause.ToString());
                    w.WriteString("text", f.Text);
                    w.WriteString("fix", f.Fix);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });
        if (findings.Count == 0)
        {
            Console.WriteLine(CliText.T("Nothing found that slows this PC: the drive has room, memory has room, it restarted recently and few programs start with Windows."));
            return 0;
        }
        foreach (var f in findings) Console.WriteLine(CliText.F("- {0}\n  What helps: {1}", f.Text, f.Fix));
        return 0;
    }

    private static async Task<int> TestBrowsersReportAsync(bool json)
    {
        var found = await TestBrowsers.ListAsync();
        var older = found.Where(b => !b.Newest).ToList();
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.test-browsers/1");
                w.WriteNumber("olderBytes", older.Sum(b => b.Bytes));
                w.WriteStartArray("browsers");
                foreach (var b in found)
                {
                    w.WriteStartObject();
                    w.WriteString("tool", b.Tool);
                    w.WriteString("browser", b.Browser);
                    w.WriteString("version", b.Version);
                    w.WriteString("path", b.Path);
                    w.WriteNumber("bytes", b.Bytes);
                    w.WriteBoolean("newest", b.Newest);
                    w.WriteString("getBackCommand", b.GetBackCommand);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });
        if (found.Count == 0) { Console.WriteLine(CliText.T("No Puppeteer or Playwright browsers on this PC.")); return 0; }
        foreach (var b in found)
            Console.WriteLine($"  {Size(b.Bytes),10}  {b.Tool,-10} {b.Browser} {b.Version}" + (b.Newest ? CliText.T("  (newest)") : ""));
        Console.WriteLine(CliText.F("  {0,10}  in older versions. A project still on an older Puppeteer or Playwright can download its version again with the tool's install command.", Size(older.Sum(b => b.Bytes))));
        return 0;
    }
    private static async Task<int> AndroidSdkReportAsync(bool json)
    {
        var parts = await AndroidSdkParts.ListAsync();
        var older = parts.Where(p => !p.Newest).ToList();
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.android-sdk/1");
                w.WriteString("sdk", AndroidSdkParts.DefaultRoot);
                w.WriteNumber("olderBytes", older.Sum(p => p.Bytes));
                w.WriteStartArray("parts");
                foreach (var p in parts)
                {
                    w.WriteStartObject();
                    w.WriteString("kind", p.Kind);
                    w.WriteString("name", p.Name);
                    w.WriteString("path", p.Path);
                    w.WriteNumber("bytes", p.Bytes);
                    w.WriteBoolean("newest", p.Newest);
                    w.WriteString("removeCommand", p.RemoveCommand);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });
        if (parts.Count == 0) { Console.WriteLine(CliText.T("No Android SDK on this PC.")); return 0; }
        foreach (var p in parts)
            Console.WriteLine($"  {Size(p.Bytes),10}  {p.Kind}: {p.Name}" + (p.Newest ? CliText.T("  (newest)") : CliText.F("  remove: {0}", p.RemoveCommand)));
        Console.WriteLine(CliText.F("  {0,10}  in older versions. A project that needs one downloads it again through Android Studio.", Size(older.Sum(p => p.Bytes))));
        return 0;
    }
    private static async Task<int> NodeCopiesReportAsync(string[] args, bool json)
    {
        if (args.Length < 2 || args[1].StartsWith("--", StringComparison.Ordinal))
            return Fail("node-copies needs your projects folder, for example: node-copies C:\\code", 2);
        var root = Path.GetFullPath(args[1]);
        PackageCopiesReport report;
        using (var looking = ConsoleProgress.For(CliText.T("Looking through projects")))
        {
            var artifacts = await new DevStorage.Core.Scanning.ProjectScanner().ScanAsync(root, looking);
            using var reading = ConsoleProgress.For(CliText.T("Reading node_modules folders"));
            report = PackageCopiesReport.From(await new NodeModulesAnalyzer().AnalyseAsync(artifacts, reading));
        }
        if (json) return CopiesJson("devstorage.node-copies/1", root, report);
        Console.WriteLine(CliText.F("{0} project(s) with their own node_modules", report.Projects) +
                          (report.AlreadyShared > 0 ? CliText.F("; {0} already use pnpm's shared store", report.AlreadyShared) : "") + ".");
        if (report.Packages.Count == 0) { Console.WriteLine(CliText.T("No package is stored twice at the same version.")); return 0; }
        foreach (var p in report.Packages.Take(15))
            Console.WriteLine(CliText.F("  {0,10}  {1}@{2} in {3} projects", Size(p.ExtraBytes), p.Name, p.Version, p.Copies));
        Console.WriteLine(CliText.F("  {0,10}  at least, is the same package at the same version stored again.", Size(report.ExtraBytes)));
        Console.WriteLine(CliText.T("pnpm keeps one copy for every project (npm install -g pnpm, then pnpm import and pnpm install in a project)."));
        return 0;
    }

    private static async Task<int> IdleProjectsReportAsync(string[] args, bool json)
    {
        if (args.Length < 2 || args[1].StartsWith("--", StringComparison.Ordinal))
            return Fail("idle-projects needs your projects folder, for example: idle-projects C:\\code", 2);
        var root = Path.GetFullPath(args[1]);
        var days = int.TryParse(ValueAfter(args, "--days"), out var d) && d > 0 ? d : 180;
        var now = DateTime.UtcNow;
        IReadOnlyList<DevStorage.Core.Models.ProjectArtifact> all;
        using (var looking = ConsoleProgress.For(CliText.T("Looking through projects")))
            all = await new DevStorage.Core.Scanning.ProjectScanner().ScanAsync(root, looking);
        var idle = IdleProjects.Find(all, days, now, root)
            .Select(p => (p.Path, Changed: p.LastChangedUtc, Rebuildable: p.RebuildableBytes, Kinds: p.Kinds)).ToList();
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.idle-projects/1");
                w.WriteString("folder", root);
                w.WriteNumber("idleDays", days);
                w.WriteString("note", "Hibernating packs a project into one verified archive without what rebuilds and needs the person: sparewise hibernate PROJECT (or Hibernate in the window).");
                w.WriteStartArray("projects");
                foreach (var p in idle)
                {
                    w.WriteStartObject();
                    w.WriteString("path", p.Path);
                    w.WriteString("lastChangedUtc", p.Changed);
                    w.WriteNumber("rebuildableBytes", p.Rebuildable);
                    w.WriteStartArray("rebuildable");
                    foreach (var k in p.Kinds) w.WriteStringValue(k);
                    w.WriteEndArray();
                    w.WriteString("command", $"sparewise hibernate \"{p.Path}\"");
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });
        if (idle.Count == 0) { Console.WriteLine(CliText.F("No project with 50 MB or more of build output is unchanged for {0} days.", days)); return 0; }
        foreach (var p in idle)
            Console.WriteLine(CliText.F("  {0,10}  {1}  (unchanged since {2:d}; {3})", Size(p.Rebuildable), p.Path, p.Changed.ToLocalTime(), string.Join(", ", p.Kinds)));
        Console.WriteLine(CliText.T("Hibernate one to pack it without what rebuilds: sparewise hibernate \"PROJECT\""));
        return 0;
    }

    private static int ProjectModelsReport(string[] args, bool json)
    {
        if (args.Length < 2 || args[1].StartsWith("--", StringComparison.Ordinal))
            return Fail("project-models needs your projects folder, for example: project-models C:\\code", 2);
        var root = Path.GetFullPath(args[1]);
        var copies = ProjectModelCopies.Find(root);
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.project-models/1");
                w.WriteString("folder", root);
                w.WriteNumber("duplicateBytes", copies.Sum(c => c.Bytes));
                w.WriteStartArray("copies");
                foreach (var c in copies)
                {
                    w.WriteStartObject();
                    w.WriteString("projectFile", c.ProjectFile);
                    w.WriteNumber("bytes", c.Bytes);
                    w.WriteString("tool", c.Tool);
                    w.WriteString("model", c.Model);
                    w.WriteString("storedAt", c.StoredAt);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });
        if (copies.Count == 0) { Console.WriteLine(CliText.T("No model file in these projects is a copy of one Ollama, LM Studio or Hugging Face keeps.")); return 0; }
        foreach (var c in copies)
            Console.WriteLine(CliText.F("  {0,10}  {1}\n              is the same file as {2}: {3}", Size(c.Bytes), c.ProjectFile, c.Tool, c.Model));
        Console.WriteLine(CliText.F("  {0} is stored twice. A project can load the model from the tool's copy instead.", Size(copies.Sum(c => c.Bytes))));
        return 0;
    }

    private static int GitLooseReport(string[] args, bool json)
    {
        if (args.Length < 2 || args[1].StartsWith("--", StringComparison.Ordinal))
            return Fail("git-loose needs your projects folder, for example: git-loose C:\\code", 2);
        var root = Path.GetFullPath(args[1]);
        var found = GitLooseObjects.Find(root);
        var repos = GitLooseObjects.Measure(found);
        var lfs = GitLfsObjects.Measure(found);
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.git-loose/1");
                w.WriteString("folder", root);
                w.WriteNumber("looseBytes", repos.Sum(r => r.LooseBytes));
                w.WriteStartArray("repositories");
                foreach (var r in repos)
                {
                    w.WriteStartObject();
                    w.WriteString("path", r.Repository);
                    w.WriteNumber("looseBytes", r.LooseBytes);
                    w.WriteNumber("looseObjects", r.LooseCount);
                    w.WriteString("command", r.Command);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                // Git LFS stores with 50 MB or more: old large-file versions git lfs prune can drop (the server keeps them).
                w.WriteNumber("lfsBytes", lfs.Sum(r => r.LfsBytes));
                w.WriteStartArray("lfs");
                foreach (var r in lfs)
                {
                    w.WriteStartObject();
                    w.WriteString("path", r.Repository);
                    w.WriteNumber("lfsBytes", r.LfsBytes);
                    w.WriteNumber("lfsFiles", r.LfsCount);
                    w.WriteString("command", r.Command);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });
        foreach (var r in lfs)
            Console.WriteLine(CliText.F("  {0,10}  Git LFS files in {1}\n              {2}", Size(r.LfsBytes), r.Repository, r.Command));
        if (repos.Count == 0) { Console.WriteLine(CliText.T("No repository has more than 50 MB of loose objects.")); return 0; }
        foreach (var r in repos)
            Console.WriteLine(CliText.F("  {0,10}  {1} loose objects in {2}\n              {3}", Size(r.LooseBytes), r.LooseCount, r.Repository, r.Command));
        Console.WriteLine(CliText.F("  {0,10}  in loose objects. git gc packs them, usually into much less; the history stays complete.", Size(repos.Sum(r => r.LooseBytes))));
        return 0;
    }

    private static int EditorLeftoversReport(bool json)
    {
        var found = EditorExtensionLeftovers.Find();
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.editor-leftovers/1");
                w.WriteNumber("totalBytes", found.Sum(f => f.Bytes));
                w.WriteStartArray("folders");
                foreach (var l in found)
                {
                    w.WriteStartObject();
                    w.WriteString("editor", l.Editor);
                    w.WriteString("name", l.Name);
                    w.WriteString("path", l.Path);
                    w.WriteNumber("bytes", l.Bytes);
                    w.WriteBoolean("unfinished", l.Unfinished);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                // Editors' second copy of their state database (100 MB or more): removable in Reports; the database stays.
                w.WriteStartArray("stateBackups");
                foreach (var b in EditorStateBackups.Find())
                {
                    w.WriteStartObject();
                    w.WriteString("editor", b.Editor);
                    w.WriteString("path", b.Path);
                    w.WriteNumber("bytes", b.Bytes);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });
        if (found.Count == 0) { Console.WriteLine(CliText.T("No unused extension folders in VS Code, Cursor or Windsurf.")); return 0; }
        foreach (var l in found)
            Console.WriteLine($"  {Size(l.Bytes),10}  {l.Editor}: {l.Name}" + (l.Unfinished ? CliText.T("  (install that did not finish)") : CliText.T("  (older version)")));
        Console.WriteLine(CliText.F("  {0,10}  that no profile uses. Remove them from Reports in the window (to the Recycle Bin).", Size(found.Sum(f => f.Bytes))));
        return 0;
    }

    private static async Task<int> PyCopiesReportAsync(string[] args, bool json)
    {
        if (args.Length < 2 || args[1].StartsWith("--", StringComparison.Ordinal))
            return Fail("py-copies needs your projects folder, for example: py-copies C:\\code", 2);
        var root = Path.GetFullPath(args[1]);
        PackageCopiesReport report;
        using (var looking = ConsoleProgress.For(CliText.T("Looking through projects")))
        {
            var artifacts = await new DevStorage.Core.Scanning.ProjectScanner().ScanAsync(root, looking);
            report = PackageCopiesReport.From(await new PythonEnvironmentAnalyzer().AnalyseAsync(artifacts));
        }
        if (json) return CopiesJson("devstorage.py-copies/1", root, report);
        Console.WriteLine(CliText.F("{0} Python environment(s) with their own packages", report.Projects) +
                          (report.AlreadyShared > 0 ? CliText.F("; {0} made by uv, already sharing one copy", report.AlreadyShared) : "") + ".");
        if (report.Packages.Count == 0) { Console.WriteLine(CliText.T("No package is installed twice at the same version.")); return 0; }
        foreach (var p in report.Packages.Take(15))
            Console.WriteLine(CliText.F("  {0,10}  {1} {2} in {3} environments", Size(p.ExtraBytes), p.Name, p.Version, p.Copies));
        Console.WriteLine(CliText.F("  {0,10}  is the same package at the same version installed again.", Size(report.ExtraBytes)));
        Console.WriteLine(CliText.T("uv keeps one copy and links it into every environment (pip install uv, then uv venv and uv pip install -r requirements.txt)."));
        return 0;
    }

    private static int CopiesJson(string schema, string root, PackageCopiesReport report) => Json(w =>
    {
        w.WriteStartObject();
        w.WriteString("schema", schema);
        w.WriteString("folder", root);
        w.WriteNumber("projects", report.Projects);
        w.WriteNumber("alreadyShared", report.AlreadyShared);
        w.WriteNumber("extraBytes", report.ExtraBytes);
        w.WriteStartArray("packages");
        foreach (var p in report.Packages.Take(50))
        {
            w.WriteStartObject();
            w.WriteString("name", p.Name);
            w.WriteString("version", p.Version);
            w.WriteNumber("copies", p.Copies);
            w.WriteNumber("bytesEach", p.BytesEach);
            w.WriteNumber("extraBytes", p.ExtraBytes);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    });

    private static async Task<int> WslCachesReportAsync(bool json)
    {
        var caches = await WslCaches.FindAsync();
        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.wsl-caches/1");
                w.WriteNumber("totalBytes", caches.Sum(c => c.Bytes));
                w.WriteString("note", "Only running distributions are measured. Run each command inside WSL; space returns to Windows once the distribution's disk is sparse.");
                w.WriteStartArray("caches");
                foreach (var c in caches)
                {
                    w.WriteStartObject();
                    w.WriteString("distro", c.Distro);
                    w.WriteString("name", c.Name);
                    w.WriteString("linuxPath", c.LinuxPath);
                    w.WriteNumber("bytes", c.Bytes);
                    w.WriteString("command", c.Command);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });
        if (caches.Count == 0) { Console.WriteLine(CliText.T("No caches found inside a running WSL distribution (distributions that are not running are not started).")); return 0; }
        foreach (var c in caches)
            Console.WriteLine(CliText.F("  {0,10}  {1}: {2} ({3})  clear inside WSL with: {4}", Size(c.Bytes), c.Distro, c.Name, c.LinuxPath, c.Command));
        Console.WriteLine(CliText.T("  Space freed inside WSL returns to Windows once the distribution's disk is sparse."));
        return 0;
    }
    private static int CacheAgeReport(string[] args, bool json)
    {
        var days = int.TryParse(ValueAfter(args, "--days"), out var d) && d > 0 ? d : CacheStaleness.DefaultDays;
        var availability = LastAccessTracking.Detect();
        var ages = CacheStaleness.MeasureKnown(availability, DateTime.UtcNow, days);

        // sparewise cache-age --clear npm-cache: sets the unused part aside in the undo window, after a yes at the console.
        if (ValueAfter(args, "--clear") is { } clearId)
        {
            if (Console.IsInputRedirected || json)
                return Fail("clearing part of a cache changes files, so a person at the console confirms it.", 3);
            var age = ages.FirstOrDefault(a => a.LocationId.Equals(clearId, StringComparison.OrdinalIgnoreCase));
            if (age is null) return Fail($"no unused part found in {clearId}.", 2);
            if (!CacheStaleness.PartlyClearable.Contains(age.LocationId))
                return Fail(CacheStaleness.ToolCommandFor(age.LocationId) is { } tool ? $"{age.Name} is cleaned by its own tool: {tool}" : $"{age.Name} is cleaned by its own tool.", 3);
            Console.WriteLine(CliText.F("Sets aside {0} of {1} ({2:N0} files nothing has read for {3} days).", Size(age.StaleBytes), age.Name, age.StaleFiles, days));
            Console.WriteLine(CliText.T("The files used recently stay, so the next install does not download everything again."));
            Console.WriteLine(CliText.T("Put back any time with: sparewise undo (they wait in the undo window first)."));
            Console.Write(CliText.T("Type yes to go ahead, anything else to cancel: "));
            if (!string.Equals(Console.ReadLine()?.Trim(), "yes", StringComparison.OrdinalIgnoreCase)) { Console.WriteLine(CliText.T("Cancelled. Nothing changed.")); return 1; }
            var undo = new UndoWindow(UndoWindow.DefaultRoot);
            var (held, problem) = CacheStaleness.ClearUnusedPart(age, undo, availability, DateTime.UtcNow);
            if (held is null) return Fail(problem ?? "nothing was set aside.", 3);
            Console.WriteLine(CliText.F("Done: {0} set aside", Size(held.Bytes)) + (held.LeftInUse > 0 ? CliText.F("; {0} file(s) in use were left.", held.LeftInUse) : ".") + CliText.F(" Undo: sparewise undo {0}", held.Id));
            return 0;
        }

        if (json)
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.cache-age/1");
                w.WriteNumber("days", days);
                w.WriteBoolean("lastReadDatesKept", availability == LastAccessAvailability.Enabled);
                w.WriteNumber("staleBytes", ages.Sum(a => a.StaleBytes));
                w.WriteStartArray("caches");
                foreach (var a in ages)
                {
                    w.WriteStartObject();
                    w.WriteString("id", a.LocationId);
                    w.WriteString("name", a.Name);
                    w.WriteString("path", a.Path);
                    w.WriteNumber("totalBytes", a.TotalBytes);
                    w.WriteNumber("staleBytes", a.StaleBytes);
                    w.WriteNumber("staleFiles", a.StaleFiles);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            });
        if (availability != LastAccessAvailability.Enabled)
        {
            Console.WriteLine(CliText.T("Windows does not keep last-read dates on this drive, so which parts of a cache are unused cannot be measured."));
            return 0;
        }
        if (ages.Count == 0) { Console.WriteLine(CliText.F("No package cache has files unread for {0} days.", days)); return 0; }
        foreach (var a in ages)
            Console.WriteLine(CliText.F("  {0,10} of {1,-10} {2}: not read for {3} days ({4:N0} files)", Size(a.StaleBytes), Size(a.TotalBytes), a.Name, days, a.StaleFiles));
        Console.WriteLine(CliText.F("  {0,10}  in total that nothing has read for {1} days.", Size(ages.Sum(a => a.StaleBytes)), days));
        return 0;
    }
}
