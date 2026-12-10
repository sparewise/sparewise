using CommunityToolkit.Mvvm.ComponentModel;

namespace DevStorage.App.ViewModels;

/// <summary>
/// The sub-tabs of What is using space (redesign): All items (the list and the cards under it), Worth doing, best
/// first, and Since the last scan. The map card stays pinned above them. A tab that has nothing to show falls back
/// to All items, so the page is never blank.
/// </summary>
public partial class MainViewModel
{
    public const int AllItemsTabIndex = 0, WorthDoingTabIndex = 1, ChangesTabIndex = 2, ExtrasTabIndex = 3;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllItemsTab), nameof(ShowAllItemsList), nameof(IsWorthDoingTab), nameof(IsChangesTab), nameof(IsExtrasTab))]
    private int _overviewTab;

    public bool IsAllItemsTab => OverviewTab is not (WorthDoingTabIndex or ChangesTabIndex or ExtrasTabIndex);

    /// <summary>The All items list and its details, once there is something to list: before the first scan the empty-state message shows there instead (the empty card used to cover half of it).</summary>
    public bool ShowAllItemsList => IsAllItemsTab && !ShowEmptyState;
    public bool IsWorthDoingTab => OverviewTab == WorthDoingTabIndex;
    public bool IsChangesTab => OverviewTab == ChangesTabIndex;
    public bool IsExtrasTab => OverviewTab == ExtrasTabIndex;

    /// <summary>Projects, virtual disks or AI model copies were found: their tab is offered.</summary>
    public bool HasExtras => HasProjects || HasDuplicates || (HasVirtualDisks && IsDetailed);

    partial void OnHasProjectsChanged(bool value) => RefreshExtras();
    partial void OnHasDuplicatesChanged(bool value) => RefreshExtras();
    partial void OnHasVirtualDisksChanged(bool value) => RefreshExtras();

    private void RefreshExtras()
    {
        OnPropertyChanged(nameof(HasExtras));
        if (IsExtrasTab && !HasExtras) OverviewTab = AllItemsTabIndex;
    }

    /// <summary>"All items (46)": the tab says how much is inside it.</summary>
    public string AllItemsTabLabel => Rows.Count > 0 ? Localizer.F("All items ({0})", Rows.Count) : Localizer.T("All items");

    /// <summary>The row whose details are shown beside the list (redesign: list on the left, details on the right).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedResultRow))]
    private LocationRowViewModel? _selectedResultRow;

    public bool HasSelectedResultRow => SelectedResultRow is not null;

    /// <summary>Called when the rows change: the count on the tab follows, an empty tab is left, and a row is
    /// always shown in the details (the first, when the one shown is gone).</summary>
    private void RefreshOverviewTabs()
    {
        OnPropertyChanged(nameof(AllItemsTabLabel));
        if (SelectedResultRow is null || !Rows.Contains(SelectedResultRow)) SelectedResultRow = Rows.FirstOrDefault();
        if ((IsWorthDoingTab && !IsDetailed) || (IsChangesTab && !HasChanges)) OverviewTab = AllItemsTabIndex;
    }
}
