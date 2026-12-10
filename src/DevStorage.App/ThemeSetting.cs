using System.IO;
using System.Text.Json;
using DevStorage.Core;
using Wpf.Ui.Appearance;

namespace DevStorage.App;

/// <summary>
/// Light, dark or as Windows is set, chosen in Settings. Windows' choice is the default; a person whose
/// Windows is dark may still want this window light (found on a second laptop).
/// </summary>
public static class ThemeSetting
{
    public const string MatchWindows = "system", Light = "light", Dark = "dark";

    public static string SettingsPath { get; set; } = Path.Combine(AppPaths.DataDirectory, "theme.json");

    public static string Read()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(SettingsPath));
                if (doc.RootElement.TryGetProperty("theme", out var t) && t.GetString() is Light or Dark or MatchWindows)
                    return t.GetString()!;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return MatchWindows;
    }

    public static void Save(string theme)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new Dictionary<string, string> { ["theme"] = theme }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Applies a choice at once; high contrast, when Windows has it on, always wins.</summary>
    public static void Apply(string theme)
    {
        if (HighContrast.IsOn && !System.Windows.SystemParameters.HighContrast)
        {
            ApplicationThemeManager.Apply(ApplicationTheme.HighContrast);
            return;
        }
        switch (theme)
        {
            case Light: ApplicationThemeManager.Apply(ApplicationTheme.Light); break;
            case Dark: ApplicationThemeManager.Apply(ApplicationTheme.Dark); break;
            default: ApplicationThemeManager.ApplySystemTheme(); break;
        }
    }
}
