using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;
using DevStorage.Data;

namespace DevStorage.Tests;

/// <summary>
/// Smart Scan shows what it knows as soon as it knows it. The winget check for app updates (20-60 seconds on a real
/// PC, sometimes minutes) used to hold back the dashboard and Smart Care; now they appear once the quick checks are
/// in, and the updates line joins the card when winget answers. Cancel stops the whole thing.
/// </summary>
public sealed class ProgressiveSmartScanTests
{
    private sealed class FakeScanner(params ScanResult[] results) : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>(results);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private sealed class Yes : IConfirmation { public bool Confirm(string title, string message) => true; }

    private static ScanResult Result(string locationId, string path) => new()
    {
        LocationId = locationId, DisplayName = locationId, Category = ArtifactCategory.PackageCache,
        ResolvedPath = path, Exists = true, SizeBytes = 4096, FileCount = 3
    };

    private const string WingetListing = "Name   Id          Version  Available\n----------------------------------\nTool   Some.Tool   1.0      2.0\n1 upgrade available.\n";

    /// <summary>A view model whose every check is a stand-in, so nothing on this PC is read or changed; winget answers when the test says.</summary>
    private static MainViewModel Vm(SandboxDirectory sandbox, TaskCompletionSource<DevStorage.Core.Analysis.WingetResult?> winget) =>
        new(new FakeScanner(Result("npm-cache", sandbox.CreateDirectory("npm-cache"))), new SqliteSnapshotStore(Path.Combine(sandbox.Root, "h.db")),
            new FakeClipboard(), null, null, null, new Yes())
        {
            ListInstalledApps = _ => Task.FromResult<IReadOnlyList<DevStorage.Core.Analysis.InstalledApp>>([]),
            ListGames = () => [],
            ListNpm = () => [],
            AppsSeenPath = Path.Combine(sandbox.Root, "seen.json"),
            LeftoverRoots = [],
            DownloadsFolder = Path.Combine(sandbox.Root, "no-downloads"),
            ReadSystemItems = _ => Task.FromResult<IReadOnlyList<DevStorage.Core.Analysis.SystemItem>>([]),
            ReadStartupApps = _ => Task.FromResult<IReadOnlyList<DevStorage.Core.Analysis.StartupApp>>([]),
            OneDriveRoots = () => [],
            PhoneBackupRoots = () => [],
            ExtensionRoots = [],
            JunkRoots = new(Path.Combine(sandbox.Root, "Temp"), Path.Combine(sandbox.Root, "WER"), Path.Combine(sandbox.Root, "Dumps")),
            ProjectsFolderPath = Path.Combine(sandbox.Root, "no-projects.txt"),
            MapHistoryFolder = Path.Combine(sandbox.Root, "maps"),
            WingetRunner = (_, _, _) => winget.Task,
            // Never the real Recycle Bin: Smart Care in these tests clears sandbox folders only.
            ExecutorFactory = verdict => new DevStorage.Core.Engine.Executor(
                new DevStorage.Core.Cleanup.UndoWindow(Path.Combine(sandbox.Root, "undo"), new Bin()), verdict, Path.Combine(sandbox.Root, "audit.jsonl"), new Bin())
        };

    /// <summary>Waits for a state. Generous: the quick checks read real Windows facts (disks, memory, power) and the whole suite runs at once.</summary>
    private static async Task Until(Func<bool> condition, string what)
    {
        for (var i = 0; i < 1200 && !condition(); i++) await Task.Delay(50);
        Assert.True(condition(), "did not happen within 60 s: " + what);
    }

    [Fact]
    public async Task Smart_Care_is_shown_before_winget_answers_and_gains_the_updates_line_when_it_does()
    {
        using var sandbox = new SandboxDirectory();
        var winget = new TaskCompletionSource<DevStorage.Core.Analysis.WingetResult?>();
        var vm = Vm(sandbox, winget);

        var run = vm.SmartScanCommand.ExecuteAsync(null);
        await Until(() => vm.HasSmartScanned, "the full check's results");

        // Everything but updates is on screen while winget is still being waited for.
        Assert.True(vm.HasCare);
        Assert.True(vm.HasCareCaches);
        Assert.False(vm.HasCareUpdates);
        Assert.True(vm.IsSmartScanning);
        Assert.Equal("Checking for app updates...", vm.SmartScanStep);
        Assert.False(run.IsCompleted);
        Assert.Contains("Nothing was changed.", vm.StatusText);

        winget.SetResult(new(0, WingetListing));
        await run;

        Assert.True(vm.HasCareUpdates);
        Assert.False(vm.CareUpdates);   // still never ticked for the person
        Assert.Single(vm.AppUpdateRows);
        Assert.False(vm.IsSmartScanning);
        Assert.Equal("", vm.SmartScanStep);
    }

    [Fact]
    public async Task A_quick_winget_is_part_of_the_first_card()
    {
        using var sandbox = new SandboxDirectory();
        var winget = new TaskCompletionSource<DevStorage.Core.Analysis.WingetResult?>();
        winget.SetResult(new(0, WingetListing));
        var vm = Vm(sandbox, winget);

        await vm.SmartScanCommand.ExecuteAsync(null);

        Assert.True(vm.HasCareUpdates);
        Assert.True(vm.HasSmartScanned);
    }

    [Fact]
    public async Task A_Smart_Care_result_the_person_already_has_survives_the_late_updates()
    {
        using var sandbox = new SandboxDirectory();
        var winget = new TaskCompletionSource<DevStorage.Core.Analysis.WingetResult?>();
        var vm = Vm(sandbox, winget);

        var run = vm.SmartScanCommand.ExecuteAsync(null);
        await Until(() => vm.HasSmartScanned, "the full check's results");
        vm.CareJunk = false;
        await vm.DoCareCommand.ExecuteAsync(null);
        var result = vm.CareResult;
        Assert.Contains("Caches:", result);

        winget.SetResult(new(0, WingetListing));
        await run;

        Assert.Equal(result, vm.CareResult);
        Assert.True(vm.HasCareUpdates);
    }

    private sealed class Bin : DevStorage.Core.Cleanup.IRecycler
    {
        public bool TryRecycle(string path) { Directory.Delete(path, recursive: true); return true; }
    }

    [Fact]
    public async Task Cancel_ends_the_Smart_Scan_without_waiting_for_winget()
    {
        using var sandbox = new SandboxDirectory();
        var winget = new TaskCompletionSource<DevStorage.Core.Analysis.WingetResult?>();   // never answers
        var vm = Vm(sandbox, winget);

        var run = vm.SmartScanCommand.ExecuteAsync(null);
        await Until(() => vm.HasSmartScanned, "the full check's results");

        vm.CancelCommand.Execute(null);
        await run.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.False(vm.IsSmartScanning);
        Assert.Equal("", vm.SmartScanStep);
        Assert.False(vm.HasCareUpdates);
        Assert.True(vm.SmartScanCommand.CanExecute(null));   // ready for another
    }
}
