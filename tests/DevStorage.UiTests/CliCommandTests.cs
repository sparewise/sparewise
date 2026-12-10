using System.Diagnostics;
using System.Text.Json;

namespace DevStorage.UiTests;

/// <summary>
/// plan → apply → held → undo through the real CLI executable.
///
/// Everything happens in a sandbox: the tool's data folder and %LocalAppData%
/// (where the npm cache location resolves) are redirected into it, the plan is
/// restricted to that one location, and every planned path is checked to be
/// inside the sandbox before apply is ever run. If redirection failed and a
/// real path appeared, the test fails without applying.
/// </summary>
public sealed class CliCommandTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ds-cli-" + Guid.NewGuid().ToString("N"));
    private readonly string _data;
    private readonly string _local;
    private readonly string _cache;

    public CliCommandTests()
    {
        _data = Path.Combine(_root, "data");
        _local = Path.Combine(_root, "local");
        _cache = Path.Combine(_local, "npm-cache");

        Directory.CreateDirectory(Path.Combine(_cache, "_cacache", "content-v2"));
        File.WriteAllBytes(Path.Combine(_cache, "_cacache", "content-v2", "blob.bin"), new byte[64 * 1024]);
        Directory.CreateDirectory(_data);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private static string Cli()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var exe = Path.Combine(dir.FullName, "src", "DevStorage.Cli", "bin", "Release", "net10.0", "sparewise.exe");
            if (File.Exists(exe)) return exe;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("Build the CLI in Release first.");
    }

    private (int Exit, string Out) Run(params string[] args)
    {
        var start = new ProcessStartInfo(Cli())
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true     // not a console: apply is unattended and policy-bound
        };
        foreach (var a in args) start.ArgumentList.Add(a);
        start.Environment["DEVSTORAGE_DATA_DIR"] = _data;
        start.Environment["LOCALAPPDATA"] = _local;

        using var p = Process.Start(start)!;
        p.StandardInput.Close();
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit(120_000);
        return (p.ExitCode, output);
    }

    private string PlanInsideSandbox()
    {
        var (exit, output) = Run("plan", "--free", "1KB", "--only", "npm-cache", "--json");
        Assert.Equal(0, exit);

        var plan = JsonDocument.Parse(output).RootElement;
        var steps = plan.GetProperty("steps").EnumerateArray().ToList();

        Assert.NotEmpty(steps);
        foreach (var step in steps)
        {
            // The safety line: never apply a plan that reaches outside the sandbox.
            var path = step.GetProperty("path").GetString()!;
            Assert.StartsWith(_root, path, StringComparison.OrdinalIgnoreCase);
        }

        Assert.False(plan.GetProperty("modifiesDisk").GetBoolean());
        return plan.GetProperty("planId").GetString()!;
    }

    [Fact]
    public void Without_a_policy_an_unattended_apply_is_refused_and_nothing_moves()
    {
        var planId = PlanInsideSandbox();

        var (exit, output) = Run("apply", planId, "--json");
        var result = JsonDocument.Parse(output).RootElement;

        Assert.Equal(3, exit);
        Assert.False(result.GetProperty("applied").GetBoolean());
        Assert.True(Directory.Exists(_cache));
    }

    [Fact]
    public void With_a_policy_apply_holds_the_cache_and_undo_restores_it()
    {
        File.WriteAllText(Path.Combine(_data, "policy.json"), """{"allowUnattendedReversible": true}""");
        var planId = PlanInsideSandbox();

        var (applyExit, applyOut) = Run("apply", planId, "--json");
        var applied = JsonDocument.Parse(applyOut).RootElement;

        Assert.Equal(0, applyExit);
        Assert.True(applied.GetProperty("applied").GetBoolean());
        Assert.False(Directory.Exists(_cache));

        var (_, heldOut) = Run("held", "--json");
        var held = JsonDocument.Parse(heldOut).RootElement;
        Assert.Equal(1, held.GetProperty("items").GetArrayLength());

        var runId = applied.GetProperty("runId").GetString()!;
        var (undoExit, _) = Run("undo", runId, "--json");

        Assert.Equal(0, undoExit);
        Assert.True(File.Exists(Path.Combine(_cache, "_cacache", "content-v2", "blob.bin")));
    }

    [Fact]
    public void A_saved_plan_edited_to_point_at_another_folder_is_refused_and_that_folder_stays()
    {
        // A plan is a file. One edited so that "npm cache" points at someone's work must not pass.
        File.WriteAllText(Path.Combine(_data, "policy.json"), """{"allowUnattendedReversible": true}""");
        var work = Path.Combine(_local, "Work", "thesis");
        Directory.CreateDirectory(work);
        File.WriteAllText(Path.Combine(work, "chapter1.docx"), "my work");
        var planId = PlanInsideSandbox();
        var planFile = Directory.GetFiles(_data, planId + ".json", SearchOption.AllDirectories).Single();
        File.WriteAllText(planFile, File.ReadAllText(planFile).Replace(
            JsonEncodedText.Encode(_cache).ToString(), JsonEncodedText.Encode(work).ToString()));

        var (_, output) = Run("apply", planId, "--json");
        var step = JsonDocument.Parse(output).RootElement.GetProperty("steps")[0];

        Assert.NotEqual("Done", step.GetProperty("status").GetString());
        Assert.Contains("is not where", step.GetProperty("detail").GetString());
        Assert.True(File.Exists(Path.Combine(work, "chapter1.docx")));
    }

    [Fact]
    public void A_bad_plan_id_is_an_error_not_a_crash()
    {
        var (exit, _) = Run("apply", "..\\..\\etc", "--json");
        Assert.Equal(2, exit);
    }

    [Fact]
    public void Release_refuses_to_run_without_a_person_at_the_console()
    {
        File.WriteAllText(Path.Combine(_data, "policy.json"), """{"allowUnattendedReversible": true}""");
        var planId = PlanInsideSandbox();
        Run("apply", planId, "--json");

        var (_, heldOut) = Run("held", "--json");
        var heldId = JsonDocument.Parse(heldOut).RootElement.GetProperty("items")[0].GetProperty("id").GetString()!;

        var (exit, _) = Run("release", heldId);

        Assert.Equal(3, exit);
        var (_, after) = Run("held", "--json");
        Assert.Equal(1, JsonDocument.Parse(after).RootElement.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public void Compression_runs_end_to_end_through_the_cli_and_undo_reverses_it()
    {
        // A cold, compressible "JetBrains cache" inside the sandbox.
        var jetbrains = Path.Combine(_local, "JetBrains");
        Directory.CreateDirectory(jetbrains);
        var file = Path.Combine(jetbrains, "index.dat");
        File.WriteAllText(file, string.Concat(Enumerable.Repeat("symbol_table_entry name=value kind=method\n", 40_000)));
        var longAgo = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastAccessTimeUtc(file, longAgo);
        File.SetLastWriteTimeUtc(file, longAgo);
        File.WriteAllText(Path.Combine(_data, "policy.json"), """{"allowUnattendedReversible": true}""");

        var (planExit, planOut) = Run("plan", "--compress", "--only", "jetbrains-cache", "--json");
        Assert.Equal(0, planExit);
        var plan = JsonDocument.Parse(planOut).RootElement;
        var steps = plan.GetProperty("steps").EnumerateArray().ToList();
        Assert.Single(steps);
        Assert.StartsWith(_root, steps[0].GetProperty("path").GetString()!, StringComparison.OrdinalIgnoreCase);

        var before = OnDisk(file);
        var (applyExit, applyOut) = Run("apply", plan.GetProperty("planId").GetString()!, "--json");
        Assert.Equal(0, applyExit);
        Assert.True(OnDisk(file) < before / 2, $"Not compressed: {before} -> {OnDisk(file)}");
        Assert.Equal(longAgo, File.GetLastAccessTimeUtc(file));

        var runId = JsonDocument.Parse(applyOut).RootElement.GetProperty("runId").GetString()!;
        var (undoExit, _) = Run("undo", runId, "--json");
        Assert.Equal(0, undoExit);
        Assert.Equal(before, OnDisk(file));
    }

    private static long OnDisk(string path)
    {
        var low = GetCompressedFileSizeW(path, out var high);
        return ((long)high << 32) | low;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern uint GetCompressedFileSizeW(string fileName, out uint fileSizeHigh);
}
