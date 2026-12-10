using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;

namespace DevStorage.Core.Analysis;

/// <summary>One WSL distribution and its virtual disk.</summary>
public sealed record WslDistro(string Name, string VhdxPath, long Bytes, bool Sparse);

/// <summary>
/// WSL disks grow and never give space back, the oldest complaint about WSL. Since WSL 2.0 a
/// distribution's disk can be made sparse ("wsl --manage NAME --set-sparse true"): from then on
/// it returns space to Windows by itself as files are deleted inside, with no administrator and
/// no compaction. That needs WSL shut down first, which closes open Linux windows, so it is only
/// done after the person agrees. Distributions are read from WSL's own list in the registry.
/// </summary>
public static partial class WslDisks
{
    /// <summary>Runs wsl.exe with the given arguments; returns the exit code, or null if it could not start. Replaceable for tests.</summary>
    public delegate Task<int?> Runner(IReadOnlyList<string> arguments, CancellationToken ct);

    public static readonly Runner DefaultRunner = RunWslAsync;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]*$")]
    private static partial Regex SafeName();

    public static bool IsSafeName(string name) => name.Length <= 64 && SafeName().IsMatch(name);

    public static IReadOnlyList<WslDistro> List()
    {
        if (!OperatingSystem.IsWindows()) return [];
        var found = new List<WslDistro>();
        try
        {
            foreach (var (name, basePath, vhd) in ReadRegistry())
            {
                // Docker Desktop runs its own distributions and manages their disks itself.
                if (name.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase)) continue;
                var path = Path.Combine(basePath.StartsWith(@"\\?\", StringComparison.Ordinal) ? basePath[4..] : basePath, vhd);
                var info = new FileInfo(path);
                if (!info.Exists) continue;
                found.Add(new WslDistro(name, path, info.Length, (info.Attributes & FileAttributes.SparseFile) != 0));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return found.OrderByDescending(d => d.Bytes).ToList();
    }

    [SupportedOSPlatform("windows")]
    private static IEnumerable<(string Name, string BasePath, string Vhd)> ReadRegistry()
    {
        using var lxss = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Lxss");
        if (lxss is null) yield break;
        foreach (var id in lxss.GetSubKeyNames())
        {
            using var key = lxss.OpenSubKey(id);
            if (key?.GetValue("DistributionName") is string name && key.GetValue("BasePath") is string basePath)
                yield return (name, basePath, key.GetValue("VhdFileName") as string ?? "ext4.vhdx");
        }
    }

    /// <summary>
    /// Shuts WSL down, then makes the distribution's disk sparse. Returns false when either step
    /// fails (an older WSL without --set-sparse, say); nothing else is changed.
    /// </summary>
    public static async Task<bool> MakeSparseAsync(string name, Runner? run = null, CancellationToken ct = default)
    {
        if (!IsSafeName(name)) return false;
        run ??= DefaultRunner;
        if (await run(["--shutdown"], ct) != 0) return false;
        return await run(["--manage", name, "--set-sparse", "true"], ct) == 0;
    }

    private static async Task<int?> RunWslAsync(IReadOnlyList<string> arguments, CancellationToken ct)
    {
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "wsl.exe");
        var start = new ProcessStartInfo(File.Exists(exe) ? exe : "wsl.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.Unicode
        };
        foreach (var a in arguments) start.ArgumentList.Add(a);
        try
        {
            using var process = Process.Start(start);
            if (process is null) return null;
            _ = process.StandardOutput.ReadToEndAsync(ct);
            _ = process.StandardError.ReadToEndAsync(ct);
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timer.CancelAfter(TimeSpan.FromMinutes(5));
            await process.WaitForExitAsync(timer.Token);
            return process.ExitCode;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException)
        {
            return null;
        }
    }
}
