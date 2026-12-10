using DevStorage.Core.Cleanup;
using Xunit;

namespace DevStorage.Tests;

public sealed class RunningAppsTests
{
    [Fact]
    public void Names_each_running_owner_once()
    {
        var original = RunningApps.IsRunning;
        try
        {
            RunningApps.IsRunning = name => name is "Code" or "msedge";
            var apps = RunningApps.Using(["vscode-cache", "vscode-cached-data", "edge-cache", "cursor-cache", "npm-cache"]);
            Assert.Equal(["VS Code", "Microsoft Edge"], apps);
        }
        finally { RunningApps.IsRunning = original; }
    }

    [Fact]
    public void Asking_Windows_works() => _ = RunningApps.Using(["vscode-cache"]);

    [Fact]
    public void A_build_tool_holding_its_lock_file_is_named_without_guessing_from_process_names()
    {
        var originalRunning = RunningApps.IsRunning;
        var originalHolding = RunningApps.HoldingFiles;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var lockFile = Path.Combine(home, ".gradle", "caches", "journal-1", "journal-1.lock");
        try
        {
            RunningApps.IsRunning = _ => false;
            IReadOnlyList<string>? asked = null;
            RunningApps.HoldingFiles = files => { asked = files.ToList(); return ["Java(TM) Platform SE binary"]; };
            var apps = RunningApps.Using(["gradle-cache", "npm-cache"]);
            if (File.Exists(lockFile))
            {
                Assert.Equal(["Gradle"], apps);
                Assert.Contains(lockFile, asked!);
            }
            else Assert.Empty(apps);   // no lock file on this PC: nothing to ask Windows
        }
        finally { RunningApps.IsRunning = originalRunning; RunningApps.HoldingFiles = originalHolding; }
    }
}
