using System.Globalization;
using System.Text;
using DevStorage.Core.History;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Reporting;

public enum ReportFormat { Csv, Markdown }

/// <summary>
/// Turns a scan into something shareable.
///
/// Exports carry the same caveats the UI shows. A number pasted into a ticket
/// outlives the screen it came from, so it has to explain itself: what "used"
/// means, and whether the system was recording it at all.
/// </summary>
public static class ReportExporter
{
    public static string Export(
        IReadOnlyList<ScanResult> results,
        IReadOnlyList<DriveCapacity> drives,
        LastAccessAvailability availability,
        DateTime generatedUtc,
        ReportFormat format,
        StorageDelta? delta = null) =>
        format switch
        {
            ReportFormat.Csv => Csv(results, availability, generatedUtc),
            ReportFormat.Markdown => Markdown(results, drives, availability, generatedUtc, delta),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };

    private static string Csv(
        IReadOnlyList<ScanResult> results, LastAccessAvailability availability, DateTime nowUtc)
    {
        var builder = new StringBuilder();
        builder.AppendLine("Location,Category,SizeBytes,SizeReadable,Files,LastUsed,Path");

        foreach (var result in results.Where(r => r.Exists && r.SizeBytes > 0))
        {
            var usage = LastAccessTracking.DescribeUsage(
                result.LastAccessUtc, result.LastWriteUtc, availability, nowUtc,
                result.LargestFileAccessUtc);

            builder.AppendLine(string.Join(',',
                Escape(result.DisplayName),
                Escape(result.Category.ToString()),
                result.SizeBytes.ToString(CultureInfo.InvariantCulture),
                Escape(FormatSize(result.SizeBytes)),
                result.FileCount.ToString(CultureInfo.InvariantCulture),
                Escape(usage),
                Escape(result.ResolvedPath)));
        }

        return builder.ToString();
    }

    private static string Markdown(
        IReadOnlyList<ScanResult> results,
        IReadOnlyList<DriveCapacity> drives,
        LastAccessAvailability availability,
        DateTime nowUtc,
        StorageDelta? delta)
    {
        var present = results.Where(r => r.Exists && r.SizeBytes > 0).ToList();
        var builder = new StringBuilder();

        builder.AppendLine("# Sparewise Report");
        builder.AppendLine();
        builder.AppendLine($"Generated {nowUtc:yyyy-MM-dd HH:mm} UTC");
        builder.AppendLine();

        foreach (var drive in drives)
        {
            builder.AppendLine(
                $"- **{drive.Name}** — {FormatSize(drive.UsedBytes)} used of " +
                $"{FormatSize(drive.TotalBytes)} ({drive.UsedPercentText} full, " +
                $"{FormatSize(drive.FreeBytes)} free)");
        }

        builder.AppendLine();
        builder.AppendLine($"**Developer and AI artifacts found: {FormatSize(present.Sum(r => r.SizeBytes))}**");
        builder.AppendLine();
        builder.AppendLine("| Location | Size | Last used | Files |");
        builder.AppendLine("|---|---:|---|---:|");

        foreach (var result in present)
        {
            var usage = LastAccessTracking.DescribeUsage(
                result.LastAccessUtc, result.LastWriteUtc, availability, nowUtc,
                result.LargestFileAccessUtc);

            // At least this much when some folders could not be read.
            var size = result.DeniedDirectories > 0 ? "at least " + FormatSize(result.SizeBytes) : FormatSize(result.SizeBytes);
            builder.AppendLine(
                $"| {result.DisplayName} | {size} | {usage} | {result.FileCount:N0} |");
        }
        var partly = present.Count(r => r.DeniedDirectories > 0);
        if (partly > 0)
        {
            builder.AppendLine();
            builder.AppendLine(partly == 1
                ? "1 location could not be read in full, so the real total is a little larger."
                : $"{partly} locations could not be read in full, so the real total is a little larger.");
        }

        if (delta is not null)
        {
            var changed = delta.Changed.ToList();

            builder.AppendLine();
            builder.AppendLine($"## Change since {delta.FromUtc:yyyy-MM-dd}");
            builder.AppendLine();

            if (changed.Count == 0)
            {
                builder.AppendLine("Nothing changed.");
            }
            else
            {
                foreach (var location in changed)
                {
                    var sign = location.DeltaBytes >= 0 ? "+" : "-";
                    builder.AppendLine(
                        $"- {location.DisplayName}: {sign}{FormatSize(Math.Abs(location.DeltaBytes))}");
                }
            }
        }

        builder.AppendLine();
        builder.AppendLine("---");
        builder.AppendLine();
        builder.AppendLine(LastAccessTracking.Caveat(availability));
        builder.AppendLine();
        builder.AppendLine("Nothing was deleted or modified to produce this report.");

        return builder.ToString();
    }

    /// <summary>
    /// Quotes anything a spreadsheet would mangle, and neutralises values that
    /// Excel would otherwise execute as a formula.
    /// </summary>
    private static string Escape(string? value)
    {
        var text = value ?? string.Empty;

        if (text.Length > 0 && text[0] is '=' or '+' or '-' or '@')
            text = "'" + text;

        return text.Contains(',') || text.Contains('"') || text.Contains('\n')
            ? '"' + text.Replace("\"", "\"\"") + '"'
            : text;
    }

    /// <summary>
    /// UTF-8 with a byte-order mark. Without it Excel and Windows PowerShell 5.1
    /// read the file as the system ANSI codepage and mangle every non-ASCII
    /// character, which turns an em dash into gibberish in the shared report.
    /// </summary>
    public static Encoding FileEncoding { get; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;

        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }

        return string.Create(CultureInfo.InvariantCulture, $"{value:F1} {units[unit]}");
    }
}
