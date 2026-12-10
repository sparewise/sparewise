using CommunityToolkit.Mvvm.ComponentModel;
using DevStorage.Core.Analysis;
using DevStorage.Core.History;

namespace DevStorage.App.ViewModels;

/// <summary>
/// "This week" on Home: how free space changed, what grew most, models unused for months and whether there is
/// room for the next Windows update, from scans the app already keeps. Read-only; shown only when there is news.
/// </summary>
public sealed partial class MainViewModel
{
    [ObservableProperty] private string _weekText = "";
    [ObservableProperty] private bool _hasWeek;

    /// <summary>Local AI models for the summary; this PC's by default. Replaceable for tests.</summary>
    public Func<IReadOnlyList<LocalModel>> ListModels { get; init; } = () => ModelInventory.Analyse();

    public async Task LoadWeekAsync()
    {
        if (ReadSystemDrive() is not { } drive || await HistoryAsync() is not { } store) return;
        var history = await store.GetAllAsync();
        var models = await Task.Run(ListModels);
        var week = WeeklySummaries.Build(history, drive.FreeBytes, models, DateTime.UtcNow);
        WeekText = week is null ? "" : Describe(week);
        HasWeek = WeekText.Length > 0;
    }

    private static string Describe(WeeklySummary week)
    {
        var lines = new List<string>();
        var span = week.Days >= 6.5;
        if (week.FreeChangeBytes is { } change && Math.Abs(change) >= WeeklySummaries.WorthMentioningBytes)
            lines.Add(change < 0
                ? (span ? Localizer.F("This week the drive lost {0} of free space.", LocationRowViewModel.FormatSize(-change))
                        : Localizer.F("Since the earlier scan the drive lost {0} of free space.", LocationRowViewModel.FormatSize(-change)))
                : (span ? Localizer.F("This week the drive gained {0} of free space.", LocationRowViewModel.FormatSize(change))
                        : Localizer.F("Since the earlier scan the drive gained {0} of free space.", LocationRowViewModel.FormatSize(change))));
        if (week.Growers.Count > 0)
            lines.Add(Localizer.F("Grew most: {0}.", string.Join(", ",
                week.Growers.Select(g => $"{Localizer.T(g.DisplayName)} +{LocationRowViewModel.FormatSize(g.Bytes)}"))));
        if (week.UnusedModels > 0)
            lines.Add(Localizer.N(week.UnusedModels, "{0} AI model has not been used for 3 months ({1}).",
                "{0} AI models have not been used for 3 months ({1}).", LocationRowViewModel.FormatSize(week.UnusedModelBytes)));
        if (week.LowForUpdates)
            lines.Add(Localizer.F("Only {0} is free: under the 10 GB a monthly Windows update needs.", LocationRowViewModel.FormatSize(week.FreeBytes)));
        return string.Join("\n", lines);
    }
}
