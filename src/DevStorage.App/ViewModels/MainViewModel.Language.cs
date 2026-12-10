using CommunityToolkit.Mvvm.ComponentModel;

namespace DevStorage.App.ViewModels;

/// <summary>The window's language, chosen in Settings and used from the next start.</summary>
public sealed partial class MainViewModel
{
    public IReadOnlyList<string> LanguageNames { get; } = Localizer.Languages.Select(l => l.Name).ToList();

    [ObservableProperty] private string? _selectedLanguageName =
        Localizer.Languages.FirstOrDefault(l => l.Code == Localizer.Language).Name ?? "English";

    [ObservableProperty] private string _languageNote = "";

    /// <summary>Saves the choice; replaceable so tests never write the person's setting.</summary>
    public Action<string> SaveLanguage { get; init; } = Localizer.Save;

    /// <summary>Colours: as Windows is set (default), light or dark; applied at once.</summary>
    public IReadOnlyList<string> ThemeNames { get; } =
        [Localizer.T("Match Windows"), Localizer.T("Light"), Localizer.T("Dark")];

    private static readonly string[] ThemeCodes = [ThemeSetting.MatchWindows, ThemeSetting.Light, ThemeSetting.Dark];

    [ObservableProperty] private int _selectedThemeIndex = Math.Max(0, Array.IndexOf(ThemeCodes, ThemeSetting.Read()));

    /// <summary>Saves and applies the choice; replaceable so tests never write the person's setting or restyle the app.</summary>
    public Action<string> SaveTheme { get; init; } = code => { ThemeSetting.Save(code); ThemeSetting.Apply(code); };

    partial void OnSelectedThemeIndexChanged(int value)
    {
        if (value >= 0 && value < ThemeCodes.Length) SaveTheme(ThemeCodes[value]);
    }

    partial void OnSelectedLanguageNameChanged(string? value)
    {
        var code = Localizer.Languages.FirstOrDefault(l => l.Name == value).Code;
        if (code is null) return;

        SaveLanguage(code);
        LanguageNote = code == Localizer.Language
            ? ""
            : Localizer.F("Restart Sparewise to see it in {0}.", value);
    }
}
