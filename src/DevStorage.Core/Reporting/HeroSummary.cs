using DevStorage.Core.Engine;

namespace DevStorage.Core.Reporting;

/// <summary>
/// The one answer at the top of the window: how much can be cleared safely, out
/// of everything found, and what clearing it actually does to free space.
///
/// "Safely" means exactly what the delete rules allow (caches that rebuild by
/// themselves), never an estimate, so the big number can never promise more than
/// the Delete button will do. And it says plainly that deleted items go to the
/// bin first, so the space is not back until the bin is emptied.
/// </summary>
public sealed record HeroSummary
{
    public required long SafeBytes { get; init; }
    public required int SafeCount { get; init; }
    public required long TotalBytes { get; init; }

    /// <summary>The large line, for example "32.0 GB can be cleared safely".</summary>
    public required string Headline { get; init; }

    /// <summary>One or two plain sentences under it.</summary>
    public required string Detail { get; init; }

    /// <summary>Share of everything found that can be cleared, 0 to 1, for a bar.</summary>
    public double SafeFraction => TotalBytes > 0 ? (double)SafeBytes / TotalBytes : 0;

    /// <param name="items">Every row found: its size and whether the delete rules allow clearing it.</param>
    public static HeroSummary Build(IEnumerable<(long Bytes, bool CanDelete)> items)
    {
        var list = items.Where(i => i.Bytes > 0).ToList();
        var total = list.Sum(i => i.Bytes);
        var safe = list.Where(i => i.CanDelete).ToList();
        var safeBytes = safe.Sum(i => i.Bytes);

        if (list.Count == 0)
        {
            return new HeroSummary
            {
                SafeBytes = 0, SafeCount = 0, TotalBytes = 0,
                Headline = "Nothing found",
                Detail = "None of the caches and tools this app knows about are on this computer."
            };
        }

        if (safe.Count == 0)
        {
            return new HeroSummary
            {
                SafeBytes = 0, SafeCount = 0, TotalBytes = total,
                Headline = "Nothing here rebuilds by itself",
                Detail = $"{ReportExporter.FormatSize(total)} found, all of it things you would have to download or " +
                         "set up again by hand. Open a row to see how to remove it properly."
            };
        }

        return new HeroSummary
        {
            SafeBytes = safeBytes,
            SafeCount = safe.Count,
            TotalBytes = total,
            Headline = $"You can free {ReportExporter.FormatSize(safeBytes)}",
            Detail = $"{safe.Count} {(safe.Count == 1 ? "cache rebuilds" : "caches rebuild")} by {(safe.Count == 1 ? "itself" : "themselves")} " +
                     $"when needed, out of {ReportExporter.FormatSize(total)} found. " +
                     $"Tick them below and choose Move to {Wording.BinName}, " +
                     "so the space comes back when you empty it."
        };
    }
}
