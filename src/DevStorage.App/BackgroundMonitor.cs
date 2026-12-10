using System.Windows;
using System.Windows.Threading;
using DevStorage.Core.Diagnostics;
using DevStorage.Core.History;
using DevStorage.Core.Locations;
using DevStorage.Core.Scanning;
using DevStorage.Data;

namespace DevStorage.App;

/// <summary>
/// Sits in the notification area, scans occasionally, and speaks only when
/// something is worth interrupting for.
///
/// This exists because the thing that kills tools like this is not quality, it
/// is frequency: nobody remembers a utility they need three times a year. A
/// scanner is something you run; a monitor is something you keep.
///
/// The bar for speaking is set by <see cref="GrowthAlertPolicy"/> and is
/// deliberately high. Scanning is throttled hard for the same reason — a
/// background process that keeps a disk busy is one that gets uninstalled.
/// </summary>
public sealed class BackgroundMonitor : IDisposable
{
    private static readonly TimeSpan ScanInterval = TimeSpan.FromHours(6);
    private static readonly TimeSpan FirstScanDelay = TimeSpan.FromMinutes(2);

    private readonly TrayIcon _icon;
    private readonly DispatcherTimer _timer;
    private readonly DispatcherTimer _statusTimer;

    private readonly DevStorage.Core.Analysis.MemoryAlertGate _memoryGate = new();
    private int _statusTicks;

    /// <summary>Memory short (Windows is moving memory to disk): one warning naming the biggest users, AI agents first.</summary>
    private void WarnIfMemoryShort()
    {
        var pressure = DevStorage.Core.Analysis.MemoryReport.Assess(DevStorage.Core.Analysis.MemoryReport.ReadState());
        if (!_memoryGate.ShouldWarn(pressure, DateTime.UtcNow)) return;
        var top = DevStorage.Core.Analysis.MemoryReport.Group(DevStorage.Core.Analysis.MemoryHistory.ReadProcesses(), new HashSet<string>(), top: 3);
        var names = string.Join(", ", top.Select(u => $"{u.Name} {ViewModels.LocationRowViewModel.FormatSize(u.Bytes)}"));
        AppLog.Info("Alert: memory short");
        _icon.ShowBalloonTip(Localizer.T("Memory is running low"), Localizer.F("Using the most: {0}. Closing one you are not using will speed the PC up.", names), TrayTipIcon.Warning);
    }

    private readonly DevStorage.Core.Analysis.AiGrowthGate _aiGrowth = new(DevStorage.Core.Analysis.AiGrowthGate.DefaultWarnedPath);
    private bool _aiMeasuring;

    /// <summary>
    /// Free space fell sharply while an AI tool runs: that tool's folders are measured (off the window's thread, about
    /// 20 seconds at most), and a tool that grew several GB within an hour is named once a day. Nothing is changed.
    /// </summary>
    private async Task WatchAiGrowthAsync(DriveCapacity? drive)
    {
        if (drive is null || _aiMeasuring) return;
        var now = DateTime.UtcNow;
        if (!_aiGrowth.DropWorthLooking(now, drive.FreeBytes, drive.TotalBytes)) return;
        _aiMeasuring = true;
        try
        {
            var running = DevStorage.Core.Analysis.AiGrowthGate.RunningTools(ListProcessNames());
            if (running.Count == 0) return;
            var samples = await Task.Run(() => MeasureAiFolders(running, now));
            _aiGrowth.Record(samples, now);
            foreach (var g in _aiGrowth.FastGrowers(now, drive.TotalBytes))
            {
                AppLog.Info($"Alert: {g.Tool.Name} grew {g.GrownBytes} bytes in {g.Over.TotalMinutes:0} minutes");
                if (_lastAlertUtc is { } last && now - last < TimeSpan.FromMinutes(10)) continue;
                _lastAlertUtc = now;
                var veryLow = drive.FreeBytes < DevStorage.Core.Analysis.AiGrowthGate.GrowthThreshold(drive.TotalBytes) * 2;
                _icon.ShowBalloonTip(Localizer.F("{0} is using space quickly", g.Tool.Name),
                    Localizer.F("Its folders grew {0} in the last hour; {1} is left on {2}. If this is a download you started, nothing needs doing. Otherwise open Sparewise to see what grew.",
                        ViewModels.LocationRowViewModel.FormatSize(g.GrownBytes), ViewModels.LocationRowViewModel.FormatSize(drive.FreeBytes), drive.Name),
                    veryLow ? TrayTipIcon.Warning : TrayTipIcon.Info);
            }
        }
        catch (Exception ex) { AppLog.Warn($"AI growth check skipped: {ex.Message}"); }
        finally { _aiMeasuring = false; }
    }

