using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Analysis;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>npm tools on Installed apps, with a fake npm: a test never uninstalls anything.</summary>
public sealed class NpmPanelTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private sealed class Answer(bool yes) : IConfirmation
    {
        public string Message = "";
        public bool Confirm(string title, string message) { Message = message; return yes; }
    }

    [Fact]
    public async Task Uninstalling_runs_npm_keeps_the_data_folder_and_names_the_startup_entry()
    {
        using var box = new SandboxDirectory();
        var folder = box.CreateDirectory("openclaw");
        var installed = true;
        var calls = new List<string>();
        var answer = new Answer(true);
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: answer)
        {
            ListGames = () => [],
            ListInstalledApps = _ => Task.FromResult<IReadOnlyList<InstalledApp>>([]),
            AppsSeenPath = Path.Combine(box.Root, "seen.json"),
            LeftoverRoots = [],
            DownloadsFolder = Path.Combine(box.Root, "no-downloads"),
            ListNpm = () => installed ? [new NpmGlobal("openclaw", "2026.3.31", folder, 200L << 20, null, @"C:\Users\u\.openclaw", 5L << 20)] : [],
            NpmRunner = (_, a) => { calls.Add(a); installed = false; Directory.Delete(folder); return Task.FromResult(true); },
            ReadStartupApps = _ => Task.FromResult<IReadOnlyList<StartupApp>>(
                [new StartupApp("OpenClaw Gateway", @"C:\Users\u\.openclaw\gateway.cmd", "Startup folder", false, StartupState.On)])
        };
        await vm.ListAppsCommand.ExecuteAsync(null);
        var row = Assert.Single(vm.NpmRows);
        Assert.Contains("version 2026.3.31", row.Detail);
        Assert.StartsWith("1 command-line tool installed with npm, 200.0 MB", vm.NpmStatus);

        await vm.UninstallNpmCommand.ExecuteAsync(row);

        Assert.Equal(["/d /c npm uninstall -g openclaw"], calls);
        Assert.Contains("npm uninstall -g openclaw", answer.Message);
        Assert.Contains(@"C:\Users\u\.openclaw is kept", answer.Message);
        Assert.Empty(vm.NpmRows);
        Assert.StartsWith("openclaw was uninstalled.", vm.NpmStatus);
        Assert.Contains("OpenClaw Gateway still starts at sign-in", vm.NpmStatus);
    }

    [Fact]
    public async Task Declining_runs_nothing()
    {
        var calls = 0;
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(false))
        {
            ListNpm = () => [new NpmGlobal("tool", "1.0.0", @"C:\nowhere\tool", 10, null, null, 0)],
            NpmRunner = (_, _) => { calls++; return Task.FromResult(true); }
        };
        await vm.UninstallNpmCommand.ExecuteAsync(new NpmRowViewModel(vm.ListNpm()[0], "10 B", ""));
        Assert.Equal(0, calls);
    }
}
