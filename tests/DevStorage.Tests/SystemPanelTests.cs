using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Analysis;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class SystemPanelTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard
    {
        public string? Text;
        public void SetText(string text) => Text = text;
    }

    private static readonly SystemItem[] Items =
    [
        new("hibernation", "Hibernation file", 8_000_000_000, "Why", "Turn off", "powercfg /hibernate off", SystemRouteKind.AdminCommand),
        new("windows-old", "Previous Windows installation", 20_000_000_000, "Why", "Open Temporary files", "ms-settings:storagepolicies", SystemRouteKind.Open),
        new("page-file", "Page file", 4_000_000_000, "Why", "No action needed", "", SystemRouteKind.InformationOnly)
    ];

    private static (MainViewModel, FakeClipboard, List<string>) Build()
    {
        var clipboard = new FakeClipboard();
        var started = new List<string>();
        var vm = new MainViewModel(new EmptyScanner(), null, clipboard)
        {
            OneDriveRoots = () => [],   // never the owner's OneDrive
            PhoneBackupRoots = () => [],
            ExtensionRoots = [],
            JunkRoots = new(Path.Combine(Path.GetTempPath(), "ds-nojunk"), Path.Combine(Path.GetTempPath(), "ds-nojunk"), Path.Combine(Path.GetTempPath(), "ds-nojunk")),
            ReadSystemItems = _ => Task.FromResult<IReadOnlyList<SystemItem>>(Items),
            ReadDisks = () => [new DiskInfo("Fast disk", "NVMe SSD", 1_000_000_000_000, DiskHealthState.Healthy),
                               new DiskInfo("Old disk", "SATA HDD", 500_000_000_000, DiskHealthState.Warning)],
            StartProgram = (p, _) => { started.Add(p); return true; }
        };
        return (vm, clipboard, started);
    }

    [Fact]
    public async Task The_total_counts_only_what_Windows_can_free()
    {
        var (vm, _, _) = Build();

        await vm.CheckSystemCommand.ExecuteAsync(null);

        Assert.Equal(3, vm.SystemRows.Count);
        Assert.Contains("26.1 GB", vm.SystemStatus);   // 28 GB, not the page file
        Assert.False(vm.SystemRows.Single(r => r.Item.Id == "page-file").HasAction);
    }

    [Fact]
    public async Task Disk_health_is_shown_in_Windows_own_words_and_a_warning_is_flagged()
    {
        var (vm, _, _) = Build();

        await vm.CheckSystemCommand.ExecuteAsync(null);

        Assert.Equal(["Healthy", "Warning: back up your files soon"], vm.DiskRows.Select(d => d.Health));
        Assert.Equal("NVMe SSD · 931.3 GB", vm.DiskRows[0].Detail);
        Assert.True(vm.HasDiskAttention);
    }

    [Fact]
    public void Windows_reports_at_least_one_disk_with_a_size_and_a_health_state()
    {
        var disks = MainViewModel.ReadDisksFromWindows();

        Assert.NotEmpty(disks);
        Assert.All(disks, d => Assert.True(d.SizeBytes > 0));
    }

    [Fact]
    public async Task Hibernation_is_turned_off_only_after_yes_with_exactly_Windows_own_command()
    {
        foreach (var (yes, prompt, expectRun, expectStatus) in new (bool, bool?, bool, string)[]
                 {
                     (false, true, false, ""),                                         // declined here: nothing runs
                     (true, null, true, "Nothing was changed: the administrator prompt was declined."),
                     (true, true, true, "Hibernation is off and its file is gone. Sleep still works.")
                 })
        {
            var ran = new List<(string, string)>();
            var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(yes))
            {
                OneDriveRoots = () => [],
                PhoneBackupRoots = () => [],
                ExtensionRoots = [],
                JunkRoots = new(Path.Combine(Path.GetTempPath(), "ds-nojunk"), Path.Combine(Path.GetTempPath(), "ds-nojunk"), Path.Combine(Path.GetTempPath(), "ds-nojunk")),
                ReadSystemItems = _ => Task.FromResult<IReadOnlyList<SystemItem>>(Items),
                RunElevated = (p, a) => { ran.Add((p, a)); return Task.FromResult(prompt); }
            };
            await vm.CheckSystemCommand.ExecuteAsync(null);
            var row = vm.SystemRows.Single(r => r.Item.Id == "hibernation");
            Assert.Equal("Turn off hibernation...", row.ActionLabel);

            vm.RunSystemRouteCommand.Execute(row);
            Assert.True(AppFixtureFree.WaitUntil(() => !expectRun || ran.Count == 1));

            Assert.Equal(expectRun ? [("powercfg.exe", "/hibernate off")] : [], ran);
            if (expectStatus.Length > 0) Assert.True(AppFixtureFree.WaitUntil(() => vm.SystemStatus == expectStatus), vm.SystemStatus);
        }
    }

    [Fact]
    public async Task Disk_cleanup_runs_Windows_own_tool_once_after_yes_and_reports_the_measured_change()
    {
        foreach (var yes in new[] { false, true })
        {
            var ran = new List<(string, string)>();
            long free = 100L << 30;
            var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(yes))
            {
                OneDriveRoots = () => [],
                PhoneBackupRoots = () => [],
                ExtensionRoots = [],
                JunkRoots = new(Path.Combine(Path.GetTempPath(), "ds-nojunk"), Path.Combine(Path.GetTempPath(), "ds-nojunk"), Path.Combine(Path.GetTempPath(), "ds-nojunk")),
                ReadSystemItems = _ => Task.FromResult<IReadOnlyList<SystemItem>>(
                    [new("windows-update-downloads", "Windows Update downloads", 500_000_000, "Why", "Open Disk Cleanup", "cleanmgr.exe", SystemRouteKind.Open)]),
                ReadSystemDrive = () => new DriveCapacity { Name = @"C:\", TotalBytes = 1000L << 30, FreeBytes = free },
                RunElevated = (p, a) => { ran.Add((p, a)); free += 3L << 30; return Task.FromResult<bool?>(true); }
            };
            await vm.CheckSystemCommand.ExecuteAsync(null);
            var row = vm.SystemRows.Single();
            Assert.Equal("Clean up with Disk Cleanup...", row.ActionLabel);

            vm.RunSystemRouteCommand.Execute(row);

            if (!yes) { Thread.Sleep(200); Assert.Empty(ran); continue; }
            Assert.True(AppFixtureFree.WaitUntil(() => vm.SystemStatus.StartsWith("Disk Cleanup freed")), vm.SystemStatus);
            Assert.Equal([("cmd.exe", DevStorage.Core.Cleanup.WindowsDiskCleanup.Command())], ran);
            Assert.Equal("Disk Cleanup freed 3.0 GB.", vm.SystemStatus);
        }
    }

    /// <summary>Waits briefly for work started without awaiting (the route button runs it in the background).</summary>
    private static class AppFixtureFree
    {
        public static bool WaitUntil(Func<bool> done)
        {
            // Up to 10 s: the re-check after a route also asks Windows about the disks, which is slow while the whole suite runs.
            for (var i = 0; i < 500 && !done(); i++) Thread.Sleep(20);
            return done();
        }
    }

    [Fact]
    public async Task A_browser_opens_on_its_own_clearing_screen_and_is_not_counted_as_freeable()
    {
        var browser = WindowsSystemItems.BrowserItems([new BrowserDataItem("chrome", "Google Chrome", 9_000_000_000, "C:/c/chrome.exe", "chrome://settings/clearBrowserData", "C:/data")]).Single();
        var started = new List<(string, string)>();
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard())
        {
            OneDriveRoots = () => [],   // never the owner's OneDrive
            PhoneBackupRoots = () => [],
            ExtensionRoots = [],
            JunkRoots = new(Path.Combine(Path.GetTempPath(), "ds-nojunk"), Path.Combine(Path.GetTempPath(), "ds-nojunk"), Path.Combine(Path.GetTempPath(), "ds-nojunk")),
            ReadSystemItems = _ => Task.FromResult<IReadOnlyList<SystemItem>>([.. Items, browser]),
            StartProgram = (p, a) => { started.Add((p, a)); return true; }
        };
        await vm.CheckSystemCommand.ExecuteAsync(null);

        Assert.Contains("26.1 GB", vm.SystemStatus);   // browser data not added
        vm.RunSystemRouteCommand.Execute(vm.SystemRows.Single(r => r.Item.Id == "browser-chrome"));

        Assert.Equal([("C:/c/chrome.exe", "chrome://settings/clearBrowserData")], started);
    }

    [Fact]
    public async Task A_settings_route_opens_Windows_own_page()
    {
        var (vm, _, started) = Build();
        await vm.CheckSystemCommand.ExecuteAsync(null);

        vm.RunSystemRouteCommand.Execute(vm.SystemRows.Single(r => r.Item.Id == "windows-old"));

        Assert.Equal(["ms-settings:storagepolicies"], started);
    }

    private sealed class Answer(bool yes) : IConfirmation
    {
        public bool Confirm(string title, string message) => yes;
    }

    /// <summary>Deletes the generated files it is given, as the Recycle Bin would move them.</summary>
    private sealed class GeneratedBin : DevStorage.Core.Cleanup.IRecycler
    {
        public bool TryRecycle(string path) { File.Delete(path); return true; }
    }

    [Fact]
    public async Task Windows_junk_is_shown_and_cleaned_only_after_saying_yes()
    {
        using var s = new SandboxDirectory();
        var old = s.CreateFile(@"Temp\old.tmp", 4096);
        File.SetCreationTimeUtc(old, DateTime.UtcNow.AddDays(-20));
        File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-20));
        var fresh = s.CreateFile(@"Temp\fresh.tmp", 100);

        MainViewModel Build(bool yes) => new(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(yes))
        {
            OneDriveRoots = () => [],
            PhoneBackupRoots = () => [],
            ExtensionRoots = [],
            JunkRoots = new(Path.Combine(s.Root, "Temp"), Path.Combine(s.Root, "WER"), Path.Combine(s.Root, "Dumps")),
            JunkRecycler = new GeneratedBin(),
            ReadSystemItems = _ => Task.FromResult<IReadOnlyList<SystemItem>>([])
        };

        var no = Build(false);
        await no.CheckSystemCommand.ExecuteAsync(null);
        Assert.True(no.HasJunk);
        Assert.Equal("1 old temporary file, error report or crash dump: 4.0 KB. Windows does not need it.", no.JunkStatus);
        await no.CleanJunkCommand.ExecuteAsync(null);
        Assert.True(File.Exists(old));

        var yes = Build(true);
        await yes.CheckSystemCommand.ExecuteAsync(null);
        await yes.CleanJunkCommand.ExecuteAsync(null);
        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));
        Assert.False(yes.HasJunk);
        Assert.StartsWith("Moved 4.0 KB to the Recycle Bin.", yes.JunkStatus);
    }

    private static readonly OneDriveReport Cloud = new(@"C:\OD", true, 10_000_000_000, 2_000_000_000, 0,
        [new CloudFile(@"C:\OD\holiday.mp4", 3_000_000_000, DateTime.UtcNow.AddDays(-90)),
         new CloudFile(@"C:\OD\old.zip", 1_000_000_000, DateTime.UtcNow.AddDays(-60))]);

    private static (MainViewModel, List<IReadOnlyList<CloudFile>>) BuildOneDrive(bool yes, OneDriveReport report)
    {
        var handed = new List<IReadOnlyList<CloudFile>>();
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(yes))
        {
            OneDriveRoots = () => [@"C:\OD"],
            PhoneBackupRoots = () => [],
            AnalyseOneDrive = _ => report,
            FreeOneDriveFiles = files => { handed.Add(files); return (files.Count, []); },
            ExtensionRoots = [],
            JunkRoots = new(Path.Combine(Path.GetTempPath(), "ds-nojunk"), Path.Combine(Path.GetTempPath(), "ds-nojunk"), Path.Combine(Path.GetTempPath(), "ds-nojunk")),
            ReadSystemItems = _ => Task.FromResult<IReadOnlyList<SystemItem>>(Items),
            ReadDisks = () => []
        };
        return (vm, handed);
    }

    [Fact]
    public async Task OneDrive_files_already_in_the_cloud_are_offered_and_handed_over_only_after_yes()
    {
        var (declined, none) = BuildOneDrive(false, Cloud);
        await declined.CheckSystemCommand.ExecuteAsync(null);
        Assert.True(declined.HasOneDrive);
        Assert.StartsWith("3.7 GB of OneDrive files you have not changed in a month", declined.OneDriveStatus);
        declined.FreeOneDriveSpaceCommand.Execute(null);
        Assert.Empty(none);                                  // "no" changes nothing

        var (vm, handed) = BuildOneDrive(true, Cloud);
        await vm.CheckSystemCommand.ExecuteAsync(null);
        vm.FreeOneDriveSpaceCommand.Execute(null);

        Assert.Equal([@"C:\OD\holiday.mp4", @"C:\OD\old.zip"], Assert.Single(handed).Select(f => f.Path));
        Assert.StartsWith("Handed 2 files to OneDrive", vm.OneDriveStatus);
        Assert.False(vm.CanFreeOneDrive);
    }

    [Fact]
    public async Task OneDrive_with_files_on_demand_off_says_how_to_turn_it_on_and_offers_nothing()
    {
        var (vm, _) = BuildOneDrive(true, new OneDriveReport(@"C:\OD", false, 5_000_000_000, 0, 0, []));
        await vm.CheckSystemCommand.ExecuteAsync(null);

        Assert.Contains("Files On-Demand is off", vm.OneDriveStatus);
        Assert.False(vm.CanFreeOneDrive);
    }

    [Fact]
    public async Task Without_OneDrive_the_card_is_hidden()
    {
        var (vm, _, _) = Build();
        await vm.CheckSystemCommand.ExecuteAsync(null);
        Assert.False(vm.HasOneDrive);
    }

    [Fact]
    public async Task Phone_backups_are_listed_with_device_and_date_and_point_to_Apple_s_own_screens()
    {
        using var s = new SandboxDirectory();
        var root = Path.Combine(s.Root, "Backup");
        s.CreateFile("Backup/00008101-AAA/ab/abcdef", 3_000_000);
        File.WriteAllText(Path.Combine(root, "00008101-AAA", "Info.plist"),
            "<plist version=\"1.0\"><dict><key>Device Name</key><string>Pat's iPhone</string><key>Last Backup Date</key><date>2023-05-01T10:00:00Z</date></dict></plist>");
        var (vm, _, _) = Build();
        var withBackups = new MainViewModel(new EmptyScanner(), null, new FakeClipboard())
        {
            OneDriveRoots = () => [],
            PhoneBackupRoots = () => [root],
            ExtensionRoots = [],
            JunkRoots = new(Path.Combine(Path.GetTempPath(), "ds-nojunk"), Path.Combine(Path.GetTempPath(), "ds-nojunk"), Path.Combine(Path.GetTempPath(), "ds-nojunk")),
            ReadSystemItems = _ => Task.FromResult<IReadOnlyList<SystemItem>>(Items),
            ReadDisks = () => []
        };

        await vm.CheckSystemCommand.ExecuteAsync(null);
        Assert.False(vm.HasPhoneBackups);

        await withBackups.CheckSystemCommand.ExecuteAsync(null);
        var row = Assert.Single(withBackups.PhoneBackupRows);
        Assert.Equal("Pat's iPhone", row.AppName);
        Assert.StartsWith("last backed up", row.Detail);
        Assert.StartsWith("1 phone backup uses 2.9 MB", withBackups.PhoneBackupsStatus);
        Assert.Contains("Apple Devices", withBackups.PhoneBackupsStatus);
        Assert.True(File.Exists(Path.Combine(root, "00008101-AAA", "ab", "abcdef")));   // nothing removed
    }
}
