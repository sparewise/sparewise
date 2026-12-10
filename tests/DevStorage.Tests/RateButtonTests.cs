using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class RateButtonTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private static MainViewModel Make(bool store, string marker) =>
        new(new EmptyScanner(), null, new FakeClipboard()) { IsStoreCopy = () => store, RatedMarkerPath = marker };

    private static string NewMarker() => Path.Combine(Path.GetTempPath(), "rate-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void The_Store_copy_still_shows_Updates_and_Report_a_problem()
    {
        // Store users once had neither button: Updates was hidden because the Store updates the app, and
        // Report a problem was tied to the same switch by mistake.
        var vm = Make(store: true, NewMarker());
        Assert.True(vm.CanCheckForUpdates);
        Assert.True(vm.CanReportProblem);
    }

    [Fact]
    public void Store_copy_offers_rating_only_with_a_result()
    {
        var vm = Make(store: true, NewMarker());
        Assert.False(vm.HasRateButton);
        vm.GetType().GetProperty("ResultMessage")!.SetValue(vm, "Freed 2.1 GB.");
        Assert.True(vm.HasRateButton);
    }

    [Fact]
    public void Direct_download_never_offers_rating()
    {
        var vm = Make(store: false, NewMarker());
        vm.GetType().GetProperty("ResultMessage")!.SetValue(vm, "Freed 2.1 GB.");
        Assert.False(vm.HasRateButton);
    }

    [Fact]
    public void Not_offered_again_once_used()
    {
        var marker = NewMarker();
        File.WriteAllText(marker, "x");
        try
        {
            var vm = Make(store: true, marker);
            vm.GetType().GetProperty("ResultMessage")!.SetValue(vm, "Freed 2.1 GB.");
            Assert.False(vm.HasRateButton);
        }
        finally { File.Delete(marker); }
    }
}

public sealed class AutoUpdatePreferenceTests
{
    [Fact]
    public void Automatic_updates_are_on_by_default_and_the_choice_is_remembered()
    {
        var file = Path.Combine(Path.GetTempPath(), "upd-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var first = new DevStorage.App.ViewModels.MainViewModel(new EmptyScanner(), null, new FakeClipboard()) { AutoUpdateSettingsPath = file };
            first.LoadAutoUpdatePreference();
            Assert.True(first.AutoUpdate);
            first.AutoUpdate = false;

            var again = new DevStorage.App.ViewModels.MainViewModel(new EmptyScanner(), null, new FakeClipboard()) { AutoUpdateSettingsPath = file };
            again.LoadAutoUpdatePreference();
            Assert.False(again.AutoUpdate);
        }
        finally { File.Delete(file); }
    }

    private static DevStorage.App.ViewModels.MainViewModel Load(string file)
    {
        var vm = new DevStorage.App.ViewModels.MainViewModel(new EmptyScanner(), null, new FakeClipboard()) { AutoUpdateSettingsPath = file };
        vm.LoadAutoUpdatePreference();
        return vm;
    }

