using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Budgets;

namespace DevStorage.App.ViewModels;

/// <summary>
/// "Keep caches from growing back", in Settings: Gradle's own cleanup setting,
/// which the window can set and undo, and Docker's build cache limit, which it
/// only shows. The rules live in <see cref="GradleRetention"/> and
/// <see cref="DockerBuildCacheLimit"/>.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Replaceable for tests so they never touch the real Gradle home.</summary>
    public string GradleHome { get; init; } = GradleRetention.DefaultGradleHome();

    /// <summary>Replaceable for tests so they never read the real Docker settings.</summary>
    public string DockerConfigPath { get; init; } = DockerBuildCacheLimit.DefaultConfigPath();

    [ObservableProperty] private string _gradleLimitText = "";
    [ObservableProperty] private string _gradleDaysText = "14";
    [ObservableProperty] private string _dockerLimitText = "";

    /// <summary>Visual Studio's installer package cache and the policy that keeps it; shown only where Visual Studio is installed.</summary>
    [ObservableProperty] private string _vsPackageCacheText = "";
    [ObservableProperty] private bool _hasVsPackageCache;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplyGradleLimitCommand))]
    private bool _canSetGradleLimit;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResetGradleLimitCommand))]
    private bool _canResetGradleLimit;

    private void RefreshLimits()
    {
        var gradle = GradleRetention.Read(GradleHome);
        GradleLimitText = gradle.State switch
        {
            GradleRetentionState.NoGradle => Localizer.T("Gradle is not used on this computer."),
            GradleRetentionState.Defaults =>
                Localizer.T("Gradle removes downloads unused for 30 days, by itself. A shorter time keeps its cache smaller."),
            GradleRetentionState.SetHere =>
                Localizer.F("Set here: Gradle removes downloads unused for {0} days and files it built unused for {1}.", gradle.DownloadedDays, gradle.CreatedDays),
            _ => Localizer.F("You already set this in {0}, so it is left as it is.", gradle.OtherScript)
        };
        CanSetGradleLimit = gradle.State is GradleRetentionState.Defaults or GradleRetentionState.SetHere;
        CanResetGradleLimit = gradle.State == GradleRetentionState.SetHere;
        if (gradle.State == GradleRetentionState.SetHere && gradle.DownloadedDays is { } days)
            GradleDaysText = days.ToString(CultureInfo.CurrentCulture);

        DockerLimitText = DockerBuildCacheLimit.Read(DockerConfigPath).Describe(Localizer.F);
        var vs = VisualStudioPackageCache.Read();
        HasVsPackageCache = vs.Situation != VsPackageCacheSituation.NotInstalled;
        VsPackageCacheText = vs.Describe(Localizer.F);
        StorageSenseText = ReadStorageSense() switch
        {
            StorageSenseState.On => Localizer.T("Windows Storage Sense is on: Windows empties temporary files and old Recycle Bin items by itself."),
            StorageSenseState.Off => Localizer.T("Windows Storage Sense is off. Turned on, Windows empties temporary files and old Recycle Bin items by itself, so they never pile up."),
            _ => Localizer.T("Storage Sense lets Windows empty temporary files and old Recycle Bin items by itself. Open it to see whether it is on.")
        };
    }

    /// <summary>Whether Storage Sense is on; fixed in tests.</summary>
    public Func<StorageSenseState> ReadStorageSense { get; init; } = StorageSense.Read;

    [ObservableProperty] private string _storageSenseText = "";

    /// <summary>Opens Windows' own Storage Sense page; the switch is Windows' to change.</summary>
    [RelayCommand]
    private void OpenStorageSense()
    {
        if (!StartProgram(StorageSense.SettingsPage, "")) StatusText = Localizer.F("Could not open {0}.", StorageSense.SettingsPage);
    }

    [RelayCommand(CanExecute = nameof(CanSetGradleLimit))]
    private void ApplyGradleLimit()
    {
        if (!int.TryParse(GradleDaysText?.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var days))
        {
            StatusText = Localizer.T("Enter a whole number of days for Gradle, for example 14.");
            return;
        }

        var confirmed = _confirmation.Confirm(
            Localizer.T("Keep Gradle's cache smaller"),
            Localizer.F("Gradle will remove downloaded files unused for {0} days, and files it built unused for {1} days, by itself.", days, GradleRetention.DefaultCreatedDays) + "\n\n" +
            Localizer.T("Anything removed is downloaded again when a build needs it. This writes one Gradle settings file, which Reset removes again."));
        if (!confirmed) return;

        var error = GradleRetention.Apply(GradleHome, days, GradleRetention.DefaultCreatedDays);
        StatusText = error ?? Localizer.F("Gradle will keep unused downloads for {0} days, from its next build.", days);
        RefreshLimits();
    }

    [RelayCommand(CanExecute = nameof(CanResetGradleLimit))]
    private void ResetGradleLimit()
    {
        var error = GradleRetention.Reset(GradleHome);
        StatusText = error ?? Localizer.T("Gradle is back to its own defaults (30 days).");
        RefreshLimits();
    }
}