    private static IEnumerable<string> ListProcessNames()
    {
        var names = new List<string>();
        foreach (var p in System.Diagnostics.Process.GetProcesses()) using (p) names.Add(p.ProcessName);
        return names;
    }

    /// <summary>Each running tool's folders, from directory listings only, within about 20 seconds in all.</summary>
    private static List<DevStorage.Core.Analysis.AiFolderSample> MeasureAiFolders(IReadOnlyList<DevStorage.Core.Analysis.AiTool> tools, DateTime now)
    {
        var budget = System.Diagnostics.Stopwatch.StartNew();
        var locations = CompositeLocationProvider.Default.GetLocations();
        var resolver = new PathResolver();
        var samples = new List<DevStorage.Core.Analysis.AiFolderSample>();
        foreach (var tool in tools)
        {
            long bytes = 0;
            var complete = true;
            // Shortest first, and a folder inside one already counted is skipped, so nothing is counted twice.
            var paths = locations.Where(l => DevStorage.Core.Analysis.AiToolActivity.ToolOf(l.Id) == tool)
                .Select(l => resolver.Resolve(l.PathTemplate)).OfType<string>()
                .Select(p => System.IO.Path.GetFullPath(p).TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p.Length).ToList();
            var counted = new List<string>();
            foreach (var path in paths)
            {
                if (budget.Elapsed > TimeSpan.FromSeconds(20)) { complete = false; break; }
                if (counted.Any(c => path.StartsWith(c + "\\", StringComparison.OrdinalIgnoreCase)) || !System.IO.Directory.Exists(path)) continue;
                counted.Add(path);
                bytes += DevStorage.Core.Cleanup.FolderMover.SizeOf(path);
            }
            if (complete) samples.Add(new(now, tool.Key, bytes));
        }
        return samples;
    }

