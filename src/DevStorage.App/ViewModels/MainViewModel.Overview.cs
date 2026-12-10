using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Models;
using DevStorage.Core.Reporting;

namespace DevStorage.App.ViewModels;

/// <summary>One tile of the storage map, in the window's own units.</summary>
public sealed record MapTileViewModel
{
    public required string LocationId { get; init; }
    public required string Name { get; init; }
    public required string Size { get; init; }
    public required double X { get; init; }
    public required double Y { get; init; }
    public required double Width { get; init; }
    public required double Height { get; init; }
    public required string Colour { get; init; }
    public required bool CanDelete { get; init; }

    /// <summary>Names only fit on tiles big enough to read; the tooltip always has them.</summary>
    public bool ShowLabel => Width >= 72 && Height >= 34;

    /// <summary>Smaller tiles still say how big they are; the name is in the tooltip.</summary>
    public bool ShowSizeOnly => !ShowLabel && Width >= 44 && Height >= 20;

    public string ToolTip => $"{Name}: {Size}. " +
        (CanDelete ? Localizer.T("Rebuilds by itself.") : Localizer.T("Remove it through the tool that made it."));
}

/// <summary>
/// The top of the window: the one answer (how much can be cleared safely) and a
/// storage map of every row found. Both follow the rows as they change, so they
/// fill in while a scan runs and stay right after a delete.
/// </summary>
public sealed partial class MainViewModel
{
    // Green only for what the delete rules allow; the rest by kind. Colour is never
    // the only signal: every tile's tooltip and the legend say the same in words.
    // Bright tiles with dark labels: the labels pass WCAG AA (4.5:1) on every tile,
    // and every tile stands out from the dark card (3:1). AccessibilityTests checks both.
    private const string SafeColour = "#FF5CC98A";

    private static string KindColour(string category) => category switch
    {
        nameof(ArtifactCategory.AiModels) => "#FFA992EC",
        nameof(ArtifactCategory.Containers) => "#FF6AAFEA",
        nameof(ArtifactCategory.IdeCache) => "#FFE3B25C",
        nameof(ArtifactCategory.ProjectArtifact) => "#FFE68A8A",
        _ => "#FFA5AEBB"
    };

    [ObservableProperty] private string _heroHeadline = "";
    [ObservableProperty] private string _heroDetail = "";
    [ObservableProperty] private double _heroSafePercent;
    [ObservableProperty] private bool _hasOverview;

    public ObservableCollection<MapTileViewModel> MapTiles { get; } = [];

    /// <summary>The size the window last gave the map; the layout follows it.</summary>
    private (double Width, double Height) _mapSize = (0, 0);

    /// <summary>Called by the window when the map area changes size.</summary>
    public void SetMapSize(double width, double height)
    {
        if (Math.Abs(width - _mapSize.Width) < 1 && Math.Abs(height - _mapSize.Height) < 1) return;
        _mapSize = (width, height);
        RefreshOverview();
    }

    private void RefreshOverview()
    {
        RefreshHome();
        var rows = Rows.ToList();
        HasOverview = rows.Count > 0;
        OnPropertyChanged(nameof(HasSafeToClean));

        var largest = rows.Count > 0 ? rows.Max(r => r.SizeBytes) : 0;
        foreach (var row in rows) row.SizeShare = largest > 0 ? row.SizeBytes * 100.0 / largest : 0;

        // Rows keep their full sizes; the total counts a folder listed inside another (Chocolatey inside Temp) once.
        var own = NestedSizes.Exclusive(rows.Select(r => (r.ResolvedPath, r.SizeBytes)).ToList());
        var hero = HeroSummary.Build(rows.Select((r, i) => (own[i], r.CanDelete)));
        var (headline, detail) = Localizer.Language == "en" ? (hero.Headline, hero.Detail) : TranslatedHero(hero);
        HeroHeadline = rows.Count > 0 ? headline : "";
        HeroDetail = rows.Count > 0 ? detail : "";
        HeroSafePercent = hero.SafeFraction * 100;

        MapTiles.Clear();
        if (rows.Count == 0 || _mapSize.Width <= 0 || _mapSize.Height <= 0) return;

        var byId = rows.GroupBy(r => r.LocationId).ToDictionary(g => g.Key, g => g.First());
        const double gap = 2;   // a hairline between tiles, so neighbours read as separate

        foreach (var tile in Treemap.Layout(byId.Values.Select(r => (r.LocationId, r.SizeBytes)), _mapSize.Width, _mapSize.Height))
        {
            var row = byId[tile.Id];
            MapTiles.Add(new MapTileViewModel
            {
                LocationId = row.LocationId,
                Name = row.DisplayName,
                Size = row.Size,
                X = tile.X,
                Y = tile.Y,
                Width = Math.Max(1, tile.Width - gap),
                Height = Math.Max(1, tile.Height - gap),
                Colour = row.CanDelete ? SafeColour : KindColour(row.Category),
                CanDelete = row.CanDelete
            });
        }
    }

    /// <summary>
    /// The summary card in the chosen language, from the same numbers. English keeps
    /// the engine's own wording (with its singular and plural forms).
    /// </summary>
    private static (string Headline, string Detail) TranslatedHero(HeroSummary hero) =>
        hero.TotalBytes == 0
            ? (Localizer.T("Nothing found"), Localizer.F("None of the caches and tools this app knows about are here. {0} and {1} still show what fills the drive.", Localizer.T("Windows extras"), Localizer.T("Drive map")))
            : hero.SafeCount == 0
                ? (Localizer.T("Nothing here rebuilds by itself"),
                   Localizer.F("{0} found, all of it things you would have to download or set up again by hand. Open a row to see how to remove it properly.",
                       LocationRowViewModel.FormatSize(hero.TotalBytes)))
                : (Localizer.F("You can free {0}", LocationRowViewModel.FormatSize(hero.SafeBytes)),
                   Localizer.F("Caches that rebuild by themselves when needed: {0}, out of {1} found. Tick them below and choose Move to Recycle Bin, so the space comes back when you empty it.",
                       hero.SafeCount, LocationRowViewModel.FormatSize(hero.TotalBytes)));

    /// <summary>The row the map asked to show; the window scrolls to it.</summary>
    [ObservableProperty] private LocationRowViewModel? _focusedRow;

    [RelayCommand]
    private void ShowMapTile(string? locationId)
    {
        var row = Rows.FirstOrDefault(r => r.LocationId == locationId);
        if (row is null) return;

        Section = AppSection.Overview;
        row.IsExpanded = true;
        FocusedRow = null;   // so choosing the same tile again still scrolls to it
        FocusedRow = row;
    }
}

/// <summary>
/// One click for everything that rebuilds by itself, the one-button clean people
/// expect from CleanMyMac, CCleaner or PC Manager. It is the same delete as
/// ticking each row: the same confirmation listing what goes, the Recycle Bin,
/// and the engine re-checking every path. Declining puts the ticks back as they were.
/// </summary>
public sealed partial class MainViewModel
{
    public bool HasSafeToClean => Rows.Any(r => r.CanDelete);

    [RelayCommand(CanExecute = nameof(CanScan))]
    private async Task CleanAllSafeAsync()
    {
        var before = Rows.ToDictionary(r => r, r => r.IsSelected);
        foreach (var row in Rows) row.IsSelected = row.CanDelete;

        await DeleteSelectedAsync();

        // Declined (or nothing moved): leave the rows as the person had them.
        foreach (var (row, wasSelected) in before)
            if (Rows.Contains(row)) row.IsSelected = wasSelected;
    }
}
