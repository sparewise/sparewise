using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Analysis;

namespace DevStorage.App.ViewModels;

/// <summary>One game on the Installed apps page.</summary>
public sealed record GameRowViewModel(string Name, string Detail, string Size, string? Route, string RemoveLabel)
{
    public bool HasRoute => Route is not null;

    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => Name + ", " + Size;
}

/// <summary>
/// Steam, Epic Games and Xbox games, listed with Installed apps. Each is removed with its own
/// launcher (Steam's uninstall link, the Xbox app's page); the app never deletes a game folder,
/// because the launcher would then still think the game is installed.
/// </summary>
public sealed partial class MainViewModel
{
    public ObservableCollection<GameRowViewModel> GameRows { get; } = [];
    [ObservableProperty] private string _gamesStatus = "";

    /// <summary>Where games are looked for. Replaceable for tests.</summary>
    public Func<IReadOnlyList<InstalledGame>> ListGames { get; init; } = () => GameLibraries.Find();

    private async Task FindGamesAsync()
    {
        var games = await Task.Run(ListGames);
        GameRows.Clear();
        foreach (var g in games)
        {
            var store = g.Store switch { GameStore.Steam => "Steam", GameStore.Epic => "Epic Games", _ => "Xbox" };
            var played = g.LastPlayedUtc is { } p ? Localizer.F("played {0}", Ago((DateTime.UtcNow - p).TotalDays)) : null;
            GameRows.Add(new GameRowViewModel(g.Name, played is null ? store : store + " · " + played,
                LocationRowViewModel.FormatSize(g.Bytes), g.RemoveRoute,
                g.RemoveRoute is null ? Localizer.F("Remove it in {0}", g.RemoveHow) : Localizer.F("Remove with {0}", g.RemoveHow)));
        }
        GamesStatus = games.Count == 0
            ? ""
            : Localizer.N(games.Count, "{0} game takes {1}. Remove one with its own launcher, so it knows the game is gone.",
                "{0} games take {1}. Remove them with their own launcher, so it knows the game is gone.",
                LocationRowViewModel.FormatSize(games.Sum(g => g.Bytes)));
    }

    /// <summary>Opens the launcher's own uninstall: only Steam's uninstall link or the Xbox app's settings page.</summary>
    [RelayCommand]
    private void RemoveGame(string? route)
    {
        if (route is null) return;
        if (!(route.StartsWith("steam://uninstall/", StringComparison.Ordinal) || route == "ms-settings:appsfeatures")) return;
        StartProgram(route, "");
    }
}
