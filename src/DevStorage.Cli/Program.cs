using System.Diagnostics;
using DevStorage.Core.Advice;
using DevStorage.Core.Analysis;
using DevStorage.Core.Cleanup;
using DevStorage.Core.History;
using DevStorage.Core.Locations;
using DevStorage.Core.Models;
using DevStorage.Core.Reporting;
using DevStorage.Core.Scanning;
using DevStorage.Data;

// The default command scans: it reads sizes and records a snapshot, and changes
// nothing else. Only the plan/apply/undo commands (Commands.cs) can move data,
// and only through the engine: a confirmed or policy-approved plan, into the
// undo window or the Recycle Bin. The one permanent action, release, frees
// items already in the undo window and needs a person at the console.
// Any network call (none by default; the CLI itself contacts nothing) would use the system proxy with the user's credentials.
DevStorage.Core.SystemProxy.Apply();

// --help, -h, /? or help: the command list, not a scan (it used to start a full scan, a minute or more).
if (args.Length > 0 && args[0] is "--help" or "-h" or "/?" or "help")
{
    Console.WriteLine(CliHelp.Text);
    return 0;
}

if (Commands.Handles(args))
    return await Commands.RunAsync(args);

// mcp : a Model Context Protocol server on stdio, for AI agents (McpServer.cs).
if (args.Length > 0 && args[0] == "mcp")
    return await McpServer.RunAsync();

// --quiet  : scan and record a snapshot with no output. Suitable for Windows
//            Task Scheduler, which is how storage history becomes a habit.
// --export : write a report next to the given path (.csv or .md).
if (args.Contains("--version", StringComparer.OrdinalIgnoreCase))
{
    // The informational version carries the release tag's version; the "+hash"
    // .NET appends is kept, so a bug report names the exact commit.
    var version = System.Reflection.Assembly.GetEntryAssembly()?.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
    Console.WriteLine($"sparewise {version ?? "unknown"}");
    return 0;
}

// --json : the scan as versioned JSON on stdout (schema devstorage.scan/1), for
//          AI agents and scripts. Nothing else is written to stdout.
var jsonOutput = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
var quiet = jsonOutput || args.Contains("--quiet", StringComparer.OrdinalIgnoreCase);

// --timings : how long each location took, slowest first. Locations are sized
//             in parallel, so these overlap and do not add up to the total.
var timings = args.Contains("--timings", StringComparer.OrdinalIgnoreCase);
var exportIndex = Array.FindIndex(args, a => a.Equals("--export", StringComparison.OrdinalIgnoreCase));
var exportPath = exportIndex >= 0 && exportIndex + 1 < args.Length ? args[exportIndex + 1] : null;

// The projects root is the first bare argument that is not an option's value.
// Without that second condition, `--export report.md` had its path taken as the
// projects root and the tool scanned a file for node_modules.
var consumedIndexes = new HashSet<int>();

if (exportIndex >= 0) consumedIndexes.Add(exportIndex + 1);

var dbFlagIndex = Array.FindIndex(args, a => a.Equals("--db", StringComparison.OrdinalIgnoreCase));
if (dbFlagIndex >= 0) consumedIndexes.Add(dbFlagIndex + 1);

var projectsRoot = args
    .Where((a, i) => !consumedIndexes.Contains(i) && !a.StartsWith("--", StringComparison.Ordinal))
    .FirstOrDefault();

// A folder that does not exist is a typo, not "no projects found".
// A bare word with no path in it is far more likely a mistyped command than a folder.
if (projectsRoot is not null && !Directory.Exists(projectsRoot))
    return Fail(CliHelp.LooksLikeCommand(projectsRoot)
        ? $"Unknown command: {projectsRoot}. Run sparewise --help for the list."
        : $"No such folder: {projectsRoot}", exitCode: 2);

var stopwatch = Stopwatch.StartNew();
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

// --db points at an alternative history file. Useful for a second machine or
// profile, and it is how the forecast output gets exercised without seeding
// fake history into someone's real database.
var dbIndex = Array.FindIndex(args, a => a.Equals("--db", StringComparison.OrdinalIgnoreCase));
var dbPath = dbIndex >= 0 && dbIndex + 1 < args.Length
    ? args[dbIndex + 1]
    : SqliteSnapshotStore.DefaultDatabasePath;

SqliteSnapshotStore store;
Snapshot? previous;

