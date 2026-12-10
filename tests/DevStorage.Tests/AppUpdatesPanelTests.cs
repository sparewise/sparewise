using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Analysis;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>App updates through the view model, with a fake winget: no real app is updated.</summary>
public sealed class AppUpdatesPanelTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private sealed class Answer(bool yes) : IConfirmation
    {
        public string? LastMessage { get; private set; }
        public bool Confirm(string title, string message) { LastMessage = message; return yes; }
    }

    private const string Table =
        "Name             Id                  Version  Available\r\n" +
        "--------------------------------------------------------\r\n" +
        "Notepad++        Notepad++.Notepad++ 8.7.9    8.9.8.1\r\n" +
        "Zoom Workplace   Zoom.Zoom.EXE       7.1.9    7.2.1\r\n" +
        "2 upgrades available.\r\n";

    private static (MainViewModel Vm, List<IReadOnlyList<string>> Calls) Build(bool yes, int updateExitCode = 0)
    {
        var calls = new List<IReadOnlyList<string>>();
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard(), confirmation: new Answer(yes))
        {
            WingetRunner = (args, _, _) =>
            {
                calls.Add(args);
                return Task.FromResult<WingetResult?>(args.Contains("--id") ? new WingetResult(updateExitCode, "") : new WingetResult(0, Table));
            }
        };
        return (vm, calls);
    }

    [Fact]
    public async Task Checking_lists_newer_versions_and_changes_nothing()
    {
        var (vm, calls) = Build(yes: true);

        await vm.CheckAppUpdatesCommand.ExecuteAsync(null);

        Assert.Equal(["Notepad++", "Zoom Workplace"], vm.AppUpdateRows.Select(r => r.Name));
        Assert.Equal("8.7.9 → 8.9.8.1", vm.AppUpdateRows[0].Versions);
        Assert.Equal("2 apps have a newer version. Nothing was changed.", vm.AppUpdatesStatus);
        Assert.DoesNotContain(calls, c => c.Contains("--id"));
    }

    [Fact]
    public async Task Saying_no_updates_nothing_and_saying_yes_updates_only_that_app()
    {
        var (vm, calls) = Build(yes: false);
        await vm.CheckAppUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateAppCommand.ExecuteAsync(vm.AppUpdateRows[1]);
        Assert.DoesNotContain(calls, c => c.Contains("--id"));

        (vm, calls) = Build(yes: true);
        await vm.CheckAppUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateAppCommand.ExecuteAsync(vm.AppUpdateRows[1]);

        var update = Assert.Single(calls, c => c.Contains("--id"));
        Assert.Equal("Zoom.Zoom.EXE", update[2]);
        Assert.Equal(["Notepad++"], vm.AppUpdateRows.Select(r => r.Name));
        Assert.Equal("Updated 1 app.", vm.AppUpdatesStatus);
    }

    [Fact]
    public async Task An_update_that_does_not_finish_stays_listed_and_is_said()
    {
        var (vm, _) = Build(yes: true, updateExitCode: 1);
        await vm.CheckAppUpdatesCommand.ExecuteAsync(null);
        await vm.UpdateAllAppsCommand.ExecuteAsync(null);

        Assert.Equal(2, vm.AppUpdateRows.Count);
        Assert.Equal("Updated 0 apps. 2 did not finish; try them again or update them from each app.", vm.AppUpdatesStatus);
    }
}
