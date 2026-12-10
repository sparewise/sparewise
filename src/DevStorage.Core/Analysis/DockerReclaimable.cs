using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace DevStorage.Core.Analysis;

public sealed record DockerUsage(string Type, int Total, int Active, long SizeBytes, long ReclaimableBytes)
{
    /// <summary>Docker's newer image store can report more reclaimable than the kind's own size (shared layers counted
    /// more than once, "189 GB (252%)"). Such a figure is never shown as is.</summary>
    public bool Overcounted => ReclaimableBytes > SizeBytes;

    /// <summary>The reclaimable figure to show: never more than the kind's own size.</summary>
    public long ReclaimableShownBytes => Math.Min(ReclaimableBytes, SizeBytes);

    /// <summary>Docker's own command to reclaim this kind of data. Shown, never run.</summary>
    public string? Command => Type switch
    {
        "Build Cache" => "docker builder prune",
        "Images" => "docker image prune -a",
        "Containers" => "docker container prune",
        "Local Volumes" => "docker volume prune",
        _ => null
    };

    /// <summary>Said beside the command where pruning can lose data that exists only here.</summary>
    public string? Caution => Type == "Local Volumes"
        ? "Volumes can hold databases and other data that exists only here. Check docker volume ls before pruning."
        : null;
}

public sealed record DockerReport(bool Running, IReadOnlyList<DockerUsage> Usage, string? Problem)
{
    public long ReclaimableBytes => Usage.Sum(u => u.ReclaimableShownBytes);
}

/// <summary>
/// What Docker itself says is reclaimable (images without containers, stopped
/// containers, unused volumes, build cache), from "docker system df".
///
/// Report only; the commands are Docker's own. Pruning frees space inside
/// Docker's virtual disk, which on Windows does not shrink by itself, so the
/// report points at the compaction advice for the disk as well.
/// </summary>
public static class DockerReclaimable
{
    public static DockerReport Analyse()
    {
        var output = Run("system", "df", "--format", "{{json .}}", out var error);
        if (output is null)
        {
            return new DockerReport(false, [],
                error?.Contains("daemon", StringComparison.OrdinalIgnoreCase) == true ||
                error?.Contains("connect", StringComparison.OrdinalIgnoreCase) == true
                    ? "Docker is not running. Start Docker Desktop to see what is reclaimable."
                    : "Docker is not installed, or did not answer.");
        }

        return new DockerReport(true, Parse(output), null);
    }

    /// <summary>One JSON object per line, as "docker system df --format '{{json .}}'" prints.</summary>
    internal static IReadOnlyList<DockerUsage> Parse(string output)
    {
        var usage = new List<DockerUsage>();

        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                usage.Add(new DockerUsage(
                    r.GetProperty("Type").GetString() ?? "",
                    int.TryParse(r.GetProperty("TotalCount").GetString(), out var total) ? total : 0,
                    int.TryParse(r.GetProperty("Active").GetString(), out var active) ? active : 0,
                    ParseSize(r.GetProperty("Size").GetString()),
                    ParseSize(r.GetProperty("Reclaimable").GetString())));
            }
            catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                // A line in an unexpected shape is skipped rather than guessed at.
            }
        }

        return usage;
    }

    /// <summary>"2.4GB", "512.3MB (45%)", "0B" in Docker's decimal units.</summary>
    internal static long ParseSize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 0;

        var value = text.Split(' ')[0].Trim();
        (string Suffix, double Factor)[] units =
            [("TB", 1e12), ("GB", 1e9), ("MB", 1e6), ("kB", 1e3), ("KB", 1e3), ("B", 1)];

        foreach (var (suffix, factor) in units)
        {
            if (value.EndsWith(suffix, StringComparison.Ordinal) &&
                double.TryParse(value[..^suffix.Length], NumberStyles.Float, CultureInfo.InvariantCulture, out var n))
            {
                return (long)(n * factor);
            }
        }

        return 0;
    }

    private static string? Run(string arg0, string arg1, string arg2, string arg3, out string? error)
    {
        error = null;
        try
        {
            var start = new ProcessStartInfo("docker")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var a in new[] { arg0, arg1, arg2, arg3 }) start.ArgumentList.Add(a);

            using var process = Process.Start(start);
            if (process is null) return null;

            var errors = process.StandardError.ReadToEndAsync();
            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(60_000)) { process.Kill(); return null; }
            error = errors.Wait(5_000) ? errors.Result : null;
            return process.ExitCode == 0 ? output : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;
        }
    }
}
