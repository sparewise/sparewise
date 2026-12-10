using DevStorage.Core.Models;
using DevStorage.Core.Reporting;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

public sealed class ReportExporterTests
{
    private static readonly DateTime Now = new(2026, 9, 21, 12, 0, 0, DateTimeKind.Utc);

    private static ScanResult Result(string name, long size, bool exists = true) => new()
    {
        LocationId = name,
        DisplayName = name,
        Category = ArtifactCategory.AiModels,
        ResolvedPath = @"C:\fake\" + name,
        Exists = exists,
        SizeBytes = size,
        FileCount = 12,
        LargestFileAccessUtc = Now.AddDays(-150),
        LastWriteUtc = Now.AddDays(-200)
    };

    private static readonly DriveCapacity Drive = new()
    {
        Name = @"C:\",
        TotalBytes = 1_000_000_000_000,
        FreeBytes = 400_000_000_000
    };

    private static string Csv(params ScanResult[] results) =>
        ReportExporter.Export(results, [Drive], LastAccessAvailability.Enabled, Now, ReportFormat.Csv);

    private static string Markdown(params ScanResult[] results) =>
        ReportExporter.Export(results, [Drive], LastAccessAvailability.Enabled, Now, ReportFormat.Markdown);

    [Fact]
    public void Csv_has_a_header_and_one_row_per_present_location()
    {
        var csv = Csv(Result("Ollama", 1024), Result("Absent", 0, exists: false));

        var lines = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.StartsWith("Location,Category,SizeBytes", lines[0]);
        Assert.Equal(2, lines.Length); // header plus the one present location
        Assert.Contains("Ollama", lines[1]);
    }

    [Fact]
    public void Csv_reports_raw_bytes_so_the_number_can_be_recomputed()
    {
        Assert.Contains("1024", Csv(Result("Ollama", 1024)));
    }

    [Fact]
    public void Csv_neutralises_values_a_spreadsheet_would_run_as_a_formula()
    {
        // A location named like a formula must not execute when opened in Excel.
        var dangerous = Result("Ollama", 100) with { DisplayName = "=cmd|'/c calc'!A1" };

        var csv = Csv(dangerous);

        Assert.Contains("'=cmd", csv);
        Assert.DoesNotContain("\n=cmd", csv);
    }

    [Fact]
    public void Csv_quotes_fields_containing_commas()
    {
        var awkward = Result("Ollama", 100) with { DisplayName = "Models, local" };

        Assert.Contains("\"Models, local\"", Csv(awkward));
    }

    [Fact]
    public void Markdown_leads_with_drive_capacity_then_the_total()
    {
        var markdown = Markdown(Result("Ollama", 2_000_000_000));

        // 6e11 bytes is 558.8 GiB, and sizes are reported in binary units.
        Assert.Contains("558.8 GB used of 931.3 GB", markdown);
        Assert.Contains("60% full", markdown);
        Assert.Contains("Developer and AI artifacts found: 1.9 GB", markdown);
    }

    [Fact]
    public void Markdown_states_what_used_means()
    {
        // A number pasted into a ticket outlives the screen it came from.
        var markdown = Markdown(Result("Ollama", 100));

        Assert.Contains("antivirus", markdown);
        Assert.Contains("Nothing was deleted or modified", markdown);
    }

    [Fact]
    public void Markdown_says_modified_when_access_times_are_unavailable()
    {
        var markdown = ReportExporter.Export(
            [Result("Ollama", 100)], [Drive], LastAccessAvailability.Disabled, Now,
            ReportFormat.Markdown);

        Assert.Contains("modified", markdown);
        Assert.Contains("not used", markdown);
    }

    [Fact]
    public async Task A_written_report_carries_a_byte_order_mark()
    {
        // Without it Excel and Windows PowerShell 5.1 read the file as ANSI and
        // mangle every non-ASCII character. Caught in a real packaged build.
        using var sandbox = new SandboxDirectory();
        var path = Path.Combine(sandbox.Root, "report.md");

        await File.WriteAllTextAsync(path, Markdown(Result("Ollama", 100)),
            ReportExporter.FileEncoding);

        var bytes = await File.ReadAllBytesAsync(path);

        Assert.Equal([0xEF, 0xBB, 0xBF], bytes.Take(3));
    }

    [Fact]
    public void An_empty_scan_still_produces_a_valid_report()
    {
        var markdown = Markdown();

        Assert.Contains("Developer and AI artifacts found: 0.0 B", markdown);
    }
}
