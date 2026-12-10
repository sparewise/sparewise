using DevStorage.Core.Analysis;
using DevStorage.Core.History;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

/// <summary>The weekly summary from stored scans laid out as the history keeps them.</summary>
public sealed class WeeklySummaryTests
{
    private const long GB = 1L << 30;
    private static readonly DateTime Now = new(2026, 10, 6, 12, 0, 0, DateTimeKind.Utc);

    private static Snapshot Scan(int id, DateTime at, long free, long docker, long npm) => new()
    {
        Id = id, TakenAtUtc = at, DriveFreeBytes = free, DriveTotalBytes = 900 * GB,
        Entries =
        [
            new SnapshotEntry { LocationId = "docker-desktop", DisplayName = "Docker Desktop data", Category = ArtifactCategory.Containers, SizeBytes = docker },
            new SnapshotEntry { LocationId = "npm-cache", DisplayName = "npm cache", Category = ArtifactCategory.PackageCache, SizeBytes = npm }
        ]
    };

    [Fact]
    public void A_week_says_how_free_space_changed_and_what_grew_most()
    {
        Snapshot[] history = [Scan(1, Now.AddDays(-8), 100 * GB, 60 * GB, 2 * GB), Scan(2, Now.AddDays(-1), 88 * GB, 72 * GB, 2 * GB + 50 * 1024 * 1024)];

        var week = WeeklySummaries.Build(history, freeBytes: 87 * GB, models: [], Now)!;

        Assert.Equal(-13 * GB, week.FreeChangeBytes);
        var grower = Assert.Single(week.Growers);        // npm grew only 50 MB: noise, left out
        Assert.Equal("Docker Desktop data", grower.DisplayName);
        Assert.Equal(12 * GB, grower.Bytes);
        Assert.False(week.LowForUpdates);
    }

    [Fact]
    public void Models_unused_for_90_days_and_too_little_room_for_updates_are_counted()
    {
        LocalModel[] models =
        [
            new("Ollama", "old:7b", 4 * GB, Now.AddDays(-120), "ollama rm old:7b"),
            new("Ollama", "fresh:7b", 4 * GB, Now.AddDays(-2), "ollama rm fresh:7b")
        ];

        var week = WeeklySummaries.Build([Scan(1, Now.AddDays(-1), 6 * GB, 0, 0)], freeBytes: 6 * GB, models, Now)!;

        Assert.Equal(1, week.UnusedModels);
        Assert.Equal(4 * GB, week.UnusedModelBytes);
        Assert.True(week.LowForUpdates);                  // under 10 GB free
        Assert.Null(week.FreeChangeBytes);                // one scan only: no change to report
        Assert.Null(WeeklySummaries.Build([], 50 * GB, [], Now));
    }
}
