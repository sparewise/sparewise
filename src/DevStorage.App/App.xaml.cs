using System.Windows;
using System.Windows.Threading;
using DevStorage.Core.Diagnostics;

namespace DevStorage.App;

public partial class App : Application
{
    private BackgroundMonitor? _monitor;
    private SingleInstance? _single;

    /// <summary>The folder File Explorer asked to map ("Map with Sparewise"), or null.</summary>
    public static string? FolderToMap { get; private set; }

    /// <summary>Names a scroll bar's arrow buttons for screen readers (App.xaml's ScrollBar style).</summary>
    private void OnScrollBarLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not System.Windows.Controls.Primitives.ScrollBar bar) return;
        foreach (var part in new[] { "PART_ButtonScrollUp", "PART_ButtonScrollDown", "PART_ButtonScrollLeft", "PART_ButtonScrollRight" })
            if (bar.Template?.FindName(part, bar) is System.Windows.Controls.Primitives.RepeatButton button) NameScrollButton(button);
        foreach (var button in FindRepeatButtons(bar)) NameScrollButton(button);
    }

    private static IEnumerable<System.Windows.Controls.Primitives.RepeatButton> FindRepeatButtons(DependencyObject parent)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is System.Windows.Controls.Primitives.RepeatButton r) yield return r;
            foreach (var deeper in FindRepeatButtons(child)) yield return deeper;
        }
    }

    /// <summary>"Scroll up" or "Scroll down" for a scroll bar's arrow button that has no name of its own.</summary>
    internal static void NameScrollButton(System.Windows.Controls.Primitives.RepeatButton button)
    {
        if (!string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(button))) return;
        var command = button.Command;
        // WPF-UI's scroll bar names its arrows PART_ButtonScrollUp/Down; the standard one uses the Line commands.
        var part = button.Name ?? "";
        var name = command == System.Windows.Controls.Primitives.ScrollBar.LineUpCommand || part.EndsWith("ScrollUp", StringComparison.Ordinal) ? Localizer.T("Scroll up")
            : command == System.Windows.Controls.Primitives.ScrollBar.LineDownCommand || part.EndsWith("ScrollDown", StringComparison.Ordinal) ? Localizer.T("Scroll down")
            : command == System.Windows.Controls.Primitives.ScrollBar.LineLeftCommand ? Localizer.T("Scroll left")
            : command == System.Windows.Controls.Primitives.ScrollBar.LineRightCommand ? Localizer.T("Scroll right")
            : null;
        if (name is not null) System.Windows.Automation.AutomationProperties.SetName(button, name);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        // Velopack's install, update and uninstall hooks are handled in Program.Main, before WPF starts.
        base.OnStartup(e);

        if (Environment.GetEnvironmentVariable("DEVSTORAGE_LOG_PATH") is { Length: > 0 } logPath)
            AppLog.LogPath = logPath;

        // The update check goes through the system proxy with the signed-in user's credentials (corporate networks).
        DevStorage.Core.SystemProxy.Apply();

        FolderToMap = ExplorerMenu.FolderToMap(e.Args);
        var background = e.Args.Any(a =>
            a.Equals("--background", StringComparison.OrdinalIgnoreCase)) || StartedAtSignInByStore();

        // One copy per session: a second start shows the running copy's window (mapping the folder, if one was given) and leaves.
        _single = SingleInstance.Claim();
        if (!_single.IsFirst)
        {
            AppLog.Info(background ? "Already running: this copy leaves" : "Already running: asked the running copy to show its window");
            if (!background) _single.AskFirstToShow(FolderToMap);
            Shutdown();
            return;
        }
        _single.ListenForShow(folder => Dispatcher.BeginInvoke(() => ShowFromSecondStart(folder)));

        AppLog.Info($"Started version {AppInfo.Version}{(background ? " (background)" : "")}");

        // Language and theme for both ways of starting: the notification-area copy's menu, tooltips and
        // notifications, and any window it opens later, are in the person's language and theme too.
        // Light or dark as Windows is set; DEVSTORAGE_THEME=light|dark forces one (previews, tests).
        switch (Environment.GetEnvironmentVariable("DEVSTORAGE_THEME"))
        {
            case "light": Wpf.Ui.Appearance.ApplicationThemeManager.Apply(Wpf.Ui.Appearance.ApplicationTheme.Light); break;
            case "dark": Wpf.Ui.Appearance.ApplicationThemeManager.Apply(Wpf.Ui.Appearance.ApplicationTheme.Dark); break;
            default:
                ThemeSetting.Apply(ThemeSetting.Read());
                break;
        }
        Localizer.Use(Localizer.ChooseLanguage());

        if (background)
        {
            // Tray-resident by request: no window, and closing nothing to close.
            _monitor = new BackgroundMonitor();
        }
        else
        {
            // Launched normally, so closing the window exits, as clicking X
            // should. A monitor the user did not ask for, that keeps running
            // after they closed it, is indistinguishable from one that will not
            // go away. Background monitoring is opt-in via --background.
            MainWindow = new MainWindow();
            Localizer.TranslateTree(MainWindow);
            if (PreviewRenderer.Folder is not null) PreviewRenderer.Prepare(MainWindow);
            MainWindow.Closed += (_, _) => Shutdown();
            MainWindow.Show();
            // The tray's monthly nudge stays quiet for a month after the window was opened.
            if (PreviewRenderer.Folder is null) DevStorage.Core.History.CareReminder.MarkOpened(DateTime.UtcNow);
        }

        // Without these an unexpected exception closes the window with no
        // message and no trace, which is indistinguishable from the app simply
        // vanishing. For a tool asking to be trusted near someone's files, that
        // is the worst possible failure mode.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    /// <summary>A second start asked for the window: show this copy's (made now if only the notification area runs).</summary>
    private void ShowFromSecondStart(string? folder)
    {
        if (MainWindow is not DevStorage.App.MainWindow window)
        {
            FolderToMap = folder;   // read when the new window has loaded
            window = new MainWindow();
            Localizer.TranslateTree(window);
            MainWindow = window;
        }
        else if (folder is not null) window.MapFolder(folder);
        window.Show();
        window.WindowState = WindowState.Normal;
        window.Activate();
    }

    /// <summary>The Store copy's startup task cannot pass --background; Windows says how it started us instead.</summary>
    private static bool StartedAtSignInByStore()
    {
#if STORE
        if (!DevStorage.Core.StorePackage.IsPackaged) return false;
        try
        {
            return StoreActivation.Kind() == StoreActivation.StartupTaskKind;
        }
        catch (Exception ex) { AppLog.Error("Could not read how Windows started the app", ex); }
#endif
        return false;
    }

    private static void OnDispatcherUnhandledException(
        object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("Unhandled UI exception", e.Exception);

        MessageBox.Show(
            Localizer.T("Something went wrong and the last action was stopped.") + "\n\n" +
            $"{e.Exception.Message}\n\n" +
            // Must stay true: this dialog can appear mid-deletion, so it cannot
            // claim nothing changed. It says only what is always the case.
            Localizer.T("Scanning never changes your files. Changes happen only to items you ticked and confirmed.") + "\n\n" +
            Localizer.F("Details were written to: {0}", AppLog.LogPath),
            "Sparewise",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);

        // Handled: a failed scan should not take the window down with it.
        e.Handled = true;
    }

    private static void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        AppLog.Error("Unhandled background exception", e.ExceptionObject as Exception);
    }

    private static void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        AppLog.Error("Unobserved task exception", e.Exception);
        e.SetObserved();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Without this the tray icon lingers until something hovers over it.
        _monitor?.Dispose();
        _single?.Dispose();

        // A release downloaded in the background installs now, after this process has gone.
        ViewModels.MainViewModel.ApplyPendingUpdateOnExit();

        AppLog.Info("Exited");
        base.OnExit(e);
    }
}
