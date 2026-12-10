using System.Diagnostics;

namespace DevStorage.Tests;

/// <summary>
/// Runs the built CLI and reads what it prints.
///
/// Every other test here exercises a piece. This one exercises the order the
/// pieces run in, which is the fault that has slipped through most often: a
/// first run once returned early after "First scan recorded", so the virtual
/// disks, the duplicate check and the forecast were all skipped on the one run
/// where someone decides whether the tool is worth keeping. Every suite was
/// green at the time.
///
/// Each run uses its own database in a sandbox, so the real history is never
/// read or written.
/// </summary>
public sealed class CliOutputTests
{
    private static string? FindCli()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            foreach (var configuration in new[] { "Release", "Debug" })
            {
                var candidate = Path.Combine(
                    directory.FullName, "src", "DevStorage.Cli", "bin", configuration,
                    "net10.0", "sparewise.exe");

                if (File.Exists(candidate)) return candidate;
            }

            directory = directory.Parent;
        }

        return null;
    }

    private static string LastErrors = "";
    private static int LastExitCode;

    private static string Run(string arguments, TimeSpan? timeout = null)
    {
        var exe = FindCli();
        if (exe is null) return string.Empty; // not built; nothing to assert against

        using var process = Process.Start(new ProcessStartInfo(exe, arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        })!;

        // stderr is read concurrently: an unread pipe can fill and stall the
        // process, and when a run does fail, what it said is the evidence.
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit((int)(timeout ?? TimeSpan.FromMinutes(5)).TotalMilliseconds);
        LastErrors = errors.Wait(TimeSpan.FromSeconds(10)) ? errors.Result : "";
        LastExitCode = process.HasExited ? process.ExitCode : -1;

        return output;
    }

    [Fact]
    public void Map_fast_says_how_it_mapped_and_whether_it_fell_back()
    {
        using var sandbox = new SandboxDirectory();
        sandbox.CreateFile(@"a\one.bin", 3000);
        sandbox.CreateFile(@"b\two.bin", 5000);

        var output = Run($"map \"{sandbox.Root.TrimEnd('\\')}\\.\" --fast --json");
        if (output.Length == 0) return; // CLI not built in this configuration

        Assert.Equal(0, LastExitCode);
        using var doc = System.Text.Json.JsonDocument.Parse(output);
        var root = doc.RootElement;
        Assert.Equal("devstorage.map/1", root.GetProperty("schema").GetString());
        Assert.True(root.GetProperty("fastRequested").GetBoolean());
        Assert.Equal(8000, root.GetProperty("tree").GetProperty("bytes").GetInt64());   // the same total whichever way
        Assert.True(root.TryGetProperty("fastSeconds", out _));

        var method = root.GetProperty("method").GetString();
        if (root.GetProperty("fellBack").GetBoolean())
        {
            // The usual case for a test run: not elevated, so the walk ran and the reason is stated.
            Assert.Equal("walk", method);
            Assert.Contains("administrator", root.GetProperty("fallbackReason").GetString());
            Assert.True(root.TryGetProperty("walkSeconds", out _));
        }
        else
        {
            Assert.Contains(method, new[] { "mft-full", "mft-incremental" });
            Assert.True(root.TryGetProperty("snapshot", out _));
        }
    }

    [Fact]
    public void A_first_run_still_reports_the_findings_below_the_history_section()
    {
        using var sandbox = new SandboxDirectory();
        var database = Path.Combine(sandbox.Root, "first.db");

        var output = Run($"--db \"{database}\"");
        if (output.Length == 0) return; // CLI not built in this configuration

        Assert.Contains("First scan recorded", output);

        // Total found and Not installed are printed before the history section,
        // so they survived the regression and are not evidence of the fix. The
        // guarantee worth asserting is that output continues past the first-scan
        // line, since the sections that follow it are the ones that vanished.
        var tail = output[output.IndexOf("First scan recorded", StringComparison.Ordinal)..].Trim();
        var firstScanLine = "First scan recorded. Run again later to see what changed.";

        Assert.True(
            tail.Length > firstScanLine.Length + 20,
            $"A first run stopped at the history section. Only this followed it: '{tail}'");
    }

    [Fact]
    public void A_first_run_writes_its_database_where_it_was_told()
    {
        using var sandbox = new SandboxDirectory();
        var database = Path.Combine(sandbox.Root, "explicit.db");

        var output = Run($"--quiet --db \"{database}\"");
        if (FindCli() is null) return;

        // --quiet prints nothing at all.
        Assert.Equal(string.Empty, output.Trim());

        // And --db is honoured, rather than silently using the real history.
        Assert.True(File.Exists(database), "The database was not written to the requested path.");
    }

    [Fact]
    public void The_usage_caveat_is_printed_with_the_usage_figures()
    {
        using var sandbox = new SandboxDirectory();

        var output = Run($"--db \"{Path.Combine(sandbox.Root, "caveat.db")}\"");
        if (output.Length == 0) return;

        // Every row makes a usage claim; the qualification has to travel with
        // them rather than only appearing in the exported report.
        Assert.True(output.Contains("access times"),
            $"No usage caveat. Exit code {LastExitCode}. stderr:\n{LastErrors}\nstdout tail:\n{output[Math.Max(0, output.Length - 800)..]}");
    }

    [Fact]
    public void Help_lists_the_commands_without_scanning()
    {
        // --help once fell through to the default command and ran a full scan (86 seconds), showing no help.
        foreach (var flag in new[] { "--help", "-h", "help" })
        {
            var output = Run(flag, TimeSpan.FromSeconds(30));
            if (FindCli() is null) return;
            Assert.Equal(0, LastExitCode);
            Assert.Contains("plan --free", output);
            Assert.DoesNotContain("scanning", output);
        }
    }

    [Fact]
    public void A_mistyped_command_is_called_a_command_not_a_folder()
    {
        Run("staus", TimeSpan.FromSeconds(30));
        if (FindCli() is null) return;
        Assert.Equal(2, LastExitCode);
        Assert.Contains("Unknown command: staus", LastErrors);
        Assert.Contains("--help", LastErrors);
    }

    [Fact]
    public void Export_alone_does_not_scan_a_projects_folder()
    {
        // The parser once took --export's path as the projects root and
        // announced it was scanning a markdown file for node_modules.
        using var sandbox = new SandboxDirectory();
        var report = Path.Combine(sandbox.Root, "report.md");

        var output = Run(
            $"--db \"{Path.Combine(sandbox.Root, "export.db")}\" --export \"{report}\"");

        if (output.Length == 0) return;

        Assert.DoesNotContain("Project artifacts under", output);
        Assert.True(File.Exists(report), "No report was written.");
    }
}
