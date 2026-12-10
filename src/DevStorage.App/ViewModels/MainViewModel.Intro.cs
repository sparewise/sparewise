using System.IO;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core;

namespace DevStorage.App.ViewModels;

/// <summary>
/// How a new person learns what Sparewise does: a welcome card on Home the first time, which can be opened again
/// from the side menu, and after an update a short "What's new" card, once per version. Both close with one click.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Where seeing them is remembered; replaceable for tests.</summary>
    public string IntroSettingsPath { get; init; } = Path.Combine(AppPaths.DataDirectory, "intro.json");

    /// <summary>The version whose news the card shows, and what is new in it. Updated with each release.</summary>
    public const string NewsVersion = "0.3.57";

    public static IReadOnlyList<string> NewsLines =>
    [
        Localizer.T("After a clean-up, Open Recycle Bin is one click away: the drive gains the space once the bin is emptied."),
        Localizer.T("Warn me when space runs low: one click, and Sparewise tells you from the notification area before the drive is full."),
        Localizer.T("Opening Sparewise a week or more after the last check looks at the drive again by itself, so Home shows today's numbers."),
        Localizer.T("Plainer words on the first screen, and the share buttons are now in one Share menu."),
    ];

    public IReadOnlyList<string> NewsItems => NewsLines;

    [ObservableProperty]
    private bool _showWelcome;

    [ObservableProperty]
    private bool _showNews;

    public void LoadIntroState() => ApplyIntroState(ReadIntroState(IntroSettingsPath));

    /// <summary>Whether the welcome was seen and which version's news; a missing or damaged file reads as neither. Pure: safe on any thread.</summary>
    internal static (bool Welcomed, string? NewsSeen) ReadIntroState(string path)
    {
        string? seenVersion = null;
        var welcomed = false;
        try
        {
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(OwnDataFile.ReadText(path));
                welcomed = doc.RootElement.TryGetProperty("welcomed", out var w) && w.GetBoolean();
                if (doc.RootElement.TryGetProperty("newsSeen", out var n)) seenVersion = n.GetString();
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException) { }
        return (welcomed, seenVersion);
    }

    internal void ApplyIntroState((bool Welcomed, string? NewsSeen) state)
    {
        var (welcomed, seenVersion) = state;
        ShowWelcome = !welcomed;
        // Someone new sees the welcome, not a list of changes to something they have never used.
        ShowNews = welcomed && seenVersion != NewsVersion;
        if (!welcomed) SaveIntro(welcomed: false, newsSeen: NewsVersion);
    }

    private void SaveIntro(bool welcomed, string newsSeen)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(IntroSettingsPath)!);
            File.WriteAllText(IntroSettingsPath, JsonSerializer.Serialize(new Dictionary<string, object> { ["welcomed"] = welcomed, ["newsSeen"] = newsSeen }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [RelayCommand]
    private void CloseWelcome()
    {
        ShowWelcome = false;
        SaveIntro(welcomed: true, newsSeen: NewsVersion);
    }

    /// <summary>"Scan my PC" on the welcome card: closes it and starts the same Smart Scan as Home's button.</summary>
    [RelayCommand]
    private async Task WelcomeScanAsync()
    {
        CloseWelcome();
        if (SmartScanCommand.CanExecute(null)) await SmartScanCommand.ExecuteAsync(null);
    }

    /// <summary>The welcome has done its job once the first scan is in: it closes for good (the side menu still opens it).</summary>
    partial void OnHasScannedChanged(bool value)
    {
        if (value && ShowWelcome) CloseWelcome();
    }

    [RelayCommand]
    private void OpenWelcome()
    {
        ShowWelcome = true;
        Section = AppSection.Home;
    }

    [RelayCommand]
    private void CloseNews()
    {
        ShowNews = false;
        SaveIntro(welcomed: true, newsSeen: NewsVersion);
    }
}
