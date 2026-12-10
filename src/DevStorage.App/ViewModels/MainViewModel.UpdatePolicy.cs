using DevStorage.Core.Engine;

namespace DevStorage.App.ViewModels;

/// <summary>
/// The organization's say over updates (ManagedPolicy.AutomaticUpdates). Off: nothing ever checks or
/// downloads, and the switch in Settings is shown off and locked. On: shown on and locked. Pause
/// allowed, or nothing managed: the person's own choice (MainViewModel.AutoUpdate) decides.
/// Kept apart from MainViewModel.AutoUpdate.cs, which holds the person's own choice and its file.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The switch is shown whenever this build can update at all, managed or not, so a locked switch explains itself.</summary>
    public bool ShowAutoUpdateSetting => AppUpdates.Configured;

    public bool UpdatesManagedByPolicy => ReadManagedPolicy().ManagesUpdates;

    public bool AutoUpdateEditable => !UpdatesManagedByPolicy;

    /// <summary>What the switch shows: the policy when it decides, else the person's choice.</summary>
    public bool AutoUpdateEffective
    {
        get => ReadManagedPolicy().AutomaticUpdates switch
        {
            UpdatePolicy.Off => false,
            UpdatePolicy.On => true,
            _ => AutoUpdate
        };
        set { if (AutoUpdateEditable) AutoUpdate = value; }
    }

    /// <summary>Keeps the shown value in step with the person's own choice; called once from the constructor.</summary>
    private void InitUpdatePolicy() =>
        PropertyChanged += (_, e) => { if (e.PropertyName == nameof(AutoUpdate)) OnPropertyChanged(nameof(AutoUpdateEffective)); };
}
