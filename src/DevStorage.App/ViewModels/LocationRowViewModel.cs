using CommunityToolkit.Mvvm.ComponentModel;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Locations;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.App.ViewModels;

/// <summary>One row in the results list.</summary>
public sealed partial class LocationRowViewModel : ObservableObject
{
    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => AccessibleName;

    private readonly ScanResult _result;
    private readonly CleanupSuggestion? _suggestion;

    [ObservableProperty]
    private bool _isExpanded;

    private readonly LastAccessAvailability _availability;

    public LocationRowViewModel(
        ScanResult result, ArtifactLocation location,
        LastAccessAvailability availability = LastAccessAvailability.Unknown,
        DevStorage.Core.Engine.Policy? neverTouch = null)
    {
        _result = result;
        _availability = availability;
        _suggestion = CleanupCommandBuilder.For(location, result.ResolvedPath);
        _hasOwnCleanupCommand = !string.IsNullOrWhiteSpace(location.CleanupCommand);
        DocsUrl = location.DocsUrl;

        // Exactly one of the two, never both: a checkbox for caches that rebuild
        // by themselves, an uninstall route for anything that has one.
        var verdict = CleanupSafety.Evaluate(location, result.ResolvedPath);

        // A folder the person asked never to touch (in Settings, or their organization did) is shown, never offered:
        // the engine would skip it anyway, and a tick box that then "could not be removed" only confuses.
        IsProtected = verdict.CanDelete && neverTouch is not null && DevStorage.Core.Engine.Planner.IsExcluded(result.ResolvedPath, neverTouch);
        CanDelete = verdict.CanDelete && !IsProtected;
        DeleteReason = IsProtected ? "You asked for this folder never to be touched." : verdict.Reason;
        UninstallRoute = CanDelete || IsProtected ? null : UninstallRoutes.For(location.Id);
    }

    /// <summary>A cache inside (or holding) one of the person's never-touch folders.</summary>
    public bool IsProtected { get; }

    /// <summary>True only for a cache that rebuilds by itself.</summary>
    public bool CanDelete { get; }

    /// <summary>For the outlined chip shown instead of the green one.</summary>
    public bool CannotDelete => !CanDelete;

    public string DeleteReason { get; }

    /// <summary>How to remove this properly, when deleting is not the answer.</summary>
    private readonly bool _hasOwnCleanupCommand;

    public string? UninstallRoute { get; }

    public bool HasUninstallRoute => UninstallRoute is not null;

    /// <summary>Ticked by the user. Nothing is ever ticked by default.</summary>
    [ObservableProperty]
    private bool _isSelected;

    public string DisplayName => NameFor(_result.LocationId, _result.DisplayName);

    /// <summary>A location's name in the reader's language; for any other list that shows locations too.</summary>
    public static string NameFor(string locationId, string displayName) => DevStorage.Core.Locations.ChromiumAppCacheProvider.KindOf(locationId) switch
    {
        // Caches found in any Chromium-based app: the app's own name, then what kind of cache it is.
        null => Localizer.T(displayName),
        "web" => Localizer.F("{0}: web cache", displayName),
        "code" => Localizer.F("{0}: code cache", displayName),
        "graphics" => Localizer.F("{0}: graphics cache", displayName),
        "sitedata" => Localizer.F("{0}: offline website data", displayName),
        "updates" => Localizer.F("{0}: downloaded updates", displayName),
        "crashes" => Localizer.F("{0}: crash reports", displayName),
        _ => Localizer.F("{0}: shader cache", displayName)
    };
    public string Category => _result.Category.ToString();
    public DevStorage.Core.Models.ArtifactCategory CategoryKind => _result.Category;

