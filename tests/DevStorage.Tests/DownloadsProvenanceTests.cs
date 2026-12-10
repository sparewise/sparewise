using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>
/// Files and their Zone.Identifier streams are created in a sandbox; the real
/// Downloads folder is never read here.
/// </summary>
public sealed class DownloadsProvenanceTests
{
    private static string Downloaded(SandboxDirectory s, string name, int bytes, string? zone)
    {
        var path = s.CreateFile(Path.Combine("Downloads", name), bytes);
        if (zone is not null) File.WriteAllText(path + ":Zone.Identifier", zone);
        return path;
    }

    [Fact]
    public void The_recorded_source_of_a_large_download_is_reported()
    {
        if (!OperatingSystem.IsWindows()) return;   // alternate data streams are NTFS

        using var s = new SandboxDirectory();
        Downloaded(s, "tool-setup.exe", 4096,
            "[ZoneTransfer]\r\nZoneId=3\r\nReferrerUrl=https://example.com/download\r\nHostUrl=https://cdn.example.com/tool-setup.exe\r\n");

        var report = DownloadsProvenance.Analyse(Path.Combine(s.Root, "Downloads"), minimumBytes: 1000);

        var file = Assert.Single(report.Files);
        Assert.Equal("https://cdn.example.com/tool-setup.exe", file.SourceUrl);
        Assert.Equal("cdn.example.com", file.SourceHost);
        Assert.True(file.LooksLikeInstaller);
    }

    [Fact]
    public void Placeholder_sources_and_missing_streams_are_not_claimed()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var s = new SandboxDirectory();
        Downloaded(s, "notes.pdf", 4096, "[ZoneTransfer]\r\nZoneId=3\r\nHostUrl=about:internet\r\n");
        Downloaded(s, "copied.iso", 8192, null);

        var report = DownloadsProvenance.Analyse(Path.Combine(s.Root, "Downloads"), minimumBytes: 1000);

        Assert.Equal(2, report.Files.Count);
        Assert.All(report.Files, f => Assert.Null(f.SourceUrl));
        Assert.Equal(0, report.WithSourceBytes);
    }

    [Fact]
    public void Small_files_are_left_out()
    {
        using var s = new SandboxDirectory();
        Downloaded(s, "tiny.zip", 100, null);

        Assert.Empty(DownloadsProvenance.Analyse(Path.Combine(s.Root, "Downloads"), minimumBytes: 1000).Files);
    }

    [Fact]
    public void Reading_the_source_does_not_change_the_access_time()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var s = new SandboxDirectory();
        var path = Downloaded(s, "big.msi", 4096, "[ZoneTransfer]\r\nHostUrl=https://example.com/big.msi\r\n");
        var longAgo = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastAccessTimeUtc(path, longAgo);

        DownloadsProvenance.Analyse(Path.Combine(s.Root, "Downloads"), minimumBytes: 1000);

        Assert.Equal(longAgo, File.GetLastAccessTimeUtc(path));
    }
}
