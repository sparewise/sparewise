using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace DevStorage.App.ViewModels;

/// <summary>
/// The sub-tabs of Home (redesign): Overview (the drive ring beside summary cards), Smart Care, Can it come back?
/// and Recommended. Each summary card on Overview opens its own tab. A tab with nothing to show falls back to
/// Overview, so Home is never blank.
/// </summary>
public partial class MainViewModel
{
    public const int HomeOverviewTab = 0, HomeCareTab = 1, HomeComebackTab = 2, HomeRecommendedTab = 3;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHomeOverviewTab), nameof(IsHomeCareTab), nameof(IsHomeComebackTab), nameof(IsHomeRecommendedTab))]
    private int _homeTab;

    public bool IsHomeOverviewTab => HomeTab is not (HomeCareTab or HomeComebackTab or HomeRecommendedTab or HomeLiveTab);
    public bool IsHomeCareTab => HomeTab == HomeCareTab;
    public bool IsHomeComebackTab => HomeTab == HomeComebackTab;
    public bool IsHomeRecommendedTab => HomeTab == HomeRecommendedTab;

    /// <summary>"Smart Care · 25.8 GB": the tab says what is inside it.</summary>
    public string CareTabLabel => HasCare && CareHeadline.Length > 0 && _careSafeBytes > 0
        ? Localizer.T("Smart Care") + " · " + LocationRowViewModel.FormatSize(_careSafeBytes)
        : Localizer.T("Smart Care");

    public string RecommendedTabLabel => RecommendationCards.Count > 0
        ? Localizer.F("Recommended ({0})", RecommendationCards.Count)
        : Localizer.T("Recommended");

    /// <summary>What Smart Care can free safely, for the tab's label.</summary>
    private long _careSafeBytes;

    [RelayCommand]
    private void OpenHomeTab(string? tab)
    {
        if (int.TryParse(tab, out var index)) HomeTab = index;
    }

    /// <summary>Called when Smart Care or the recommendations change.</summary>
    private void RefreshHomeTabs()
    {
        OnPropertyChanged(nameof(CareTabLabel));
        OnPropertyChanged(nameof(RecommendedTabLabel));
        if ((IsHomeCareTab && !HasCare) || (IsHomeRecommendedTab && !HasRecommendations)) HomeTab = HomeOverviewTab;
    }
}