    /// <summary>Icon and colour for the row, matching the drive ring on Home.</summary>
    public Wpf.Ui.Controls.SymbolRegular CategoryIcon => _result.Category switch
    {
        DevStorage.Core.Models.ArtifactCategory.AiModels => Wpf.Ui.Controls.SymbolRegular.BrainCircuit24,
        DevStorage.Core.Models.ArtifactCategory.Containers => Wpf.Ui.Controls.SymbolRegular.Storage24,
        DevStorage.Core.Models.ArtifactCategory.IdeCache => Wpf.Ui.Controls.SymbolRegular.Code24,
        DevStorage.Core.Models.ArtifactCategory.ProjectArtifact => Wpf.Ui.Controls.SymbolRegular.FolderOpen24,
        _ => Wpf.Ui.Controls.SymbolRegular.Archive24
    };

    public string CategoryColour => CanDelete ? "#FF5CC98A" : _result.Category switch
    {
        DevStorage.Core.Models.ArtifactCategory.AiModels => "#FFA992EC",
        DevStorage.Core.Models.ArtifactCategory.Containers => "#FF6AAFEA",
        DevStorage.Core.Models.ArtifactCategory.IdeCache or DevStorage.Core.Models.ArtifactCategory.ProjectArtifact => "#FFE3B25C",
        _ => "#FFE68A8A"
    };
    public string ResolvedPath => _result.ResolvedPath;
    private int FileCountForWords => (int)Math.Min(int.MaxValue, _result.FileCount);
    public string FileCount => Localizer.N(FileCountForWords, "{0:N0} file", "{0:N0} files");
    public string? ErrorNote => _result.DeniedDirectories > 0
        ? Localizer.N(_result.DeniedDirectories, "{0} folder could not be read, so the real size is larger.", "{0} folders could not be read, so the real size is larger.")
        : _result.ErrorNote;
    public string? DocsUrl { get; }

    public string LocationId => _result.LocationId;
    public long SizeBytes => _result.SizeBytes;

    /// <summary>"at least" when part of the folder could not be read: the number shown is a lower bound.</summary>
    public string Size => _result.DeniedDirectories > 0 ? Localizer.F("at least {0}", FormatSize(_result.SizeBytes)) : FormatSize(_result.SizeBytes);

    /// <summary>
    /// What a screen reader says for the row: the header is several text blocks,
    /// which it would otherwise not read as the row's name.
    /// </summary>
    public string AccessibleName =>
        $"{DisplayName}, {Size}, {LastUsed}. " + (CanDelete ? Localizer.T("Rebuilds by itself.") : Localizer.T("Remove it through the tool that made it."));

    /// <summary>
    /// A neutral statement of fact, never a recommendation (MILESTONE-1.md §7).
    /// "used 8 months ago", never "safe to delete".
    /// </summary>
    public string LastUsed => Localizer.Language == "en"
        ? LastAccessTracking.DescribeUsage(_result.LastAccessUtc, _result.LastWriteUtc, _availability, DateTime.UtcNow, _result.LargestFileAccessUtc)
        : LastUsedUtc is { } at
            ? (LastAccessTracking.EffectiveTimestamp(_result.LastAccessUtc, _result.LastWriteUtc, _availability, _result.LargestFileAccessUtc).IsUsage
                ? Localizer.F("used {0}", Ago(DateTime.UtcNow - at))
                : Localizer.F("modified {0}", Ago(DateTime.UtcNow - at)))
            : "";

    private static string Ago(TimeSpan since) => since.TotalDays switch
    {
        < 0 => Localizer.T("just now"),
        < 1 => Localizer.T("today"),
        < 2 => Localizer.T("yesterday"),
        < 30 => Localizer.F("{0} days ago", (int)since.TotalDays),
        < 60 => Localizer.T("a month ago"),
        < 365 => Localizer.N((int)(since.TotalDays / 30), "{0} month ago", "{0} months ago"),
        < 730 => Localizer.T("a year ago"),
        _ => Localizer.N((int)(since.TotalDays / 365), "{0} year ago", "{0} years ago")
    };

