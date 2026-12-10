using System.Diagnostics;
using System.Text.Json;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Engine;

namespace DevStorage.Tests;

/// <summary>
/// A command that says it changes nothing must change nothing. The CLI used to recycle expired held items and
/// drop old plans before every command, including <c>held</c> (MCP <c>list_held</c>, marked read-only) and the
/// reports. Runs the built CLI with its data folder pointed into a sandbox, so the real undo window is never read.
/// </summary>
public sealed class CliHousekeepingTests
{
    private static string? FindCli()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            foreach (var configuration in new[] { "Release", "Debug" })
            {
                var candidate = Path.Combine(directory.FullName, "src", "DevStorage.Cli", "bin", configuration, "net10.0", "sparewise.exe");
                if (File.Exists(candidate)) return candidate;
            }
            directory = directory.Parent;
        }
        return null;
    }

    private static string? Run(string dataFolder, params string[] arguments)
    {
        var exe = FindCli();
        if (exe is null) return null;   // not built; nothing to assert against
        var start = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in arguments) start.ArgumentList.Add(a);
        start.Environment["DEVSTORAGE_DATA_DIR"] = dataFolder;
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(60_000);
        errors.Wait(TimeSpan.FromSeconds(10));
        return output;
    }

    /// <summary>An item held in the sandbox's own undo window that expired yesterday.</summary>
    private static (string DataFolder, HeldItem Item, string Cache) ExpiredHold(SandboxDirectory sandbox)
    {
        var data = sandbox.CreateDirectory("data");
        var cache = sandbox.CreateDirectory("npm-cache");
        sandbox.CreateFile(Path.Combine("npm-cache", "a.bin"), 1000);
        var undo = new UndoWindow(Path.Combine(data, "undo"));
        var held = undo.Hold(cache, "npm cache", 1000, TimeSpan.FromDays(1), nowUtc: DateTime.UtcNow.AddDays(-2));
        Assert.True(held.Held, held.Error);
        return (data, held.Item!, cache);
    }

    [Fact]
    public void Listing_what_is_held_moves_nothing_even_when_an_item_has_expired()
    {
        using var sandbox = new SandboxDirectory();
        var (data, item, _) = ExpiredHold(sandbox);

        var output = Run(data, "held", "--json");
        if (output is null) return;

        Assert.True(Directory.Exists(item.HeldPath), "`held` moved an expired item; a read-only command changed the disk.");
        Assert.True(File.Exists(Path.Combine(item.HeldPath, "a.bin")));
        using var doc = JsonDocument.Parse(output);
        Assert.Contains(doc.RootElement.GetProperty("items").EnumerateArray(), i => i.GetProperty("id").GetString() == item.Id);
        Assert.Single(new UndoWindow(Path.Combine(data, "undo")).List());
    }

    [Fact]
    public void A_report_moves_nothing_either()
    {
        using var sandbox = new SandboxDirectory();
        var (data, item, _) = ExpiredHold(sandbox);

        var output = Run(data, "status", "--json");
        if (output is null) return;

        Assert.True(Directory.Exists(item.HeldPath), "`status` moved an expired item; a read-only command changed the disk.");
        Assert.Single(new UndoWindow(Path.Combine(data, "undo")).List());
    }

    [Fact]
    public void Housekeeping_itself_recycles_expired_holds_and_drops_old_plans()
    {
        using var sandbox = new SandboxDirectory();
        var cache = sandbox.CreateDirectory("npm-cache");
        sandbox.CreateFile(Path.Combine("npm-cache", "a.bin"), 1000);
        var bin = new FakeBin();
        var undo = new UndoWindow(Path.Combine(sandbox.Root, "undo"), bin);
        var now = DateTime.UtcNow;
        undo.Hold(cache, "npm cache", 1000, TimeSpan.FromDays(1), nowUtc: now.AddDays(-2));
        var plans = new PlanStore(Path.Combine(sandbox.Root, "plans"));
        var old = new Plan { Id = Guid.NewGuid().ToString("N"), CreatedUtc = now.AddDays(-3), ExpiresUtc = now.AddDays(-2), TargetBytes = 0, Steps = [] };
        plans.Save(old);
        Assert.NotNull(plans.Load(old.Id));

        var recycled = Housekeeping.Run(undo, plans, now);

        Assert.Equal(1, recycled);
        Assert.Single(bin.Taken);
        Assert.Empty(undo.List());
        Assert.Null(plans.Load(old.Id));
    }

    private sealed class FakeBin : IRecycler
    {
        public List<string> Taken { get; } = [];
        public bool TryRecycle(string path) { Taken.Add(path); Directory.Delete(path, recursive: true); return true; }
    }
}
