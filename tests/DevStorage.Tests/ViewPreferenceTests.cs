using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class ViewPreferenceTests
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    private static MainViewModel Vm(string path) =>
        new(new EmptyScanner(), null, new FakeClipboard()) { ViewSettingsPath = path };

    [Fact]
    public void The_simple_view_is_the_default_and_the_choice_is_remembered()
    {
        if (Environment.GetEnvironmentVariable("DEVSTORAGE_VIEW") is not null) return;

        using var s = new SandboxDirectory();
        var path = Path.Combine(s.Root, "view.json");

        var first = Vm(path);
        first.LoadViewPreference();
        Assert.False(first.IsDetailed);

        first.IsDetailed = true;

        var second = Vm(path);
        second.LoadViewPreference();
        Assert.True(second.IsDetailed);
    }

    [Fact]
    public void A_damaged_preference_file_falls_back_to_the_simple_view()
    {
        if (Environment.GetEnvironmentVariable("DEVSTORAGE_VIEW") is not null) return;

        using var s = new SandboxDirectory();
        var path = Path.Combine(s.Root, "view.json");
        File.WriteAllText(path, "{ broken");

        var vm = Vm(path);
        vm.LoadViewPreference();

        Assert.False(vm.IsDetailed);
    }
}
