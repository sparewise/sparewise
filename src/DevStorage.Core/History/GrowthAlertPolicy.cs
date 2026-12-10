using DevStorage.Core.Scanning;

namespace DevStorage.Core.History;

public enum AlertKind
{
    /// <summary>Storage grew by more than the threshold since the last alert.</summary>
    Growth,

    /// <summary>The drive is nearly full. Urgent regardless of growth.</summary>
    LowSpace,

    /// <summary>At its measured pace the drive fills within days: said before it is nearly full.</summary>
    FillingSoon
}

/// <summary>Something worth interrupting someone for.</summary>
public sealed record GrowthAlert
{
    public required AlertKind Kind { get; init; }
    public required string Headline { get; init; }
    public required IReadOnlyList<string> Details { get; init; }
    public required long DeltaBytes { get; init; }
}

/// <summary>Thresholds. Defaults chosen to interrupt rarely.</summary>
public sealed record AlertSettings
{
    /// <summary>Growth below this is not worth a notification.</summary>
    public long MinimumGrowthBytes { get; init; } = 10L * 1024 * 1024 * 1024;

    /// <summary>Free space below this fraction is worth saying regardless.</summary>
    public double LowSpaceFraction { get; init; } = 0.10;

    /// <summary>Never alert more often than this, whatever happens.</summary>
    public TimeSpan MinimumInterval { get; init; } = TimeSpan.FromDays(1);

    /// <summary>A forecast of full within this many days is worth a warning ahead of time.</summary>
    public double FillWarningDays { get; init; } = 14;

    public static AlertSettings Default { get; } = new();
}

/// <summary>
/// Decides whether a change is worth interrupting someone for.
///
/// The bar is deliberately high. A storage tool that notifies often becomes a
/// storage tool that gets uninstalled, and the entire value of this feature
/// depends on the user still having it installed in three months. Every rule
/// here exists to say nothing rather than to say something.
/// </summary>
public static class GrowthAlertPolicy
{
    public static GrowthAlert? Evaluate(
        StorageDelta delta,
        DriveCapacity? drive,
        DateTime nowUtc,
        DateTime? lastAlertUtc = null,
        AlertSettings? settings = null,
        Engine.Wording.Say? say = null,
        FillEstimate? forecast = null)
    {
        ArgumentNullException.ThrowIfNull(delta);
        say ??= Engine.Wording.English;
        settings ??= AlertSettings.Default;

        // Silence beats accuracy here: nagging is the failure mode that loses
        // the install, and a missed week costs nothing.
        if (lastAlertUtc is { } last && nowUtc - last < settings.MinimumInterval)
            return null;

        // A nearly full drive is worth saying even if nothing grew, because the
        // user is about to hit it whether or not this week was quiet.
        if (drive is not null &&
            drive.TotalBytes > 0 &&
            (1 - drive.UsedFraction < settings.LowSpaceFraction || drive.FreeBytes < DriveCapacity.UpdateRoomBytes))
        {
            return new GrowthAlert
            {
                Kind = AlertKind.LowSpace,
                Headline = say("{0} is {1} full, {2} free", drive.Name, drive.UsedPercentText, ReportSize(drive.FreeBytes)),
                Details = TopContributors(delta),
                DeltaBytes = delta.TotalDeltaBytes
            };
        }

        // Before it is nearly full: the measured pace says it will be within days. Only a
        // forecast built from enough history gets this far (FillForecast refuses thin data).
        if (drive is not null && forecast is { } f && f.DaysUntilFull <= settings.FillWarningDays)
        {
            var days = Math.Max(1, (int)Math.Round(f.DaysUntilFull));
            return new GrowthAlert
            {
                Kind = AlertKind.FillingSoon,
                Headline = days == 1
                    ? say("{0} may be full in about a day", drive.Name)
                    : say("{0} may be full in about {1} days", drive.Name, days),
                Details = TopContributors(delta),
                DeltaBytes = delta.TotalDeltaBytes
            };
        }

        // On a small drive, growth worth saying is smaller too: at most 5% of the drive.
        var worthSaying = drive is { TotalBytes: > 0 } ? Math.Min(settings.MinimumGrowthBytes, drive.TotalBytes / 20) : settings.MinimumGrowthBytes;
        if (delta.TotalDeltaBytes < worthSaying) return null;

        return new GrowthAlert
        {
            Kind = AlertKind.Growth,
            Headline = (nowUtc - delta.FromUtc).TotalDays switch
            {
                < 1 => say("Developer storage grew {0} since the last scan", ReportSize(delta.TotalDeltaBytes)),
                < 2 => say("Developer storage grew {0} since yesterday", ReportSize(delta.TotalDeltaBytes)),
                var days => say("Developer storage grew {0} in the last {1} days", ReportSize(delta.TotalDeltaBytes), (int)days)
            },
            Details = TopContributors(delta),
            DeltaBytes = delta.TotalDeltaBytes
        };
    }

    /// <summary>
    /// The few locations that explain most of the change. A notification with
    /// twelve lines is one nobody reads.
    /// </summary>
    private static IReadOnlyList<string> TopContributors(StorageDelta delta) =>
        delta.Changed
            .Where(location => location.DeltaBytes > 0)
            .OrderByDescending(location => location.DeltaBytes)
            .Take(3)
            .Select(location => $"{location.DisplayName}  +{ReportSize(location.DeltaBytes)}")
            .ToList();

    private static string ReportSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Abs(bytes);
        var unit = 0;

        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }

        return $"{value:F1} {units[unit]}";
    }
}
