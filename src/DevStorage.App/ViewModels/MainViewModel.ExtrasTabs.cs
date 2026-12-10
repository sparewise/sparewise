using CommunityToolkit.Mvvm.ComponentModel;

namespace DevStorage.App.ViewModels;

/// <summary>
/// The sub-tabs of Windows extras (redesign): Summary (Windows junk, OneDrive, phone backups, disk health and the
/// large Windows items) and Browser extensions, a full-height list of its own.
/// </summary>
public partial class MainViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSystemSummaryTab), nameof(IsExtensionsTab))]
    private int _extrasTab;

    public bool IsSystemSummaryTab => ExtrasTab != 1;
    public bool IsExtensionsTab => ExtrasTab == 1;

    /// <summary>"Browser extensions (55)" once they were listed.</summary>
    public string ExtensionsTabLabel => ExtensionRows.Count > 0
        ? Localizer.F("Browser extensions ({0})", ExtensionRows.Count)
        : Localizer.T("Browser extensions");
}