    /// <summary>Refreshes the tooltip and returns the system drive it read, for the autopilot floor check.</summary>
    private DriveCapacity? UpdateTrayText()
    {
        var root = System.IO.Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System))
                   ?? AppDomain.CurrentDomain.BaseDirectory;
        var drive = new DriveCapacityReader().ForPath(root);
        var memory = DevStorage.Core.Analysis.MemoryReport.ReadState();
        var memoryUsed = memory.TotalBytes > 0 ? (int)Math.Round(100.0 * (memory.TotalBytes - memory.AvailableBytes) / memory.TotalBytes) : (int?)null;
        _icon.Text = drive is null ? "Sparewise" : TrayText(drive.Name, drive.FreeBytes, drive.TotalBytes, memoryUsed, _safeToClearBytes);
        return drive;
    }

    private string? _lastPolicyProblem;

    /// <summary>The policy, managed values folded in; a problem with the file is logged when it first appears, not every minute.</summary>
    private DevStorage.Core.Engine.Policy ReadPolicy()
    {
        var (policy, problem) = DevStorage.Core.Engine.PolicyFile.Inspect(DevStorage.Core.Engine.PlanStore.DefaultPolicyPath);
        if (problem != _lastPolicyProblem && problem is not null) AppLog.Warn($"Policy: {problem} Using the safe default.");
        _lastPolicyProblem = problem;
        return DevStorage.Core.Engine.AgentPause.ApplyTo(policy, DevStorage.Core.Engine.PlanStore.DefaultPolicyPath, DateTime.UtcNow);
    }

    /// <summary>
    /// Free space has just been read for the tooltip: when it is under the autopilot floor and autopilot has not
    /// run today, a scan starts now (it ends in <see cref="RunAutopilotAsync"/>) instead of waiting for the next
    /// six-hourly one. The same policy rules and once-a-day limit as that path; nothing happens when they say no.
    /// </summary>
    private async Task CheckAutopilotFloorAsync(DriveCapacity? drive)
    {
        try
        {
            if (drive is null || _scanning) return;
            if (!DevStorage.Core.Engine.AutopilotSchedule.IsDue(drive.FreeBytes, ReadPolicy(), DevStorage.Core.Engine.AutopilotSchedule.ReadLastRunUtc(), DateTime.UtcNow)) return;
            AppLog.Info("Autopilot: free space is under the floor, scanning now");
            await ScanAsync();
        }
        catch (Exception ex) { AppLog.Warn($"Autopilot check skipped: {ex.Message}"); }
    }

    /// <summary>The tray tooltip: drive, free space and how full, within Windows' 63-character limit.</summary>
    public static string TrayText(string driveName, long freeBytes, long totalBytes, int? memoryUsedPercent = null, long safeToClearBytes = 0)
    {
        var full = totalBytes > 0 ? (int)Math.Round(100.0 * (totalBytes - freeBytes) / totalBytes) : 0;
        var text = Localizer.F("Sparewise · {0} {1} free ({2}% full)",
            driveName, ViewModels.LocationRowViewModel.FormatSize(freeBytes), full);
        // From the last background scan: what rebuilds by itself and could be cleared now (100 MB or more).
        if (safeToClearBytes >= 100L * 1024 * 1024 &&
            Localizer.F("{0} can be freed", ViewModels.LocationRowViewModel.FormatSize(safeToClearBytes)) is var safe && text.Length + 1 + safe.Length <= 63)
            text += "\n" + safe;
        // A second line with memory, only when it still fits Windows' 63-character limit whole.
        if (memoryUsedPercent is { } m && Localizer.F("Memory {0}% used", m) is var line && text.Length + 1 + line.Length <= 63)
            text += "\n" + line;
        return text.Length <= 63 ? text : text[..63];
    }
    private readonly ISnapshotStore _store;
    private readonly IKnownLocationScanner _scanner;

    private DateTime? _lastAlertUtc;
    private bool _scanning;

    /// <summary>What the last background scan found safe to clear; shown in the tooltip.</summary>
    private long _safeToClearBytes;

    public BackgroundMonitor()
    {
        // Both overrides exist so the alert can be tested for real without
        // touching the user's history or waiting two minutes.
        var databasePath = Environment.GetEnvironmentVariable("DEVSTORAGE_DB_PATH");
        _store = new SqliteSnapshotStore(
            string.IsNullOrWhiteSpace(databasePath) ? SqliteSnapshotStore.DefaultDatabasePath : databasePath);
        // Two folders at a time: a scan nobody is waiting for should never make the PC feel busy.
        _scanner = new KnownLocationScanner { MaxParallel = 2 };

        _icon = new TrayIcon(Localizer.T("Sparewise — watching for growth"));

        _icon.DoubleClick += ShowWindow;

        _icon.Menu.Items.Add(MenuItem(Localizer.T("Open"), ShowWindow));
        _icon.Menu.Items.Add(MenuItem(Localizer.T("Scan now"), () => ScanAsync().Forget("Tray scan")));
        _icon.Menu.Items.Add(new System.Windows.Controls.Separator());
        _icon.Menu.Items.Add(MenuItem(Localizer.T("Exit"), () => Application.Current.Shutdown()));

        _icon.BalloonTipClicked += ShowWindow;

        // The first scan waits: starting a disk scan the moment someone logs in
        // is exactly the behaviour that gets background tools disabled.
        var firstDelay = int.TryParse(
            Environment.GetEnvironmentVariable("DEVSTORAGE_FIRST_SCAN_SECONDS"), out var seconds) && seconds >= 0
            ? TimeSpan.FromSeconds(seconds)
            : FirstScanDelay;

        _timer = new DispatcherTimer { Interval = firstDelay };
        _timer.Tick += async (_, _) =>
        {
            _timer.Interval = ScanInterval;
            await ScanAsync();
            // The notification-area copy can run for weeks without the window: it keeps updates (and the end of a
            // 7-day pause) on the same once-a-day schedule. It is never closed, so a downloaded update (this one, or one
            // the window downloaded earlier) installs here when no window is open, and the copy starts again in the
            // notification area. With the window open it waits for a later tick.
            await ViewModels.MainViewModel.UpdateIfDueAsync(System.IO.Path.Combine(DevStorage.Core.AppPaths.DataDirectory, "updates.json"));
            if (!WindowOpen() && ViewModels.MainViewModel.InstallPendingUpdateAndRestartInBackground())
                Application.Current.Shutdown();
        };
        _timer.Start();

        // The tooltip says how much disk and memory is free, read every minute. Both are one cheap
        // call each that touches no files. Memory running low is warned about once, not every minute.
        UpdateTrayText();
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _statusTimer.Tick += (_, _) =>
        {
            var drive = UpdateTrayText();
            CheckAutopilotFloorAsync(drive).Forget("Autopilot floor check");
            CleanClosedEditorsAsync().Forget("Editor clean-up");
            WarnIfMemoryShort();
            WatchAiGrowthAsync(drive).Forget("AI growth check");
            if (++_statusTicks % 10 != 0) return;
            // Memory per program, at most once an hour, so a program that keeps growing can be named.
            Task.Run(() => DevStorage.Core.Analysis.MemoryHistory.Record(DevStorage.Core.Analysis.MemoryHistory.ReadProcesses(), DateTime.UtcNow)).Forget("Memory history");
        };
        _statusTimer.Start();

        AppLog.Info("Background monitor started");
    }

    private const uint ProcessModeBackgroundBegin = 0x00100000, ProcessModeBackgroundEnd = 0x00200000;

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetPriorityClass(IntPtr process, uint priorityClass);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    private async Task ScanAsync()
    {
        if (_scanning) return;
        _scanning = true;

        try
        {
            var previous = await _store.GetLatestAsync();
            List<DevStorage.Core.Models.ScanResult> results;
            // Windows' background mode lowers this process's disk and CPU priority while the scan runs.
            var background = SetPriorityClass(GetCurrentProcess(), ProcessModeBackgroundBegin);
            try { results = (await _scanner.ScanAsync()).ToList(); }
            finally { if (background) SetPriorityClass(GetCurrentProcess(), ProcessModeBackgroundEnd); }
            var capacity = new DriveCapacityReader().ForPath(AppDomain.CurrentDomain.BaseDirectory);
            await _store.SaveAsync(results, DateTime.UtcNow, capacity);
            try
            {
                _safeToClearBytes = DevStorage.Core.Engine.ItemBuilder.Build(results, CompositeLocationProvider.Default.GetLocations(), null, LastAccessTracking.Detect())
                    .Where(i => i.Removable).Sum(i => i.Bytes);
                UpdateTrayText();
            }
            catch (Exception ex) { AppLog.Warn($"Safe-to-clear total skipped: {ex.Message}"); }

            // The engine's own tidying (expired holds on to the Recycle Bin, stale plans dropped) runs here, on the
            // tray's schedule, rather than under read-only commands and MCP tools, which must change nothing.
            try
            {
                var recycled = await Task.Run(() => DevStorage.Core.Engine.Housekeeping.Run(new DevStorage.Core.Cleanup.UndoWindow(DevStorage.Core.Cleanup.UndoWindow.DefaultRoot)));
                if (recycled > 0) AppLog.Info($"Undo window: {recycled} expired item(s) moved on to the Recycle Bin");
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { AppLog.Warn($"Undo window housekeeping: {ex.Message}"); }

            await RunAutopilotAsync(results, capacity);
            RemindOfCare(results);

            if (previous is null)
            {
                AppLog.Info("Background scan: first snapshot saved, nothing to compare yet");
                return;
            }

            var current = await _store.GetLatestAsync();
            if (current is null) return;

            var delta = SnapshotDiffer.Compare(previous, current);
            var drive = new DriveCapacityReader().ForPath(AppDomain.CurrentDomain.BaseDirectory);

            // The measured pace, so a drive that will fill within days is said before it is nearly full.
            var forecast = FillForecast.Estimate(await _store.GetAllAsync(), DateTime.UtcNow);
            var alert = GrowthAlertPolicy.Evaluate(delta, drive, DateTime.UtcNow, _lastAlertUtc, say: Localizer.F, forecast: forecast);

            AppLog.Info(
                $"Background scan: {results.Count} locations, change {delta.TotalDeltaBytes:N0} bytes, " +
                (alert is null ? "below the alert bar" : "alerting"));

            if (alert is null) return;

            // A nearly full drive gets a way out that removes nothing: how much
            // compressing cold folders would free right now. Sampling reads some
            // data, which is acceptable here because this alert is rare (at most
            // daily) and only raised when space is genuinely short.
            if (alert.Kind is AlertKind.LowSpace or AlertKind.FillingSoon)
            {
                // Optional extra: if it fails, the warning itself must still be shown.
                try
                {
                    var items = DevStorage.Core.Engine.ItemBuilder.Build(
                        results, CompositeLocationProvider.Default.GetLocations(), null, LastAccessTracking.Detect());
                    var compress = await Task.Run(() => DevStorage.Core.Engine.Planner.CompressCold(items,
                        path => DevStorage.Core.Compression.WofCompressor.Estimate(path, 16L * 1024 * 1024).SavingFraction,
                        parallel: 1));   // the notification-area copy stays in the background: one folder at a time

                    if (compress.FreesNowBytes > 0)
                    {
                        alert = alert with
                        {
                            Details = [.. alert.Details,
                                Localizer.F("Free space now can shrink unused folders, saving about {0}, without deleting anything.", ViewModels.LocationRowViewModel.FormatSize(compress.FreesNowBytes))]
                        };
                    }
                }
                catch (Exception ex)
                {
                    AppLog.Warn($"Compression suggestion skipped: {ex.Message}");
                }
            }

            _lastAlertUtc = DateTime.UtcNow;
            Notify(alert);
        }
        catch (Exception ex)
        {
            // A background scan that fails must stay silent. Interrupting someone
            // to report that a feature they did not ask for did not work is worse
            // than the failure.
            AppLog.Warn($"Background scan failed: {ex.Message}");
        }
        finally
        {
            _scanning = false;
        }
    }

    /// <summary>Editors running at the last check, and when each was last cleaned after closing.</summary>
    private HashSet<string> _editorsBefore = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTime> _editorCleanedUtc = new(StringComparer.OrdinalIgnoreCase);
    private bool _cleaningEditor;

    /// <summary>
    /// When the person turned it on: an editor that closed since the last minute has its rebuilding caches set
    /// aside in the undo window (never the Recycle Bin), at most once a day per editor, with a notification and Undo.
    /// </summary>
    private async Task CleanClosedEditorsAsync()
    {
        if (_cleaningEditor) return;
        _cleaningEditor = true;
        try
        {
            var now = DevStorage.Core.Engine.QuitClean.Running();
            var closed = DevStorage.Core.Engine.QuitClean.Closed(_editorsBefore, now);
            _editorsBefore = now;
            if (closed.Count == 0 || !DevStorage.Core.Engine.QuitClean.IsOn()) return;

            foreach (var editor in closed)
            {
                if (_editorCleanedUtc.TryGetValue(editor, out var last) && DateTime.UtcNow - last < TimeSpan.FromDays(1)) continue;
                var locations = CompositeLocationProvider.Default.GetLocations();
                var resolver = new PathResolver();
                var steps = await Task.Run(() => DevStorage.Core.Engine.QuitClean.Steps(editor, locations, resolver, new DirectorySizer()));
                if (steps.Count == 0) continue;
                var undo = new DevStorage.Core.Cleanup.UndoWindow(DevStorage.Core.Cleanup.UndoWindow.DefaultRoot);
                var executor = new DevStorage.Core.Engine.Executor(undo, DevStorage.Core.Engine.QuitClean.Verdict(locations, resolver),
                    DevStorage.Core.Engine.PlanStore.DefaultAuditPath);
                // The person turned this on in Settings, for exactly this; every step is a reversible hold.
                // Their "Never touch these folders" holds here too.
                var rules = DevStorage.Core.Engine.Policy.Default with { ExcludedPaths = ReadPolicy().ExcludedPaths };
                var outcome = await Task.Run(() => executor.Apply(DevStorage.Core.Engine.Removals.Plan(steps), rules, confirmedByPerson: true));
                _editorCleanedUtc[editor] = DateTime.UtcNow;
                var moved = outcome.Steps.Where(s => s.Status == DevStorage.Core.Engine.StepStatus.Done).Sum(s => s.Step.Bytes);
                AppLog.Info($"Quit clean {editor}: {moved:N0} bytes set aside, run {outcome.RunId}");
                if (moved > 0)
                    _icon.ShowBalloonTip(Localizer.F("{0} closed: set aside {1} of its caches", editor == "Code" ? "VS Code" : editor, ViewModels.LocationRowViewModel.FormatSize(moved)),
                        Localizer.F("They rebuild by themselves. Put them back from Free space now in Sparewise, or: {0}", $"sparewise undo {outcome.RunId}"), TrayTipIcon.Info);
            }
        }
        catch (Exception ex) { AppLog.Warn($"Quit clean skipped: {ex.Message}"); }
        finally { _cleaningEditor = false; }
    }

    /// <summary>
    /// Unattended compression, only when the policy sets a floor and allows unattended reversible changes, at
    /// most once a day (<see cref="DevStorage.Core.Engine.AutopilotSchedule"/>, kept on disk so a restart of the
    /// tray does not reset the day). Its own error handling: a failure here must never stop the scan or its alerts.
    /// </summary>
    private async Task RunAutopilotAsync(IReadOnlyList<DevStorage.Core.Models.ScanResult> results, DriveCapacity? drive)
    {
        try
        {
            if (drive is null) return;
            var policy = ReadPolicy();
            if (!DevStorage.Core.Engine.AutopilotSchedule.IsDue(drive.FreeBytes, policy, DevStorage.Core.Engine.AutopilotSchedule.ReadLastRunUtc(), DateTime.UtcNow)) return;

            // A profile reset at sign-out (virtual desktop, temporary profile) would bring every compressed
            // folder back unshrunk next time, and the undo window with it: nothing worth doing here.
            if (DevStorage.Core.Analysis.MachineProfile.Read().ProfileResetsAtSignOut)
            {
                AppLog.Info("Autopilot: skipped, this profile is reset at sign-out");
                return;
            }

            var items = DevStorage.Core.Engine.ItemBuilder.Build(
                results, CompositeLocationProvider.Default.GetLocations(), null, LastAccessTracking.Detect());
            // A hold an earlier crash or power cut interrupted is settled before anything new runs.
            var undo = new DevStorage.Core.Cleanup.UndoWindow(DevStorage.Core.Cleanup.UndoWindow.DefaultRoot);
            undo.Recover();
            var executor = new DevStorage.Core.Engine.Executor(
                undo,
                (_, _) => new DevStorage.Core.Cleanup.CleanupVerdict
                {
                    Eligibility = DevStorage.Core.Cleanup.CleanupEligibility.Refused, Reason = "autopilot only compresses"
                },
                DevStorage.Core.Engine.PlanStore.DefaultAuditPath);

            var run = await Task.Run(() => DevStorage.Core.Engine.Autopilot.RunUnattended(
                drive.FreeBytes, policy, items,
                path => DevStorage.Core.Compression.WofCompressor.Estimate(path, 16L * 1024 * 1024).SavingFraction,
                executor, DevStorage.Core.Cleanup.UndoWindow.DefaultRoot));

            // The attempt counts, shrunk or not: with the floor checked every minute, "nothing would shrink enough"
            // must not start a scan every minute until tomorrow.
            DevStorage.Core.Engine.AutopilotSchedule.MarkRun(DateTime.UtcNow);
            AppLog.Info($"Autopilot: {run.Reason}");
            if (run.Outcome is not { Applied: true } outcome) return;

            var done = outcome.Steps.Count(s => s.Status == DevStorage.Core.Engine.StepStatus.Done);

            _icon.ShowBalloonTip(Localizer.T("Autopilot freed space without deleting anything"), Localizer.F("Shrank {0} unused folder(s), saving about {1}. Files open as before. Undo: {2}",
                done, ViewModels.LocationRowViewModel.FormatSize(run.Plan!.FreesNowBytes), $"sparewise undo {outcome.RunId}"), TrayTipIcon.Info);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Autopilot skipped: {ex.Message}");
        }
    }

    /// <summary>
    /// The monthly nudge (CareReminder): when caches that rebuild themselves add up to a gigabyte or
    /// more and the window has not been opened for a month, say so once. It counts as this
    /// cycle's one notification, so it never stacks with another.
    /// </summary>
    private void RemindOfCare(IReadOnlyList<DevStorage.Core.Models.ScanResult> results)
    {
        try
        {
            var locations = CompositeLocationProvider.Default.GetLocations().ToDictionary(l => l.Id);
            // What Smart Care would really clear: the delete rules' verdict (Temp rebuilds by itself but is never removed
            // whole, and counting it promised 15 GB more than was there), with a folder inside another counted once.
            var clearable = results.Where(r => r.Exists && r.SizeBytes > 0 && locations.TryGetValue(r.LocationId, out var l)
                && DevStorage.Core.Cleanup.CleanupSafety.Evaluate(l, r.ResolvedPath).CanDelete).ToList();
            var safe = DevStorage.Core.Reporting.NestedSizes.Exclusive(clearable.Select(r => (r.ResolvedPath, r.SizeBytes)).ToList()).Sum();
            var state = CareReminder.Read();
            var now = DateTime.UtcNow;
            if (!CareReminder.ShouldRemind(safe, state.LastOpenedUtc, state.LastRemindedUtc, now)) return;
            if (_lastAlertUtc is { } last && now - last < TimeSpan.FromDays(1)) return;

            _icon.ShowBalloonTip(Localizer.F("You can free {0}", ViewModels.LocationRowViewModel.FormatSize(safe)), Localizer.T("Caches that rebuild themselves. Open Sparewise and choose Smart Scan; Smart Care clears them in one go, to the Recycle Bin."), TrayTipIcon.Info);
            CareReminder.MarkReminded(now);
            _lastAlertUtc = now;
            AppLog.Info($"Care reminder: {safe:N0} bytes");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Care reminder skipped: {ex.Message}");
        }
    }

    private void Notify(GrowthAlert alert)
    {
        AppLog.Info($"Alert: {alert.Headline}");

        _icon.ShowBalloonTip(alert.Headline, alert.Details.Count > 0
            ? string.Join(Environment.NewLine, alert.Details)
            : Localizer.T("Open Sparewise to see what changed."), alert.Kind is AlertKind.LowSpace or AlertKind.FillingSoon
            ? TrayTipIcon.Warning
            : TrayTipIcon.Info);
    }

    /// <summary>A window is on screen (the person may be using it), so nothing restarts now.</summary>
    private static bool WindowOpen() => Application.Current?.MainWindow is { IsVisible: true };

    private static void ShowWindow()
    {
        var window = Application.Current.MainWindow;

        if (window is null)
        {
            window = new MainWindow();
            Localizer.TranslateTree(window);
            Application.Current.MainWindow = window;
        }

        try { window.Show(); }
        catch (InvalidOperationException)
        {
            // The window opened from here earlier was closed; a closed window cannot be shown again, so open a new one.
            window = new MainWindow();
            Localizer.TranslateTree(window);
            Application.Current.MainWindow = window;
            window.Show();
        }
        window.WindowState = WindowState.Normal;
        window.Activate();
    }

    private static System.Windows.Controls.MenuItem MenuItem(string header, Action click)
    {
        var item = new System.Windows.Controls.MenuItem { Header = header };
        item.Click += (_, _) => click();
        return item;
    }

    public void Dispose()
    {
        _timer.Stop();
        _statusTimer.Stop();
                _icon.Dispose();
    }
}
