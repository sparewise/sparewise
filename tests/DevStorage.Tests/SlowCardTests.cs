using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Analysis;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>"Why this PC may feel slow" on Home, from fixed inputs.</summary>
public sealed class SlowCardTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private static MainViewModel Vm(SlowInputs inputs) =>
        new(new EmptyScanner(), null, new FakeClipboard()) { ReadSlowInputs = () => Task.FromResult(inputs) };

    [Fact]
    public async Task A_restart_waiting_for_updates_is_shown_instead_of_days_up()
    {
        var vm = Vm(new SlowInputs(null, MemoryPressure.Plenty, TimeSpan.FromDays(12), [], RestartPending: true));
        await vm.LoadSlowAsync();
        Assert.True(vm.HasSlow);
        Assert.StartsWith("Windows is waiting for a restart", vm.SlowText);
        Assert.DoesNotContain("12 days", vm.SlowText);
    }

    [Fact]
    public async Task Many_startup_programs_and_long_uptime_are_each_a_line()
    {
        var vm = Vm(new SlowInputs(null, MemoryPressure.Plenty, TimeSpan.FromDays(9), Enumerable.Range(0, 10).Select(i => $"A{i}").ToList()));
        await vm.LoadSlowAsync();
        Assert.Equal(
            "This PC has not restarted in 9 days. Restart (not Shut down): shutting down does not fully restart Windows.\n"
            + "10 programs start with Windows. Turn off the ones you do not need with the button below.",
            vm.SlowText);
    }

    [Fact]
    public async Task A_healthy_pc_shows_no_card()
    {
        var vm = Vm(new SlowInputs(null, MemoryPressure.Plenty, TimeSpan.FromDays(1), []));
        await vm.LoadSlowAsync();
        Assert.False(vm.HasSlow);
    }
}
