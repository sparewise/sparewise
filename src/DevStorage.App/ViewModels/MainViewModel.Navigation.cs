using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace DevStorage.App.ViewModels;

/// <summary>The window's sections, in the order the left navigation lists them.</summary>
public enum AppSection
{
    Home,
    Overview,
    DriveMap,
    Apps,
    WindowsExtras,
    FreeSpace,
    Reports,
    Settings
}

/// <summary>
/// Left navigation: one section at a time instead of one long page of panels.
/// The buttons that open a panel (Free space now, Reports, Settings) also move
/// to its section, so every way in lands in the same place.
/// </summary>
public sealed partial class MainViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SectionIndex), nameof(PageTitle), nameof(PageSubtitle), nameof(IsHomeSection), nameof(IsOverviewSection), nameof(IsDriveMapSection), nameof(IsAppsSection), nameof(IsSystemSection), nameof(IsFreeSpaceSection),
        nameof(IsReportsSection), nameof(IsSettingsSection), nameof(ShowForecastLine))]
    private AppSection _section = AppSection.Home;

    // The map's file list can be large (tens of MB on a full drive): kept only while the Drive map is open.
    // Home > Right now samples only while Home is open, and starts fresh when Home is opened again.
    partial void OnSectionChanged(AppSection value)
    {
        if (value != AppSection.DriveMap) ReleaseFileIndex();
        UpdateLive();
    }

    /// <summary>For the navigation list, which selects by position.</summary>
    public int SectionIndex
    {
        get => (int)Section;
        set
        {
            if (!Enum.IsDefined(typeof(AppSection), value) || value == (int)Section) return;
            Navigate((AppSection)value);
        }
    }

    /// <summary>What the last delete or shrink did, kept until dismissed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResultMessage))]
    [NotifyPropertyChangedFor(nameof(HasRateButton))]
    [NotifyPropertyChangedFor(nameof(HasOpenBinButton))]
    [NotifyPropertyChangedFor(nameof(HasLowSpaceOffer))]
    private string _resultMessage = "";

    public bool HasResultMessage => ResultMessage.Length > 0;

    /// <summary>What was cleared waits in the Recycle Bin: the drive only gains it once the bin is emptied.</summary>
    public bool HasOpenBinButton => HasResultMessage && _resultClearedBytes > 0;

    /// <summary>Offered once a clean-up worked, while nothing watches the drive between visits.</summary>
    public bool HasLowSpaceOffer => HasResultMessage && _resultFreedSpace && !_lowSpaceOfferUsed && !Startup.IsEnabled;

    private bool _lowSpaceOfferUsed;

    /// <summary>Windows' own Recycle Bin, where the person looks and empties it; Sparewise never empties it.</summary>
    [RelayCommand]
    private void OpenRecycleBin()
    {
        if (!StartProgram("explorer.exe", "shell:RecycleBinFolder")) StatusText = Localizer.F("Could not open {0}.", "shell:RecycleBinFolder");
    }

    /// <summary>
    /// "Warn me when space runs low": the same switch as Settings' "Start in the notification area when I sign in",
    /// whose copy warns when the drive runs low or will fill soon. Only ever on the person's click.
    /// </summary>
    [RelayCommand]
    private void WarnWhenLow()
    {
        _lowSpaceOfferUsed = true;
        if (Startup.Set(true) is { } note)
        {
            // The Store copy is switched on in Windows' own Startup apps page, which has just opened.
            StatusText = note;
        }
        else
        {
            StartAtSignIn = true;
            StatusText = Localizer.T("From your next sign-in, Sparewise warns you in the notification area when space runs low. Settings can turn it off.");
        }
        OnPropertyChanged(nameof(HasLowSpaceOffer));
    }

    /// <param name="clearedBytes">What went to the Recycle Bin, for the drive bar; 0 for none.</param>
    /// <param name="canPutBack">Everything waits in the undo window: the picture says it can be put back.</param>
    /// <param name="freedSpace">A clean-up or shrink, not another kind of result (an update): the Rate and warn offers follow it.</param>
    private void ShowResult(string message, long clearedBytes = 0, bool canPutBack = false, bool freedSpace = true)
    {
        _resultClearedBytes = clearedBytes;
        _resultCanPutBack = canPutBack;
        _resultFreedSpace = freedSpace;
        ResultMessage = message;
    }

    /// <summary>What the shown result put in the Recycle Bin, for the drive bar on the picture.</summary>
    private long _resultClearedBytes;
    private bool _resultCanPutBack;
    private bool _resultFreedSpace = true;

    [RelayCommand]
    private void DismissResult() => ResultMessage = "";

    /// <summary>Design previews only: the card as after a clean-up that put 12.4 GB in the Recycle Bin. Nothing is cleared.</summary>
    internal void ShowSampleResultForPreview() =>
        ShowResult(FreedSentence(12_400_000_000L) + " " + Localizer.T("The space comes back when the bin is emptied."), 12_400_000_000L);

    /// <summary>
    /// Saves the result as a picture to share. Made here and saved where the person
    /// chooses; it holds only the result sentence and the app's name.
    /// </summary>
    [RelayCommand]
    private void SaveResultCard()
    {
        if (ResultMessage.Length == 0) return;
        var path = _fileSaver.PickSavePath("freed-space.png");
        if (path is null) return;
        try
        {
            ResultCardImage.DriveBar? bar = null;
            if (_resultClearedBytes > 0 && ReadSystemDrive() is { TotalBytes: > 0 } drive)
            {
                int Percent(long free) => (int)Math.Round(100.0 * (drive.TotalBytes - free) / drive.TotalBytes);
                bar = new(drive.TotalBytes, drive.FreeBytes, _resultClearedBytes,
                    Localizer.F("Before: {0}% full  ·  after emptying the Recycle Bin: {1}% full", Percent(drive.FreeBytes),
                        Percent(Math.Min(drive.TotalBytes, drive.FreeBytes + _resultClearedBytes))));
            }
            System.IO.File.WriteAllBytes(path, ResultCardImage.RenderPng(ResultMessage,
                _resultCanPutBack ? Localizer.T("They are set aside first, so you can put them back from Free space now > Set aside.") : Localizer.T("Cleaned with Sparewise. I approved every change."), bar));
            StatusText = Localizer.F("Picture saved to {0}", path);
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            StatusText = Localizer.T("Could not save the picture there.");
        }
    }

    /// <summary>The open page's title and one line about it, shown at the top.</summary>
    public string PageTitle => Section switch
    {
        AppSection.Home => "Sparewise",
        AppSection.Overview => Localizer.T("What is using space"),
        AppSection.DriveMap => Localizer.T("Drive map"),
        AppSection.Apps => Localizer.T("Installed apps"),
        AppSection.WindowsExtras => Localizer.T("Windows extras"),
        AppSection.FreeSpace => Localizer.T("Free space now"),
        AppSection.Reports => Localizer.T("Reports"),
        _ => Localizer.T("Settings")
    };

    public string PageSubtitle => Section switch
    {
        AppSection.Home => Localizer.T("Keep your drive tidy. Nothing is removed without asking you."),
        AppSection.Overview => Localizer.T("Caches, AI models, containers and tools on this computer."),
        AppSection.DriveMap => Localizer.T("Every folder on a drive, by size. Find the biggest files, copies and similar photos."),
        AppSection.Apps => Localizer.T("Programs by size and last use, what starts at sign-in, and what uninstalled apps left behind."),
        AppSection.WindowsExtras => Localizer.T("Large Windows files, browser data and disk health, each with Windows' own way to reduce it."),
        AppSection.FreeSpace => Localizer.T("Shrink folders you have not used in a month, like a zip file. Nothing is deleted."),
        AppSection.Reports => Localizer.T("Models one by one, large downloads, what grew, Docker. Read-only."),
        _ => Localizer.T("Autopilot, what AI agents may do, and folders never to touch")
    };

    public bool IsHomeSection => Section == AppSection.Home;
    public bool IsOverviewSection => Section == AppSection.Overview;
    public bool IsDriveMapSection => Section == AppSection.DriveMap;
    public bool IsAppsSection => Section == AppSection.Apps;
    public bool IsSystemSection => Section == AppSection.WindowsExtras;
    public bool IsFreeSpaceSection => Section == AppSection.FreeSpace;
    public bool IsReportsSection => Section == AppSection.Reports;
    public bool IsSettingsSection => Section == AppSection.Settings;

    /// <summary>
    /// Moves to a section and fills it the first time: Settings reads the saved
    /// settings, Reports builds once there is something to report on. Free space
    /// now waits for the person to ask, because it samples folders.
    /// </summary>
    /// <summary>
    /// Pages fill themselves the first time they open, so none sits empty behind a
    /// button. Off by default so tests never read the machine or write the app
    /// list by accident; the window turns it on.
    /// </summary>
    public bool AutoLoadSections { get; set; }

    private async Task LoadAppsSectionAsync()
    {
        // Two separate lists that do not depend on each other: read together.
        await Task.WhenAll(ListAppsCommand.ExecuteAsync(null), ListStartupAppsCommand.ExecuteAsync(null));
    }

    public void Navigate(AppSection section)
    {
        // The status line speaks about the page in view: "Reports ready" is not left under Settings.
        if (section != Section && !IsScanning) StatusText = "";
        Section = section;
        if (section == AppSection.FreeSpace && AutoLoadSections) { LoadHeld(); FindWslDisks(); FindFolderMovesAsync().Forget("Folder moves"); }

        switch (section)
        {
            case AppSection.Apps when AutoLoadSections && AppRows.Count == 0 && !IsListingApps:
                LoadAppsSectionAsync().Forget("Installed apps");
                break;
            case AppSection.WindowsExtras when AutoLoadSections && SystemRows.Count == 0 && !IsCheckingSystem:
                CheckSystemCommand.ExecuteAsync(null).Forget("Windows extras check");
                break;
            case AppSection.DriveMap:
                LoadMapDrives();
                if (AutoLoadSections) ShowLastMapAsync().Forget("Last drive map");   // the last map at once, whatever the account's rights
                break;
            case AppSection.Settings when !ShowSettings:
                OpenSettingsCommand.Execute(null);
                break;
            case AppSection.Reports when !ShowReports && ShowReportsCommand.CanExecute(null):
                ShowReportsCommand.Execute(null);
                break;
            case AppSection.FreeSpace when !ShowCompressPanel:
                CompressSummary = HasScanned
                    ? Localizer.T("Choose Free space now to find folders you have not used in a month that would shrink. Nothing is deleted.")
                    : Localizer.T("Scan first, then choose Free space now to find folders to shrink. Nothing is deleted.");
                ShowCompressPanel = true;
                break;
        }
    }
}
