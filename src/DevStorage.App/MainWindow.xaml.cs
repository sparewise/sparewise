using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using DevStorage.App.ViewModels;

namespace DevStorage.App;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    private readonly MainViewModel _viewModel;

    /// <summary>Opens the drive map on a folder (a second start from File Explorer's "Map with Sparewise").</summary>
    public void MapFolder(string folder) => _viewModel.MapFolderFromExplorerAsync(folder).Forget("Map from Explorer");

    public MainWindow()
    {
        // The person's saved preferences (four small files) are read while the visual tree below is being built,
        // and applied before anything that depends on them runs. The window never waits on the disk to appear.
        var data = DevStorage.Core.AppPaths.DataDirectory;
        var startupPreferences = Task.Run(() => MainViewModel.ReadStartupPreferences(
            System.IO.Path.Combine(data, "view.json"),
            System.IO.Path.Combine(data, "updates.json"),
            System.IO.Path.Combine(data, "intro.json"),
            DevStorage.Core.Engine.QuitClean.SettingPath));

        var built = System.Diagnostics.Stopwatch.StartNew();
        InitializeComponent();
        var xamlMs = built.ElapsedMilliseconds;

        // Arabic and Urdu read right to left: the whole window mirrors.
        FlowDirection = Localizer.IsRightToLeft ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;

        // Windows' "Animation effects" switch (Settings > Accessibility > Visual
        // effects). When it is off, sections appear without fading.
        if (!SystemParameters.ClientAreaAnimation)
            Resources["SectionFade"] = new Style(typeof(FrameworkElement));

        built.Restart();
        _viewModel = new MainViewModel();
        // Where a slow start goes: building the window, or the view model reading the disk.
        DevStorage.Core.Diagnostics.AppLog.Info($"Window built in {xamlMs} ms, view model in {built.ElapsedMilliseconds} ms");
        _viewModel.AutoLoadSections = true;
        _viewModel.MinimumRowBytes = 1L << 20;   // rows of a few kilobytes free nothing worth a line
        _viewModel.PropertyChanged += OnViewModelChanged;
        DataContext = _viewModel;
        AddHandler(ScrollViewer.PreviewMouseWheelEvent, new MouseWheelEventHandler((s, e) =>
        {
            // The innermost ScrollViewer under the mouse decides; class-wide handlers would also catch the page itself.
            if (e.OriginalSource is DependencyObject o && FindInnerScrollViewer(o) is { } inner && FindParentScrollViewer(inner) is not null)
                PassWheelAtEnd(inner, e);
        }), handledEventsToo: false);

        // A bug report that does not say which build it came from is a guess.
        // In Arabic and Urdu the window flows right to left, which reversed the brackets in "Sparewise (test build)";
        // left-to-right embedding marks keep the English title in its own order (the title bar ignores isolates).
        Title = Localizer.IsRightToLeft ? "‪" + AppInfo.WindowTitle + "‬‎" : AppInfo.WindowTitle;

        Loaded += async (_, _) =>
        {
            // Normally finished long before the window is laid out, so this applies them before the first frame;
            // on a slow disk the window appears with defaults and takes the saved settings a moment later.
            _viewModel.ApplyStartupPreferences(await startupPreferences);

            // Opened from File Explorer's "Map with Sparewise": go straight to that folder's map.
            if (App.FolderToMap is { } folderToMap) _viewModel.MapFolderFromExplorerAsync(folderToMap).Forget("Map from Explorer");

            // The title bar's buttons come without names, so a screen reader says only "button".
            NameTitleBarButtons(this);

            // Why the PC may feel slow and This week need no new scan: show them as soon as the window opens.
            _viewModel.LoadSlowAsync().Forget("Why slow card");
            _viewModel.LoadWeekAsync().Forget("This week card");

            // Plans an agent made and could not apply alone wait on Home for Approve or Dismiss. Read off the
            // window's thread like on every return to the window: the audit log it checks only grows.
            _viewModel.RefreshPendingPlansAsync().Forget("Pending plans");
            Activated += (_, _) => _viewModel.RefreshPendingPlansAsync().Forget("Pending plans");

            // How much of each package cache sits unread takes a few seconds to measure and both Home and Reports ask
            // for it: measured once in the background after the window has settled, so neither waits for it later.
            Task.Delay(TimeSpan.FromSeconds(15)).ContinueWith(_ => MainViewModel.KeptCacheAges(), TaskScheduler.Default).Forget("Cache ages warm-up");

            // A new user: the read-only full check starts by itself, once ever.
            _viewModel.StartFirstCheckIfNewAsync().Forget("First check");

            // Updates come by themselves unless turned off in Settings: downloaded now, installed when the app closes.
            // An organization's policy of "updates off" stops the check before it starts (AppUpdates.Enabled checks it too).
            if (AppUpdates.Enabled) _viewModel.AutoUpdateInBackgroundAsync().Forget("Automatic update");
        };

        // How long the window took to appear, for bug reports about slow starts (first frame drawn after the process began).
        ContentRendered += (_, _) =>
            DevStorage.Core.Diagnostics.AppLog.Info($"Window drawn {(DateTime.Now - System.Diagnostics.Process.GetCurrentProcess().StartTime).TotalMilliseconds:0} ms after start");
        // A short window (a 1366x768 laptop) left the list one row tall under the map: there the map gets slimmer
        // and its key steps aside, so the rows, which are what people act on, keep room.
        SizeChanged += (_, e) => { FitMapToHeight(e.NewSize.Height); FitToWidth(e.NewSize.Width); };

        // A window left open for days still checks once a day (the check itself skips until 20 hours have passed).
        var updateTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromHours(4) };
        updateTimer.Tick += (_, _) => { if (AppUpdates.Enabled) _viewModel.AutoUpdateInBackgroundAsync().Forget("Automatic update"); };
        updateTimer.Start();
        Closed += (_, _) => updateTimer.Stop();

        // Windows' Text size and contrast theme, now and whenever they change.
        TextScale.Apply(this);
        HighContrast.Apply(this);
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        Closed += (_, _) => Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        // Light or dark chosen in Settings: the warning colours follow (HighContrast.Apply darkens them on light).
        Wpf.Ui.Appearance.ApplicationThemeManager.Changed += OnThemeChanged;
        Closed += (_, _) => Wpf.Ui.Appearance.ApplicationThemeManager.Changed -= OnThemeChanged;
    }

    private void OnThemeChanged(Wpf.Ui.Appearance.ApplicationTheme theme, System.Windows.Media.Color accent) =>
        Dispatcher.BeginInvoke(() => HighContrast.Apply(this));

    private void OnUserPreferenceChanged(object sender, Microsoft.Win32.UserPreferenceChangedEventArgs e) =>
        Dispatcher.BeginInvoke(() => { TextScale.Apply(this); HighContrast.Apply(this); });

    static MainWindow()
    {
        // An expandable row's own toggle takes the focus but not the row's name: give it the row's.
        EventManager.RegisterClassHandler(typeof(System.Windows.Controls.Expander), LoadedEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is not System.Windows.Controls.Expander expander) return;
            expander.ApplyTemplate();
            if (expander.Template?.FindName("ExpanderToggleButton", expander) is FrameworkElement toggle)
                toggle.SetBinding(System.Windows.Automation.AutomationProperties.NameProperty,
                    new System.Windows.Data.Binding { Source = expander, Path = new PropertyPath(System.Windows.Automation.AutomationProperties.NameProperty) });
        }));
    }

    private static void NameTitleBarButtons(DependencyObject root)
    {
        var names = new Dictionary<string, string>
        {
            ["TitleBarMinimizeButton"] = Localizer.T("Minimize"),
            ["TitleBarMaximizeButton"] = Localizer.T("Maximize"),
            ["TitleBarCloseButton"] = Localizer.T("Close")
        };
        var stack = new Stack<DependencyObject>([root]);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            if (d is FrameworkElement f && names.TryGetValue(System.Windows.Automation.AutomationProperties.GetAutomationId(f) is { Length: > 0 } id ? id : f.Name, out var name))
                System.Windows.Automation.AutomationProperties.SetName(f, name);
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
                stack.Push(System.Windows.Media.VisualTreeHelper.GetChild(d, i));
        }
    }

    /// <summary>The map is laid out for the space it actually has.</summary>
    /// <summary>The Share buttons open their menu on a plain click, under the button.</summary>
    private void OpenShareMenu(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { ContextMenu: { } menu } button)
        {
            menu.PlacementTarget = button;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.DataContext = button.DataContext;
            menu.IsOpen = true;
        }
    }

    /// <summary>Below this window height the map is slimmer and its key hidden.</summary>
    public const double ShortWindowHeight = 820;

    private void FitMapToHeight(double windowHeight)
    {
        var isShort = windowHeight < ShortWindowHeight;
        StorageMap.Height = isShort ? 52 : 100;
        StorageMapLegend.Visibility = isShort ? Visibility.Collapsed : Visibility.Visible;
        // The explanation under the headline keeps one line (the whole text is its tooltip).
        HeroDetailLine.TextWrapping = isShort ? TextWrapping.NoWrap : TextWrapping.Wrap;
        HeroDetailLine.TextTrimming = isShort ? TextTrimming.CharacterEllipsis : TextTrimming.None;
        // Settings keeps Save in view below the settings; on a short window (a 1366x768 laptop at 150 %, about
        // 900x500) its explanation took the whole height and the settings above could not be reached. Two lines
        // there, the whole text in its tooltip; very short windows tighten the margin too.
        SettingsExplanationLine.MaxHeight = isShort ? 2 * SettingsExplanationLine.FontSize * 1.4 : double.PositiveInfinity;
        SettingsExplanationLine.Margin = new Thickness(0, windowHeight < 650 ? 4 : 16, 0, 0);
        // Under 650 pixels even two lines leave the settings no room: the explanation steps aside (it stays the
        // tooltip of the line and is read out by screen readers through the Save button's help text).
        SettingsExplanationLine.Visibility = windowHeight < 650 ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Below this window width the Home ring is drawn smaller, so the summary beside it is not squeezed.</summary>
    public const double NarrowWindowWidth = 1200;

    /// <summary>Below this width (after Windows' text size) the Home side cards go under the drive card instead of beside it.</summary>
    public const double StackHomeBelowWidth = 1000;

    private void FitToWidth(double windowWidth)
    {
        // Windows' Text size scales the whole window (TextScale), so 1440 pixels at 200 % have the room of 720:
        // measured that way, the fixed 340-pixel column beside the drive card left the chart key one letter wide.
        var room = windowWidth / (TextScale.Read() / 100.0);
        DriveRingBox.Width = DriveRingBox.Height = room < NarrowWindowWidth ? 176 : 220;

        var stack = room < StackHomeBelowWidth;
        System.Windows.Controls.Grid.SetRow(HomeSideCards, stack ? 1 : 0);
        System.Windows.Controls.Grid.SetColumn(HomeSideCards, stack ? 0 : 2);
        HomeSideCards.Margin = new Thickness(0, stack ? 12 : 0, 0, 0);
        HomeOverviewGrid.ColumnDefinitions[1].Width = new GridLength(stack ? 0 : 12);
        HomeOverviewGrid.ColumnDefinitions[2].Width = new GridLength(stack ? 0 : 340);
    }

    private void StorageMap_SizeChanged(object sender, SizeChangedEventArgs e) =>
        _viewModel.SetMapSize(e.NewSize.Width, e.NewSize.Height);

    private void DriveMap_SizeChanged(object sender, SizeChangedEventArgs e) =>
        _viewModel.SetDriveMapSize(e.NewSize.Width, e.NewSize.Height);

    private void FileTypesBar_SizeChanged(object sender, SizeChangedEventArgs e) =>
        _viewModel.SetFileTypesBarWidth(e.NewSize.Width);

    /// <summary>A map tile was chosen: bring its row into view.</summary>
    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        // Drive map: the results of "Find in this folder" are laid out below the map and the folder list, off-screen on
        // most windows, so a button looked as if it did nothing (owner report 2026-10-16). When one starts, its
        // status line (and the list under it) is scrolled into view.
        if (DriveMapResultFor(e.PropertyName) is { } automationId && IsBusy(e.PropertyName!))
        {
            Dispatcher.BeginInvoke(() => FindByAutomationId(this, automationId)?.BringIntoView(), System.Windows.Threading.DispatcherPriority.Loaded);
            return;
        }

        if (e.PropertyName != nameof(MainViewModel.FocusedRow) || _viewModel.FocusedRow is not { } row) return;

        ResultsList.SelectedItem = row;
        ResultsList.ScrollIntoView(row);
    }

    /// <summary>The status line each drive-map search writes to, by the flag that says it is running.</summary>
    internal static string? DriveMapResultFor(string? property) => property switch
    {
        nameof(MainViewModel.IsFindingDuplicatesHere) or nameof(MainViewModel.IsFindingSimilarPhotos) => "DuplicatesHereStatusText",
        nameof(MainViewModel.IsFindingLargeFiles) => "LargeFilesStatusText",
        nameof(MainViewModel.IsFindingTidy) => "TidyStatusText",
        nameof(MainViewModel.IsSearchingFiles) => "FileSearchStatusText",
        nameof(MainViewModel.IsCountingFileTypes) => "FileTypesStatusText",
        _ => null
    };

    private bool IsBusy(string property) => _viewModel.GetType().GetProperty(property)?.GetValue(_viewModel) is true;

    private static FrameworkElement? FindByAutomationId(DependencyObject root, string id)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement fe && System.Windows.Automation.AutomationProperties.GetAutomationId(fe) == id) return fe;
            if (FindByAutomationId(child, id) is { } found) return found;
        }
        return null;
    }

    /// <summary>
    /// A list inside the scrolling page (the drive map's folders, search results, duplicates) kept the mouse wheel even
    /// at its top or bottom, so the page hardly moved. At its end the wheel goes on to the page around it.
    /// </summary>
    private static void PassWheelAtEnd(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not ScrollViewer inner) return;
        var atTop = e.Delta > 0 && inner.VerticalOffset <= 0;
        var atBottom = e.Delta < 0 && inner.VerticalOffset >= inner.ScrollableHeight;
        if (!(atTop || atBottom) && inner.ScrollableHeight > 0) return;
        if (FindParentScrollViewer(inner) is not { } outer) return;
        e.Handled = true;
        outer.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = inner });
    }

    private static ScrollViewer? FindInnerScrollViewer(DependencyObject source)
    {
        for (var p = source; p is not null; p = p is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(p) : LogicalTreeHelper.GetParent(p))
            if (p is ScrollViewer sv) return sv;
        return null;
    }

    private static ScrollViewer? FindParentScrollViewer(DependencyObject child)
    {
        for (var p = VisualTreeHelper.GetParent(child); p is not null; p = VisualTreeHelper.GetParent(p))
            if (p is ScrollViewer sv) return sv;
        return null;
    }
}