try
{
    store = new SqliteSnapshotStore(dbPath);
    previous = await store.GetLatestAsync(cts.Token);
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
{
    return Fail($"Cannot open the scan history at {dbPath}: {ex.Message}");
}

var lastAccess = LastAccessTracking.Detect();
var locations = CompositeLocationProvider.Default.GetLocations();
var scanner = new KnownLocationScanner(locations);
// The answer builds up while the scan runs, rather than appearing only at the
// end: the line shows what has been found so far and how much of it is safe.
// Progress callbacks can arrive on several threads at once, hence the lock.
var progressLock = new object();
long foundSoFar = 0, safeSoFar = 0;
var locationById = locations.ToDictionary(l => l.Id);

var progress = quiet ? null : new Progress<ScanProgress>(p =>
{
    lock (progressLock)
    {
        if (p.Result is { Exists: true } found)
        {
            foundSoFar += found.SizeBytes;
            if (locationById.TryGetValue(found.LocationId, out var where) && CleanupSafety.Evaluate(where, found.ResolvedPath).CanDelete)
                safeSoFar += found.SizeBytes;
        }

        Console.Write("\r  " + CliText.F("scanning {0}/{1}   found {2}, {3} can be freed", p.Completed, p.Total, Size(foundSoFar), Size(safeSoFar)) + "      ");
    }
});

var results = await scanner.ScanAsync(progress, cts.Token);
stopwatch.Stop();

var drives = new DriveCapacityReader().GetFixedDrives();

// Recorded with the snapshot so a later forecast is about the actual disk
// rather than about the slice of it this tool scans.
var takenAt = DateTime.UtcNow;
await store.SaveAsync(results, takenAt, drives.FirstOrDefault(), cts.Token);

if (exportPath is not null)
{
    var format = Path.GetExtension(exportPath).Equals(".csv", StringComparison.OrdinalIgnoreCase)
        ? ReportFormat.Csv
        : ReportFormat.Markdown;

    var report = ReportExporter.Export(
        results, new DriveCapacityReader().GetFixedDrives(), lastAccess, takenAt, format,
        previous is null ? null : SnapshotDiffer.Compare(previous, (await store.GetLatestAsync(cts.Token))!));

    try
    {
        await File.WriteAllTextAsync(exportPath, report, ReportExporter.FileEncoding, cts.Token);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        return Fail(CliText.F("Cannot write the report to {0}: {1}", exportPath, ex.Message));
    }

    if (!quiet) Console.WriteLine("  " + CliText.F("Report written to {0}", exportPath));
}

if (jsonOutput)
{
    var toolVersion = System.Reflection.Assembly.GetEntryAssembly()?
        .GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
        .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;

    var regrowth = RegrowthAnalyzer.Analyse(await store.GetAllAsync(cts.Token));

    Console.WriteLine(MachineReport.Build(
        results, locations, drives, lastAccess, takenAt, stopwatch.Elapsed,
        toolVersion ?? "unknown", regrowth,
        new DevStorage.Core.Cleanup.UndoWindow(DevStorage.Core.Cleanup.UndoWindow.DefaultRoot).List().Sum(i => i.Bytes)));
    return 0;
}

if (quiet) return 0;

Console.Write("\r" + new string(' ', 100) + "\r");
Console.WriteLine(CliText.F("Sparewise — scanned in {0}s", stopwatch.Elapsed.TotalSeconds.ToString("F1")) + "\n");

var heldNow = new DevStorage.Core.Cleanup.UndoWindow(DevStorage.Core.Cleanup.UndoWindow.DefaultRoot).List();
if (heldNow.Count > 0)
{
    Console.WriteLine("  " + CliText.F("Set aside: {0} from {1} place(s), still using space until deleted for good (sparewise held)",
                      Size(heldNow.Sum(i => i.Bytes)), heldNow.Count) + "\n");
}

if (timings)
{
    Console.WriteLine("  " + CliText.T("Slowest locations (sized in parallel, so these overlap)") + "\n");

    foreach (var slow in results.Where(r => r.Exists).OrderByDescending(r => r.Elapsed).Take(15))
    {
        Console.WriteLine(
            $"    {slow.Elapsed.TotalSeconds,6:F2}s  {slow.DisplayName,-26} {slow.FileCount,10:N0} files  {Size(slow.SizeBytes),10}");
    }

    Console.WriteLine();
}


foreach (var drive in drives)
{
    Console.WriteLine("  " + CliText.F("{0}  {1} used of {2}  ({3} full, {4} free)",
        drive.Name, Size(drive.UsedBytes), Size(drive.TotalBytes), drive.UsedPercentText, Size(drive.FreeBytes)));
}

Console.WriteLine();

var found = results.Where(r => r.Exists && r.SizeBytes > 0).ToList();
var byId = locations.ToDictionary(l => l.Id);

// The answer first, in plain words: what can be had back with no risk, and
// what is a decision. Everything below is the detail behind those two numbers.
// "Safely free" is what the delete rules allow, not every folder that rebuilds: Temp rebuilds but is never removed
// whole, and counting it said 15 GB more than could be freed.
var safe = found.Where(r => CleanupSafety.Evaluate(byId[r.LocationId], r.ResolvedPath).CanDelete).ToList();
var yourCall = found.Except(safe).ToList();
// A folder listed inside another (Chocolatey inside Temp) adds its bytes to the totals once.
var ownSize = NestedSizes.Exclusive(found.Select(r => (r.ResolvedPath, r.SizeBytes)).ToList())
    .Select((bytes, i) => (Result: found[i], Bytes: bytes)).ToDictionary(x => x.Result, x => x.Bytes);

if (found.Count > 0)
{
    Console.WriteLine("  " + CliText.F("You can free {0}: caches that usually rebuild by themselves.", Size(safe.Sum(r => ownSize[r]))));
    Console.WriteLine("  " + CliText.F("Another {0} is your call: models, downloads, tools and virtual machines.", Size(yourCall.Sum(r => ownSize[r]))));
    Console.WriteLine();
}

PrintGroup(CliText.T("Rebuilds itself"), safe);
PrintGroup(CliText.T("Your call"), yourCall);

void PrintGroup(string heading, List<ScanResult> group)
{
    if (group.Count == 0) return;

    Console.WriteLine($"  -- {heading} ({Size(group.Sum(r => r.SizeBytes))}) --");
    Console.WriteLine();

    foreach (var result in group)
    {
        var location = byId[result.LocationId];
        var age = LastAccessTracking.DescribeUsage(
            result.LastAccessUtc, result.LastWriteUtc, lastAccess, DateTime.UtcNow,
            result.LargestFileAccessUtc);

        Console.WriteLine($"  {DevStorage.Core.Locations.ChromiumAppCacheProvider.Describe(result.LocationId, result.DisplayName),-26} {Size(result.SizeBytes),10}   {age}");

        if (PlainLanguage.For(result.LocationId) is { } plain)
            Console.WriteLine($"  {"",-26} {plain}");

        // Uninstall where the thing has an uninstaller, clear where it does not.
        // "No safe cleanup command" was true and useless, and it was what most of
        // the largest findings used to say.
        var suggestion = CleanupCommandBuilder.For(location, result.ResolvedPath);
        var uninstall = UninstallRoutes.For(result.LocationId);

        if (suggestion is not null)
            Console.WriteLine($"  {"",-26} $ {suggestion.Command}");
        else if (uninstall is not null)
            Console.WriteLine($"  {"",-26} {CliText.T("how:")} {uninstall}");
        else
            Console.WriteLine($"  {"",-26} {CliText.T("(no cleanup to suggest for this one)")}");

        Console.WriteLine();
    }
}

Console.WriteLine("  " + CliText.F("Total found: {0}", Size(found.Sum(r => ownSize[r]))));
if (found.Count(r => r.DeniedDirectories > 0) is var partlyRead and > 0)
    Console.WriteLine("  " + CliText.F("{0} location(s) could not be read in full, so the real total is a little larger.", partlyRead));
Console.WriteLine("  " + CliText.F("Not installed: {0} of {1} locations", results.Count(r => !r.Exists), results.Count));
Console.WriteLine($"  {LastAccessTracking.Caveat(lastAccess)}");

// ---- Project-local artifacts, if a projects root was given ------------------

if (projectsRoot is not null)
{
    Console.WriteLine("\n  " + CliText.F("Project artifacts under {0}", projectsRoot) + "\n");

    var projectArtifacts = await new ProjectScanner().ScanAsync(projectsRoot, null, cts.Token);

    foreach (var artifact in projectArtifacts.Take(15))
    {
        Console.WriteLine($"    {Size(artifact.SizeBytes),10}  {artifact.ArtifactKind,-14} {artifact.ProjectPath}");
    }

    if (projectArtifacts.Count > 0)
    {
        Console.WriteLine(
            $"\n    {projectArtifacts.Count} artifacts, {Size(projectArtifacts.Sum(a => a.SizeBytes))} total");

        // How much of that is the same package installed again and again, which
        // is the waste a content-addressable store such as pnpm removes.
        var report = await new NodeModulesAnalyzer().AnalyseAsync(projectArtifacts, null, cts.Token);

        if (report.Duplicates.Count > 0)
        {
            Console.WriteLine(
                $"\n    Across {report.ProjectsExamined} node_modules, " +
                $"{Size(report.RecoverableBytes)} is duplicated packages " +
                $"({report.Duplicates.Count} package versions installed more than once).");
            Console.WriteLine("    " + CliText.T("A shared store such as pnpm keeps one copy and links the rest.") + "\n");

            foreach (var duplicate in report.Duplicates.Take(8))
            {
                Console.WriteLine(
                    $"      {Size(duplicate.RecoverableBytes),10}  " +
                    $"{duplicate.Name}@{duplicate.Version} × {duplicate.Copies}");
            }
        }

        // The same pattern in Python: every virtual environment holds its own
        // copy of every dependency, and torch is two gigabytes.
        var python = await new PythonEnvironmentAnalyzer()
            .AnalyseAsync(projectArtifacts, null, cts.Token);

        if (python.Duplicates.Count > 0)
        {
            Console.WriteLine(
                $"\n    Across {python.EnvironmentsExamined} virtual environments, " +
                $"{Size(python.RecoverableBytes)} is duplicated packages.\n");

            foreach (var duplicate in python.Duplicates.Take(8))
            {
                Console.WriteLine(
                    $"      {Size(duplicate.RecoverableBytes),10}  " +
                    $"{duplicate.Name}=={duplicate.Version} × {duplicate.Copies}");
            }
        }
    }
    else
    {
        Console.WriteLine("    " + CliText.T("None found."));
    }
}

// ---- What changed since the previous scan -----------------------------------
//
// Everything below this used to sit after an early return taken when there was
// no history, so a first scan showed none of it: not the virtual disks, which
// on this machine are the single largest finding, nor the forecast. That is
// exactly the run where someone decides whether the tool is worth keeping.

if (previous is null)
{
    Console.WriteLine("\n  " + CliText.T("First scan recorded. Run again later to see what changed."));
}
else
{
    var current = await store.GetLatestAsync(cts.Token);
    var delta = SnapshotDiffer.Compare(previous, current!);
    var changed = delta.Changed.ToList();
    var newlyTracked = delta.NewlyTracked.ToList();

    Console.WriteLine("\n  " + CliText.F("Since {0}: {1}", Describe(DateTime.UtcNow - delta.FromUtc), Signed(delta.TotalDeltaBytes)));

    if (changed.Count == 0)
    {
        Console.WriteLine("  " + CliText.T("Nothing changed."));
    }

    foreach (var location in changed)
    {
        var note = location.Kind switch
        {
            DeltaKind.Appeared => "  (new)",
            DeltaKind.Disappeared => "  (gone)",
            _ => ""
        };
        Console.WriteLine($"    {location.DisplayName,-26} {Signed(location.DeltaBytes),12}{note}");
    }

    // Newly watched locations are listed apart from the change total: their data
    // may predate the first scan, so counting it as this period's growth would
    // mislead.
    if (newlyTracked.Count > 0)
    {
        var newlySize = Size(newlyTracked.Sum(l => l.CurrentBytes));
        Console.WriteLine();
        Console.WriteLine("  " + CliText.F("Now tracking {0} new locations ({1}), age unknown:", newlyTracked.Count, newlySize));

        foreach (var location in newlyTracked)
            Console.WriteLine($"    {location.DisplayName,-26} {Size(location.CurrentBytes),12}");
    }
}

// ---- .NET versions that accumulate but never leave --------------------------

var dotnet = await new DotnetInstallAnalyzer().AnalyseAsync(ct: cts.Token);

if (dotnet.Installs.Count > 0)
{
    Console.WriteLine(
        $"\n  .NET installs: {Size(dotnet.TotalBytes)} across {dotnet.Installs.Count} versions" +
        $", of which {Size(dotnet.SupersededBytes)} is older patches of a band you also have newer.\n");

    foreach (var install in dotnet.Installs.Take(8))
    {
        Console.WriteLine(
            $"    {Size(install.SizeBytes),10}  {install.Component}  {install.Version}" +
            $"{(install.Superseded ? "   (older patch)" : "")}");
    }

    // Never a raw delete: these are tracked by the Windows installer, and an
    // older patch may still be pinned by a project's global.json.
    Console.WriteLine($"\n    $ {DotnetInstallReport.UninstallGuidance}");
}

// ---- Virtual disks that grow and never shrink -------------------------------

var containerRoots = results
    .Where(r => r.Exists && r.Category == ArtifactCategory.Containers)
    .Select(r => r.ResolvedPath)
    .ToList();

var virtualDisks = VirtualDiskAdvisor.Find(containerRoots, cts.Token);

if (virtualDisks.Count > 0)
{
    Console.WriteLine("\n  " + CliText.T("Virtual disks") + "\n");

    foreach (var disk in virtualDisks)
    {
        var advice = VirtualDiskAdvisor.Advise(disk);

        Console.WriteLine($"    {Size(disk.OnDiskBytes),10}  {disk.Path}");
        Console.WriteLine($"                {(disk.IsSparse ? CliText.T("sparse") : CliText.T("not sparse"))}");
        Console.WriteLine($"                {advice.Explanation}");

        foreach (var step in advice.Steps)
            Console.WriteLine($"                $ {step}");

        Console.WriteLine();
    }
}

// ---- The same model held by two different AI tools --------------------------

if (args.Contains("--duplicates", StringComparer.OrdinalIgnoreCase))
{
    var modelRoots = results
        .Where(r => r.Exists && r.Category == ArtifactCategory.AiModels)
        .Select(r => r.ResolvedPath)
        .ToList();

    Console.WriteLine("\n  " + CliText.F("Comparing {0} AI model locations...", modelRoots.Count) + "\n");

    var duplicates = await new DuplicateFinder().FindAsync(modelRoots, null, cts.Token);

    if (duplicates.Count == 0)
    {
        Console.WriteLine("    " + CliText.T("No duplicated model files found."));
    }
    else
    {
        foreach (var set in duplicates.Take(10))
        {
            Console.WriteLine("    " + CliText.F("{0,10} recoverable — {1} copies:", Size(set.RecoverableBytes), set.Paths.Count));
            foreach (var path in set.Paths) Console.WriteLine($"      {path}");
        }

        Console.WriteLine(
            $"\n    {duplicates.Count} duplicated files, " +
            $"{Size(duplicates.Sum(d => d.RecoverableBytes))} recoverable by keeping one copy each");
    }
}

// ---- What to actually do about all of it ------------------------------------

var plan = ActionPlanner.Plan(results, locations, virtualDisks);

if (plan.Count > 0)
{
    Console.WriteLine("\n  " + CliText.T("Worth doing, best first") + "\n");

    foreach (var action in plan.Take(5))
    {
        var amount = action.RecoverableBytes is { } bytes
            ? Size(bytes)
            : CliText.T("unknown");

        Console.WriteLine($"    {amount,10}  {action.Title}");
        Console.WriteLine($"                {action.Detail}");

        foreach (var step in action.Steps) Console.WriteLine($"                $ {step}");

        Console.WriteLine();
    }

    var certain = plan
        .Where(a => a.Certainty == Certainty.Measured && a.RecoverableBytes is not null)
        .Sum(a => a.RecoverableBytes!.Value);

    // Only the measured figures are added up. Estimates and unknowns are shown
    // individually but never folded into a headline total, which is how a
    // number nobody can stand behind gets published.
    Console.WriteLine("    " + CliText.F("Measured and reversible across the whole list: {0}", Size(certain)));
}

// A projection, only when there is enough history to support one. Silence here
// is the normal case and is not an error.
if (FillForecast.Estimate(await store.GetAllAsync(cts.Token), DateTime.UtcNow) is { } forecast)
{
    Console.WriteLine();
    Console.WriteLine("  " + CliText.Forecast(forecast));
    Console.WriteLine(
        $"    based on {forecast.SnapshotsUsed} scans over {forecast.ObservedDays:F0} days, " +
        $"losing {Size((long)forecast.BytesPerDay)} of free space per day");
}


return 0;

// One plain line on stderr and a non-zero exit, rather than a stack trace.
static int Fail(string message, int exitCode = 1)
{
    Console.Error.WriteLine($"sparewise: {message}");
    return exitCode;
}

static string Signed(long bytes) => bytes switch
{
    > 0 => "+" + Size(bytes),
    < 0 => "-" + Size(-bytes),
    _ => "no change"
};

static string Size(long bytes)
{
    string[] units = ["B", "KB", "MB", "GB", "TB"];
    double value = bytes;
    var unit = 0;
    while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
    return $"{value:F1} {units[unit]}";
}

static string Describe(TimeSpan since) => since.TotalDays switch
{
    < 1 when since.TotalHours < 1 => $"{(int)since.TotalMinutes} minutes ago",
    < 1 => $"{(int)since.TotalHours} hours ago",
    < 2 => "yesterday",
    < 30 => $"{(int)since.TotalDays} days ago",
    < 365 => DevStorage.Core.TimeAgo.Count((int)(since.TotalDays / 30), "month") + " ago",
    _ => DevStorage.Core.TimeAgo.Count((int)(since.TotalDays / 365), "year") + " ago"
};
