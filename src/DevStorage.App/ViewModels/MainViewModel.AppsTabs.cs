using CommunityToolkit.Mvvm.ComponentModel;

namespace DevStorage.App.ViewModels;

/// <summary>
/// The sub-tabs of Installed apps (redesign): All apps, Updates, Start at sign-in, Left behind (folders and used
/// installers) and Games and tools (games and npm command-line tools). Each fills the card on its own.
/// </summary>
public partial class MainViewModel
{
    public const int AllAppsTabIndex = 0, AppUpdatesTabIndex = 1, StartupTabIndex = 2, LeftBehindTabIndex = 3, GamesToolsTabIndex = 4;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAllAppsTab), nameof(IsAppUpdatesTab), nameof(IsStartupTab), nameof(IsLeftBehindTab), nameof(IsGamesToolsTab))]
    private int _appsTab;

    public bool IsAllAppsTab => AppsTab is not (AppUpdatesTabIndex or StartupTabIndex or LeftBehindTabIndex or GamesToolsTabIndex);
    public bool IsAppUpdatesTab => AppsTab == AppUpdatesTabIndex;
    public bool IsStartupTab => AppsTab == StartupTabIndex;
    public bool IsLeftBehindTab => AppsTab == LeftBehindTabIndex;
    public bool IsGamesToolsTab => AppsTab == GamesToolsTabIndex;

    /// <summary>From Home's "why slow" card: Installed apps, on the Start at sign-in tab, with the list filled in.</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private async Task OpenStartupTabAsync()
    {
        Section = AppSection.Apps;
        AppsTab = StartupTabIndex;
        if (ListStartupAppsCommand.CanExecute(null)) await ListStartupAppsCommand.ExecuteAsync(null);
    }

    /// <summary>"Updates (20)" once apps with a newer version were found.</summary>
    public string AppUpdatesTabLabel => AppUpdateRows.Count > 0 ? Localizer.F("Updates ({0})", AppUpdateRows.Count) : Localizer.T("Updates");
}
