using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;
using DevStorage.Data;

namespace DevStorage.Tests;

/// <summary>
/// The left navigation. Settings are read from a sandbox file and the sign-in
/// switch is a fake, so nothing real is read or written.
/// </summary>
public sealed class NavigationTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private sealed class NoStartup : IStartupRegistration
    {
        public bool IsEnabled => false;
        public string? Set(bool enabled) => null;
    }

    private static MainViewModel Vm(SandboxDirectory s) =>
        new(new EmptyScanner(), new SqliteSnapshotStore(Path.Combine(s.Root, "h.db")), new FakeClipboard())
        {
            PolicyPath = Path.Combine(s.Root, "policy.json"),
            Assistants = () => [],   // never the owner's assistant settings
            Startup = new NoStartup(),
            GradleHome = Path.Combine(s.Root, "no-gradle"),
            DockerConfigPath = Path.Combine(s.Root, "no-docker", "daemon.json"),
            RuntimeRoots = new([], [], null, null),
            OllamaModelsFolder = Path.Combine(s.Root, "none"),
            StoreMovesSource = () => [],
            HuggingFaceHubFolder = Path.Combine(s.Root, "none"),
            LmStudioModelsFolders = [Path.Combine(s.Root, "none")],
            DownloadsFolder = Path.Combine(s.Root, "none"),
            MediaFolders = [Path.Combine(s.Root, "none")],
            IncludeDocker = false
        };

    [Fact]
    public void The_window_opens_on_home()
    {
        using var s = new SandboxDirectory();
        var vm = Vm(s);

        Assert.True(vm.IsHomeSection);
        Assert.Equal(0, vm.SectionIndex);
    }

    [Fact]
    public void Choosing_settings_in_the_list_loads_them_and_closing_returns_to_the_overview()
    {
        using var s = new SandboxDirectory();
        var vm = Vm(s);

        vm.SectionIndex = (int)AppSection.Settings;
        Assert.True(vm.IsSettingsSection);
        Assert.True(vm.ShowSettings);
        Assert.Contains("Autopilot is off", vm.SettingsExplanation);

        vm.CloseSettingsCommand.Execute(null);
        Assert.True(vm.IsOverviewSection);
    }

    [Fact]
    public async Task The_panel_buttons_move_to_their_section()
    {
        using var s = new SandboxDirectory();
        var vm = Vm(s);

        await vm.ShowReportsCommand.ExecuteAsync(null);
        Assert.True(vm.IsReportsSection);

        vm.OpenSettingsCommand.Execute(null);
        Assert.True(vm.IsSettingsSection);

        await vm.FindCompressibleCommand.ExecuteAsync(null);
        Assert.True(vm.IsFreeSpaceSection);
        Assert.Contains("Scan first", vm.CompressSummary);

        await vm.ScanCommand.ExecuteAsync(null);
        Assert.True(vm.IsOverviewSection);
    }

    [Fact]
    public void Free_space_now_explains_itself_before_anything_is_sampled()
    {
        using var s = new SandboxDirectory();
        var vm = Vm(s);

        vm.SectionIndex = (int)AppSection.FreeSpace;

        Assert.True(vm.IsFreeSpaceSection);
        Assert.Contains("Nothing is deleted", vm.CompressSummary);
        Assert.False(vm.HasCompressPlan);
    }

    [Fact]
    public void An_index_outside_the_list_is_ignored()
    {
        using var s = new SandboxDirectory();
        var vm = Vm(s);

        vm.SectionIndex = 9;
        vm.SectionIndex = -1;

        Assert.True(vm.IsHomeSection);
    }
}