    [Fact]
    public void A_pause_lasts_7_days_says_so_and_then_updates_come_back_by_themselves()
    {
        var file = Path.Combine(Path.GetTempPath(), "upd-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var vm = Load(file);
            vm.UpdateModeIndex = 1;
            Assert.False(vm.AutoUpdate);
            Assert.NotNull(vm.PausedUntilUtc);
            Assert.InRange(vm.PausedUntilUtc!.Value - DateTime.UtcNow, TimeSpan.FromDays(6.99), TimeSpan.FromDays(7.01));
            Assert.Contains("turn back on", vm.UpdateModeNote);

            var restarted = Load(file);                       // the pause survives a restart
            Assert.Equal(1, restarted.UpdateModeIndex);
            restarted.ResumeIfPauseOver(DateTime.UtcNow.AddDays(6));
            Assert.False(restarted.AutoUpdate);
            restarted.ResumeIfPauseOver(DateTime.UtcNow.AddDays(7.1));
            Assert.True(restarted.AutoUpdate);
            Assert.Equal(0, restarted.UpdateModeIndex);
            Assert.True(Load(file).AutoUpdate);               // and on stays on
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Off_until_turned_on_never_comes_back_by_itself()
    {
        var file = Path.Combine(Path.GetTempPath(), "upd-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var vm = Load(file);
            vm.UpdateModeIndex = 1;                           // a pause, then changed to off: no pause is left behind
            vm.UpdateModeIndex = 2;
            Assert.Null(vm.PausedUntilUtc);
            var restarted = Load(file);
            Assert.Equal(2, restarted.UpdateModeIndex);
            restarted.ResumeIfPauseOver(DateTime.UtcNow.AddYears(1));
            Assert.False(restarted.AutoUpdate);
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData(null, true, false)]                                                                  // no file: on
    [InlineData("""{"auto":true,"lastCheckUtc":null}""", true, false)]
    [InlineData("""{"auto":false,"lastCheckUtc":null}""", false, false)]                             // off for good
    [InlineData("""{"auto":false,"lastCheckUtc":null,"pausedUntilUtc":"2026-10-19T00:00:00Z"}""", false, true)]
    [InlineData("""{"auto":true,"pausedUntilUtc":"2026-10-19T00:00:00Z"}""", true, false)]          // a pause only counts while off
    [InlineData("not json", false, false)]                                                           // unreadable: off until the person chooses again
    public void The_shared_daily_check_reads_the_saved_choice(string? json, bool auto, bool paused)
    {
        var file = Path.Combine(Path.GetTempPath(), "upd-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            if (json is not null) File.WriteAllText(file, json);
            var choice = DevStorage.App.ViewModels.MainViewModel.ReadUpdateChoice(file);
            Assert.Equal(auto, choice.Auto);
            Assert.Equal(paused, choice.PausedUntilUtc is not null);
        }
        finally { File.Delete(file); }
    }


    [Fact]
    public void An_earlier_off_choice_stays_off_after_upgrading() // files from before the pause existed have no pausedUntilUtc
    {
        var file = Path.Combine(Path.GetTempPath(), "upd-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(file, """{"auto":false,"lastCheckUtc":null}""");
            var vm = Load(file);
            Assert.Equal(2, vm.UpdateModeIndex);
            vm.ResumeIfPauseOver(DateTime.UtcNow.AddYears(1));
            Assert.False(vm.AutoUpdate);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void A_torn_settings_file_turns_automatic_updates_off_until_the_choice_is_made_again()
    {
        // Review finding: an unreadable updates.json (a crash mid-write, two copies writing at once) read as "on",
        // turning back on a setting the person had turned off. Unreadable now means off, and the file is left as
        // evidence until the person sets the switch, which writes it afresh.
        var file = Path.Combine(Path.GetTempPath(), "upd-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(file, """{"auto":fa""");
            var vm = new DevStorage.App.ViewModels.MainViewModel(new EmptyScanner(), null, new FakeClipboard()) { AutoUpdateSettingsPath = file };
            vm.LoadAutoUpdatePreference();

            Assert.False(vm.AutoUpdate);
            Assert.Equal("""{"auto":fa""", File.ReadAllText(file));   // not silently rewritten into a choice

            vm.AutoUpdate = true;                                     // the person chooses again
            var again = new DevStorage.App.ViewModels.MainViewModel(new EmptyScanner(), null, new FakeClipboard()) { AutoUpdateSettingsPath = file };
            again.LoadAutoUpdatePreference();
            Assert.True(again.AutoUpdate);
            Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(file)!, Path.GetFileName(file) + ".*.tmp"));   // written whole, nothing left over
        }
        finally { File.Delete(file); }
    }

    private sealed class EmptyScanner : DevStorage.Core.Scanning.IKnownLocationScanner
    {
        public Task<IReadOnlyList<DevStorage.Core.Models.ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<DevStorage.Core.Models.ScanResult>>([]);
    }

    private sealed class FakeClipboard : DevStorage.App.IClipboard { public void SetText(string text) { } }
}

public sealed class IntroCardTests
{
    private static DevStorage.App.ViewModels.MainViewModel Make(string file) =>
        new(new Scanner(), null, new Clip()) { IntroSettingsPath = file };

    [Fact]
    public async Task The_welcome_closes_for_good_after_the_first_scan()
    {
        var file = Path.Combine(Path.GetTempPath(), "intro-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var vm = Make(file);
            vm.LoadIntroState();
            Assert.True(vm.ShowWelcome);
            await vm.ScanCommand.ExecuteAsync(null);
            Assert.False(vm.ShowWelcome);

            var again = Make(file);
            again.LoadIntroState();
            Assert.False(again.ShowWelcome);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void New_person_sees_the_welcome_then_news_only_after_a_later_update()
    {
        var file = Path.Combine(Path.GetTempPath(), "intro-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var first = Make(file);
            first.LoadIntroState();
            Assert.True(first.ShowWelcome);
            Assert.False(first.ShowNews);
            first.CloseWelcomeCommand.Execute(null);

            var again = Make(file);
            again.LoadIntroState();
            Assert.False(again.ShowWelcome);
            Assert.False(again.ShowNews);

            // An earlier version's news was seen: this version's news shows once.
            File.WriteAllText(file, "{\"welcomed\":true,\"newsSeen\":\"0.0.1\"}");
            var updated = Make(file);
            updated.LoadIntroState();
            Assert.True(updated.ShowNews);
            updated.CloseNewsCommand.Execute(null);
            var after = Make(file);
            after.LoadIntroState();
            Assert.False(after.ShowNews);
        }
        finally { File.Delete(file); }
    }

    private sealed class Scanner : DevStorage.Core.Scanning.IKnownLocationScanner
    {
        public Task<IReadOnlyList<DevStorage.Core.Models.ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<DevStorage.Core.Models.ScanResult>>([]);
    }

    private sealed class Clip : DevStorage.App.IClipboard { public void SetText(string text) { } }
}