    /// <summary>The instant <see cref="LastUsed"/> describes, for sorting.</summary>
    public DateTime? LastUsedUtc => LastAccessTracking.EffectiveTimestamp(
        _result.LastAccessUtc, _result.LastWriteUtc, _availability,
        _result.LargestFileAccessUtc).When;

    public string? CleanupCommand => _suggestion?.Command;
    public string CleanupExplanation => _suggestion is null
        ? Localizer.T("There is no cleanup command for this location.")
        : _hasOwnCleanupCommand
            ? Localizer.F("{0}: the tool's own cleanup command.", DisplayName)
            : Localizer.F("{0} is a cache and is rebuilt automatically on next use.", DisplayName);
    public bool HasCleanupCommand => _suggestion is not null;

    /// <summary>Windows' temporary files: cleaned by the app's own junk clean (files untouched for a week), not a command.</summary>
    public bool IsTemporaryFiles => _result.LocationId == "windows-temp";

    /// <summary>A command is offered only where the app cannot do it itself: it deletes caches directly and cleans temporary files.</summary>
    public bool ShowCleanupCommand => HasCleanupCommand && !CanDelete && !IsTemporaryFiles;

    /// <summary>Whether the tool cleans up after itself, where that is documented. Empty otherwise.</summary>
    public string SelfCleaningText => DevStorage.Core.Locations.SelfCleaningTable.For(_result.LocationId) is { } s
        ? s.Status switch
        {
            DevStorage.Core.Locations.SelfCleaningStatus.NeverCleans => Localizer.T("Never cleans itself") + ": ",
            DevStorage.Core.Locations.SelfCleaningStatus.Partly => Localizer.T("Partly cleans itself") + ": ",
            _ => Localizer.T("Cleans itself") + ": "
        } + Localizer.T(s.Detail)
        : "";

    public bool HasSelfCleaningText => SelfCleaningText.Length > 0;

    /// <summary>The first chip: whether ticking and deleting is allowed, in words.</summary>
    public string SafetyChip => IsProtected ? Localizer.T("You chose never to touch it")
        : CanDelete ? Localizer.T("Rebuilds itself")
        : _result.LocationId is "recycle-bin" or "trash" or "downloads" ? Localizer.T("Your files")
        : IsTemporaryFiles ? Localizer.T("Old ones can be cleaned")
        : Localizer.T("Remove with its app");

    public string SafetyChipBackground => HighContrast.IsOn ? HighContrast.BackgroundColour : CanDelete ? "#FF5CC98A" : "#00000000";
    public string SafetyChipForeground => HighContrast.IsOn ? HighContrast.TextColour : CanDelete ? "#FF141414" : "#FF5F5F6B";

    /// <summary>The second chip, only where the tool's own behaviour is documented.</summary>
    public string SelfCleaningChip => DevStorage.Core.Locations.SelfCleaningTable.For(_result.LocationId)?.Status switch
    {
        DevStorage.Core.Locations.SelfCleaningStatus.CleansItself => Localizer.T("Cleans itself"),
        DevStorage.Core.Locations.SelfCleaningStatus.NeverCleans => Localizer.T("Never cleans itself"),
        DevStorage.Core.Locations.SelfCleaningStatus.Partly => Localizer.T("Partly cleans itself"),
        _ => ""
    };

    public bool HasSelfCleaningChip => SelfCleaningChip.Length > 0;

    /// <summary>Size as a share of the largest row, 0 to 100, for the bar under the name.</summary>
    [ObservableProperty]
    private double _sizeShare;

    public static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        var unit = 0;
        // From 1,000 up the next unit: "1021.1 MB" beside "1.0 GB" read as two different sizes.
        while (value >= 1000 && unit < units.Length - 1) { value /= 1024; unit++; }
        // Whole bytes have no tenths: "808 B", not "808.0 B".
        return unit == 0 ? $"{bytes} B" : $"{value:F1} {units[unit]}";
    }
}
