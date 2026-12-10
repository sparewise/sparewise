using System.Collections.Specialized;
using System.ComponentModel;
using Wpf.Ui.Controls;

namespace DevStorage.App.ViewModels;

/// <summary>
/// The Delete selected button says how many caches are ticked and only turns red once one is:
/// a bright red delete button with nothing to delete looked like an alarm.
/// </summary>
public sealed partial class MainViewModel
{
    public int SelectedCount => Rows.Count(r => r.IsSelected && r.CanDelete);

    public string DeleteSelectedLabel => SelectedCount == 0
        ? Localizer.T("Move to Recycle Bin")
        : Localizer.F("Move to Recycle Bin ({0})", SelectedCount);

    /// <summary>What the ticked rows add up to: "13.4 GB selected in 3 items". Empty with nothing ticked.</summary>
    public string SelectedSummary => SelectedCount == 0 ? "" :
        Localizer.N(SelectedCount, "{1} selected in {0} item", "{1} selected in {0} items",
            LocationRowViewModel.FormatSize(Rows.Where(r => r.IsSelected && r.CanDelete).Sum(r => r.SizeBytes)));

    public bool HasSelection => SelectedCount > 0;

    // In a contrast theme the red button showed the theme's yellow text on red; the theme's own primary style reads.
    public ControlAppearance DeleteSelectedAppearance => SelectedCount == 0 ? ControlAppearance.Secondary
        : HighContrast.IsOn ? ControlAppearance.Primary : ControlAppearance.Danger;

    private void WatchSelection()
    {
        Rows.CollectionChanged += (_, e) =>
        {
            if (e.OldItems is not null)
                foreach (LocationRowViewModel r in e.OldItems) r.PropertyChanged -= OnRowChanged;
            if (e.NewItems is not null)
                foreach (LocationRowViewModel r in e.NewItems) r.PropertyChanged += OnRowChanged;
            if (e.Action == NotifyCollectionChangedAction.Reset)
                foreach (var r in Rows) { r.PropertyChanged -= OnRowChanged; r.PropertyChanged += OnRowChanged; }
            SelectionChanged();
        };
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LocationRowViewModel.IsSelected)) SelectionChanged();
    }

    private void SelectionChanged()
    {
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(DeleteSelectedLabel));
        OnPropertyChanged(nameof(DeleteSelectedAppearance));
        OnPropertyChanged(nameof(SelectedSummary));
        OnPropertyChanged(nameof(HasSelection));
    }
}

public sealed partial class MainViewModel
{
    /// <summary>
    /// The lines a confirmation lists, at most 12 then "and N more": a Windows question box grows
    /// with its text, and 29 lines pushed OK and Cancel below the bottom of a laptop screen.
    /// </summary>
    public static string ConfirmList(IEnumerable<string> lines, int max = 12)
    {
        var all = lines.ToList();
        return all.Count <= max
            ? string.Join("\n", all)
            : string.Join("\n", all.Take(max)) + "\n  " + Localizer.N(all.Count - max, "and {0} more", "and {0} more");
    }
}
