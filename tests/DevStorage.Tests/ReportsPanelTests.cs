using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;
using DevStorage.Data;

namespace DevStorage.Tests;

/// <summary>The window's reports, reading only sandbox folders.</summary>
public sealed class ReportsPanelTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    [Fact]
    public async Task Reports_list_models_and_downloads_and_change_nothing()
    {
        using var s = new SandboxDirectory();
        s.CreateFile(Path.Combine("hub", "models--org--demo", "snapshots", "x", "model.safetensors"), 4096);
        var download = s.CreateFile(Path.Combine("Downloads", "setup.exe"), 60 * 1024 * 1024);

        var vm = new MainViewModel(new EmptyScanner(), new SqliteSnapshotStore(Path.Combine(s.Root, "h.db")), new FakeClipboard())
        {
            RuntimeRoots = new([], [], null, null),
            ListTestBrowsers = () => [],
            ListProcesses = () => [],
            OllamaModelsFolder = Path.Combine(s.Root, "no-ollama"),
            StoreMovesSource = () => [],
            HuggingFaceHubFolder = Path.Combine(s.Root, "hub"),
            LmStudioModelsFolders = [Path.Combine(s.Root, "lmstudio")],
            DownloadsFolder = Path.Combine(s.Root, "Downloads"),
            IncludeDocker = false,
            MediaFolders = [Path.Combine(s.Root, "Videos")]
        };

        await vm.ShowReportsCommand.ExecuteAsync(null);

        Assert.True(vm.ShowReports);
        Assert.Contains("org/demo", vm.ReportsText);
        Assert.Contains("setup.exe", vm.ReportsText);
        // The same items as cards: the model with its tool's command to copy, the download with no command.
        Assert.Contains(vm.ReportSections, c => c.Rows.Any(r => r.Title.Contains("org/demo") && r.HasCommand));
        Assert.Contains(vm.ReportSections, c => c.Rows.Any(r => r.Title == "setup.exe" && !r.HasCommand));
        // Sections with nothing in them (no history yet, no Node or Java, no videos) are left out entirely.
        Assert.DoesNotContain("What grew", vm.ReportsText);
        Assert.DoesNotContain("Node and Java versions", vm.ReportsText);
        Assert.DoesNotContain("Large videos", vm.ReportsText);
        Assert.True(File.Exists(download));
    }
}

public sealed class ReportSelectionTests
{
    private sealed class NoScan : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class NoClipboard : IClipboard { public void SetText(string text) { } }

    [Fact]
    public void The_first_report_is_shown_and_stays_chosen_when_a_row_is_removed()
    {
        using var s = new SandboxDirectory();
        var vm = new MainViewModel(new NoScan(), new SqliteSnapshotStore(Path.Combine(s.Root, "h.db")), new NoClipboard());
        var row = new ReportRowViewModel("1 GB", "a", "", null, 1) { Bytes = 1L << 30 };
        vm.ReportSections.Add(new ReportSectionViewModel("First", "", [row]));
        vm.ReportSections.Add(new ReportSectionViewModel("Second", "", [row, row]));
        Assert.Equal("First", vm.SelectedReportSection?.Heading);
        Assert.Contains("1", vm.SelectedReportSection!.Summary);

        vm.SelectedReportSection = vm.ReportSections[1];
        vm.ReportSections[1] = vm.ReportSections[1] with { Rows = [row] };
        Assert.Equal("Second", vm.SelectedReportSection?.Heading);
        Assert.Single(vm.SelectedReportSection!.Rows);

        Assert.Equal("Docker is not running.", new ReportSectionViewModel("Docker", "Docker is not running.", []).Summary);
    }
}
