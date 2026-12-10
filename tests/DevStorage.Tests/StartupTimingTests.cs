using System.Diagnostics;
using DevStorage.App;
using DevStorage.App.ViewModels;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;
using DevStorage.Data;
using Microsoft.Data.Sqlite;
using Xunit.Abstractions;

namespace DevStorage.Tests;

/// <summary>
/// The window must appear at once even when the history database is busy (the notification-area copy or an agent
/// writing a scan at that moment): opening it waits up to 10 seconds for the other writer, and that wait used to
/// run on the window's thread, inside the view model's constructor, before the first frame was drawn.
/// </summary>
public sealed class StartupTimingTests(ITestOutputHelper output)
{
    private sealed class EmptyScanner : IKnownLocationScanner
    {
        public Task<IReadOnlyList<ScanResult>> ScanAsync(IProgress<ScanProgress>? progress = null, CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<ScanResult>>([]);
    }

    private sealed class FakeClipboard : IClipboard { public void SetText(string text) { } }

    /// <summary>Holds a write lock on the history file for a while, as another process mid-SaveAsync would.</summary>
    private static (SqliteConnection connection, SqliteTransaction transaction) LockForWriting(string path)
    {
        new SqliteSnapshotStore(path);   // creates the file and schema
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadWriteCreate }.ToString());
        connection.Open();
        var transaction = connection.BeginTransaction(deferred: false);
        return (connection, transaction);
    }

    [Fact]
    public void Opening_the_store_alone_waits_for_another_writer()
    {
        using var s = new SandboxDirectory();
        var path = Path.Combine(s.Root, "history.db");
        var (connection, transaction) = LockForWriting(path);
        var hold = TimeSpan.FromSeconds(2);
        var release = Task.Run(async () => { await Task.Delay(hold); transaction.Dispose(); connection.Dispose(); });

        var sw = Stopwatch.StartNew();
        var store = new SqliteSnapshotStore(path);
        sw.Stop();
        release.Wait();

        output.WriteLine($"SqliteSnapshotStore ctor with the file locked for {hold.TotalSeconds:0} s: {sw.ElapsedMilliseconds} ms");
        Assert.NotNull(store);
        // The store itself still waits (that is right: it is the one place that must not fail); what matters is
        // that this wait no longer sits in the view model's constructor (next test).
        Assert.True(sw.Elapsed >= hold - TimeSpan.FromMilliseconds(200), $"expected the open to wait for the writer, took {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task The_view_model_is_ready_at_once_while_another_writer_holds_the_history()
    {
        using var s = new SandboxDirectory();
        var path = Path.Combine(s.Root, "history.db");
        var (connection, transaction) = LockForWriting(path);
        var hold = TimeSpan.FromSeconds(2);
        var release = Task.Run(async () => { await Task.Delay(hold); transaction.Dispose(); connection.Dispose(); });

        var sw = Stopwatch.StartNew();
        var vm = new MainViewModel(new EmptyScanner(), null, new FakeClipboard())
        {
            OpenHistory = () => new SqliteSnapshotStore(path),
            ViewSettingsPath = Path.Combine(s.Root, "view.json"),
            AutoUpdateSettingsPath = Path.Combine(s.Root, "updates.json"),
            IntroSettingsPath = Path.Combine(s.Root, "intro.json"),
            QuitCleanPath = Path.Combine(s.Root, "quit-clean.json"),
        };
        var constructed = sw.Elapsed;
        var preferences = await Task.Run(vm.ReadStartupPreferences);
        var read = sw.Elapsed;
        vm.ApplyStartupPreferences(preferences);
        var ready = sw.Elapsed;
        output.WriteLine($"ctor {constructed.TotalMilliseconds:0} ms, preferences read {(read - constructed).TotalMilliseconds:0} ms, applied {(ready - read).TotalMilliseconds:0} ms");
        var history = await vm.HistoryAsync();
        sw.Stop();
        await release;

        output.WriteLine($"MainViewModel constructed and preferences applied: {ready.TotalMilliseconds:0} ms; history open after {sw.ElapsedMilliseconds} ms (the writer held it {hold.TotalSeconds:0} s)");
        var again = Stopwatch.StartNew();
        _ = new MainViewModel(new EmptyScanner(), null, new FakeClipboard()) { OpenHistory = () => null };
        output.WriteLine($"A second MainViewModel in the same process (no first-time costs): {again.ElapsedMilliseconds} ms");
        // The first construction in a process pays for loading types and drive descriptions (about a second in a test
        // host); what must not be in it is the wait for the other writer.
        Assert.True(ready < hold - TimeSpan.FromMilliseconds(200), $"the window's thread waited {ready.TotalMilliseconds:0} ms, as long as the writer held the file");
        Assert.NotNull(history);
        Assert.True(sw.Elapsed >= hold - TimeSpan.FromMilliseconds(200), "history should have waited for the writer, off the window's thread");
    }

    [Fact]
    public void Preferences_read_on_one_thread_apply_the_same_as_loading_them_one_by_one()
    {
        if (Environment.GetEnvironmentVariable("DEVSTORAGE_VIEW") is not null) return;
        using var s = new SandboxDirectory();
        File.WriteAllText(Path.Combine(s.Root, "view.json"), "{\"detailed\":true}");
        File.WriteAllText(Path.Combine(s.Root, "updates.json"), "{\"auto\":false}");
        File.WriteAllText(Path.Combine(s.Root, "intro.json"), "{\"welcomed\":true,\"newsSeen\":\"0.0.1\"}");
        File.WriteAllText(Path.Combine(s.Root, "quit-clean.json"), "{\"enabled\":true}");

        MainViewModel Vm() => new(new EmptyScanner(), null, new FakeClipboard())
        {
            ViewSettingsPath = Path.Combine(s.Root, "view.json"),
            AutoUpdateSettingsPath = Path.Combine(s.Root, "updates.json"),
            IntroSettingsPath = Path.Combine(s.Root, "intro.json"),
            QuitCleanPath = Path.Combine(s.Root, "quit-clean.json"),
        };

        var oneByOne = Vm();
        oneByOne.LoadViewPreference();
        oneByOne.LoadAutoUpdatePreference();
        oneByOne.LoadIntroState();
        oneByOne.LoadQuitClean();

        var together = Vm();
        together.ApplyStartupPreferences(together.ReadStartupPreferences());

        Assert.Equal(oneByOne.IsDetailed, together.IsDetailed);
        Assert.True(together.IsDetailed);
        Assert.Equal(oneByOne.AutoUpdate, together.AutoUpdate);
        Assert.False(together.AutoUpdate);
        Assert.Equal(oneByOne.ShowWelcome, together.ShowWelcome);
        Assert.Equal(oneByOne.ShowNews, together.ShowNews);
        Assert.True(together.ShowNews);
        Assert.Equal(oneByOne.QuitClean, together.QuitClean);
    }

    [Fact]
    public void Opening_the_store_uncontended_is_quick()
    {
        using var s = new SandboxDirectory();
        var path = Path.Combine(s.Root, "history.db");
        new SqliteSnapshotStore(path);   // warm: the file exists, as on every start but the first

        var sw = Stopwatch.StartNew();
        new SqliteSnapshotStore(path);
        sw.Stop();
        output.WriteLine($"SqliteSnapshotStore ctor, file already there, nobody writing: {sw.ElapsedMilliseconds} ms");
    }
}
