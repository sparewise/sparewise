namespace DevStorage.Tests;

/// <summary>
/// The notification-area copy (started with --background) runs for days without being closed. Found on the owner's
/// PC 2026-10-16: it downloaded 0.3.46 on Oct 13 "to install on exit", never exited, and the PC stayed on 0.3.43; it
/// also never chose a language, so its menu, notifications and any window it opened were English. These guard both.
/// The code starts real processes (the updater), so the checks read the source.
/// </summary>
public class TrayCopyTests
{
    [Fact]
    public void TrayCopyInstallsAWaitingUpdateWhenNoWindowIsOpen()
    {
        var monitor = Source("BackgroundMonitor.cs");
        Assert.Contains("InstallPendingUpdateAndRestartInBackground()", monitor);
        Assert.Contains("!WindowOpen()", monitor);

        var update = Source(Path.Combine("ViewModels", "MainViewModel.AutoUpdate.cs"));
        // It restarts the notification-area copy, and closing afterwards does not hand the update over twice.
        Assert.Contains("restartArgs: [\"--background\"]", update);
        Assert.Contains("_updateHandedOff", update);
    }

    [Fact]
    public void LanguageAndThemeAreChosenBeforeEitherWayOfStarting()
    {
        var app = Source("App.xaml.cs");
        var use = app.IndexOf("Localizer.Use(", StringComparison.Ordinal);
        var branch = app.IndexOf("if (background)", StringComparison.Ordinal);
        Assert.True(use > 0 && branch > 0 && use < branch, "Localizer.Use must run before the background/window branch");
        Assert.True(app.IndexOf("ThemeSetting.Apply(", StringComparison.Ordinal) < branch);
    }

    [Fact]
    public void WindowOpenedFromTheTrayIsTranslated()
    {
        var monitor = Source("BackgroundMonitor.cs");
        var show = monitor[monitor.IndexOf("private static void ShowWindow()", StringComparison.Ordinal)..];
        Assert.Contains("Localizer.TranslateTree(window)", show[..show.IndexOf("window.Show()", StringComparison.Ordinal)]);
    }

    private static string Source(string relative)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "src", "DevStorage.App"))) d = d.Parent;
        return File.ReadAllText(Path.Combine(d!.FullName, "src", "DevStorage.App", relative));
    }
}
