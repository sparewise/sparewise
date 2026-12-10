using CommunityToolkit.Mvvm.ComponentModel;

namespace DevStorage.App.ViewModels;

/// <summary>
/// The sub-tabs of Settings (redesign): Autopilot and AI agents, Connect AI assistants, Caches and protected
/// folders, and App. What the settings will do, any problem and Save stay in view below whichever tab is open.
/// </summary>
public partial class MainViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAgentsSettingsTab), nameof(IsConnectSettingsTab), nameof(IsCachesSettingsTab), nameof(IsAppSettingsTab))]
    private int _settingsTab;

    public bool IsAgentsSettingsTab => SettingsTab is not (1 or 2 or 3);
    public bool IsConnectSettingsTab => SettingsTab == 1;
    public bool IsCachesSettingsTab => SettingsTab == 2;
    public bool IsAppSettingsTab => SettingsTab == 3;
}
