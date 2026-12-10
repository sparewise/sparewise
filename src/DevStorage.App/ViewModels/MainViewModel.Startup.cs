namespace DevStorage.App.ViewModels;

/// <summary>
/// What the window reads from disk before it can show the person's own settings: the view (simple or detailed),
/// the automatic-update choice, whether the welcome and this version's news were seen, and quit-clean. Four small
/// files, read together on a background thread while the window's visual tree is being built, then applied on the
/// window's thread in the same order the window used to read them one by one.
/// </summary>
public sealed partial class MainViewModel
{
    public sealed record StartupPreferences(
        bool? Detailed,
        AutoUpdateChoice AutoUpdate,
        (bool Welcomed, string? NewsSeen) Intro,
        bool QuitClean);

    /// <summary>Reads the four preference files. Pure: no property changes, safe on any thread.</summary>
    public static StartupPreferences ReadStartupPreferences(string viewPath, string autoUpdatePath, string introPath, string quitCleanPath) =>
        new(ReadViewPreference(viewPath),
            ReadAutoUpdatePreference(autoUpdatePath),
            ReadIntroState(introPath),
            DevStorage.Core.Engine.QuitClean.IsOn(quitCleanPath));

    /// <summary>Reads them from this view model's paths (the person's own files unless a test replaced them).</summary>
    public StartupPreferences ReadStartupPreferences() =>
        ReadStartupPreferences(ViewSettingsPath, AutoUpdateSettingsPath, IntroSettingsPath, QuitCleanPath);

    /// <summary>Applies what was read, on the window's thread. The same effect as the four Load methods in that order.</summary>
    public void ApplyStartupPreferences(StartupPreferences preferences)
    {
        ApplyViewPreference(preferences.Detailed);
        ApplyAutoUpdatePreference(preferences.AutoUpdate);
        ApplyIntroState(preferences.Intro);
        ApplyQuitClean(preferences.QuitClean);
    }
}
