using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>"Ask about my drive" through the window's own logic: answers and where they lead, nothing changed.</summary>
public sealed class AskPanelTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private static MainViewModel Vm(SandboxDirectory s, List<string> opened) => new(new EmptyScanner(), null, new FakeClipboard())
    {
        PersonalFolders = () => [("Pictures", Path.Combine(s.Root, "Pictures")), ("Desktop", Path.Combine(s.Root, "OneDrive", "Desktop"))],
        OneDriveRoots = () => [Path.Combine(s.Root, "OneDrive")],
        FileHistoryLastBackup = () => null,
        ReadStorageSense = () => DevStorage.Core.Budgets.StorageSenseState.Off,
        StartProgram = (p, _) => { opened.Add(p); return true; }
    };

    [Fact]
    public void Each_kind_of_question_gets_an_answer_and_the_right_place_to_act()
    {
        using var s = new SandboxDirectory();
        var opened = new List<string>();
        var vm = Vm(s, opened);

        vm.AskQuestion = @"What is C:\Windows\WinSxS?";
        vm.AskCommand.Execute(null);
        Assert.StartsWith("WinSxS (Leave to Windows):", vm.AskAnswer);
        Assert.False(vm.HasAskAction);

        vm.AskQuestion = "Are my photos backed up?";
        vm.AskCommand.Execute(null);
        Assert.Equal("No backup the app can see: Pictures. Backed up: Desktop.", vm.AskAnswer);
        vm.DoAskActionCommand.Execute(null);
        Assert.Equal(["ms-settings:backup"], opened);

        vm.AskQuestion = "which apps take the most space";
        vm.AskCommand.Execute(null);
        vm.DoAskActionCommand.Execute(null);
        Assert.Equal(AppSection.Apps, vm.Section);

        vm.AskQuestion = "how much can I free up?";
        vm.AskCommand.Execute(null);
        Assert.Contains("Smart Scan", vm.AskAnswer);                 // nothing scanned yet: says how to find out

        vm.AskQuestion = "is storage sense on";
        vm.AskCommand.Execute(null);
        Assert.Contains("Storage Sense is off", vm.AskAnswer);

        vm.AskQuestion = "tell me a joke";
        vm.AskCommand.Execute(null);
        Assert.StartsWith("I can answer questions like", vm.AskAnswer);
        Assert.False(vm.HasAskAction);
    }

    [Fact]
    public void Windows_update_questions_are_answered_from_its_own_log()
    {
        using var s = new SandboxDirectory();
        var opened = new List<string>();
        var quiet = new MainViewModel(new EmptyScanner(), null, new FakeClipboard())
        {
            UpdateHistory = () => [],
            StartProgram = (p, _) => { opened.Add(p); return true; }
        };

        quiet.AskQuestion = "Why won't Windows update?";
        quiet.AskCommand.Execute(null);
        Assert.Equal("Windows Update has not failed for lack of space in the last 30 days.", quiet.AskAnswer);
        quiet.DoAskActionCommand.Execute(null);
        Assert.Equal(["ms-settings:windowsupdate"], opened);

        // A failure Windows reported as "disk full" that never installed since: the room it needs, and Free space now.
        var full = new MainViewModel(new EmptyScanner(), null, new FakeClipboard())
        {
            UpdateHistory = () => [new DevStorage.Core.Analysis.UpdateHistoryEntry(DateTime.UtcNow.AddDays(-1),
                "2026-10 Cumulative Update (KB5060000)", 4, unchecked((int)0x80070070))]
        };
        full.AskQuestion = "windows update failed";
        full.AskCommand.Execute(null);
        Assert.Contains("because the drive was full", full.AskAnswer);
        Assert.True(full.HasAskAction);
    }

    [Fact]
    public void A_memory_question_names_what_uses_the_most_memory()
    {
        using var s = new SandboxDirectory();
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard()) { TopMemoryUsers = () => "Claude 3.2 GB, msedge 3.0 GB, Discord 900 MB" };
        vm.AskQuestion = "what is using my memory?";
        vm.AskCommand.Execute(null);
        Assert.EndsWith("Using the most memory now: Claude 3.2 GB, msedge 3.0 GB, Discord 900 MB.", vm.AskAnswer);
    }
}
