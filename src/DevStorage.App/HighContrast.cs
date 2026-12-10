using System.Windows;
using SystemColors = System.Windows.SystemColors;

namespace DevStorage.App;

/// <summary>
/// Windows' contrast themes (Settings > Accessibility > Contrast themes). When one is on,
/// the colours the app picks itself give way to the theme's own, so text keeps the contrast
/// the person chose. The four-part "Can it come back?" bar keeps its colours: they tell the
/// parts apart, and each part is also named in words beside it.
/// DEVSTORAGE_HIGH_CONTRAST=1 forces it, for previews and tests.
/// </summary>
public static class HighContrast
{
    public static bool IsOn =>
        SystemParameters.HighContrast || Environment.GetEnvironmentVariable("DEVSTORAGE_HIGH_CONTRAST") == "1";

    /// <summary>The theme's text and background colours, for rows that pick a colour in code.</summary>
    public static string TextColour => SystemColors.WindowTextColor.ToString();
    public static string BackgroundColour => SystemColors.WindowColor.ToString();

    private static readonly string[] TextKeys =
        ["WarningTextBrush", "ErrorTextBrush", "CommandTextBrush", "CommandSubtleBrush", "ChipTextBrush"];
    private static readonly string[] BackgroundKeys =
        ["SubtleFillBrush", "SubtleFillLightBrush", "ChipBrush", "CommandBackBrush", "ResultBackBrush"];
    private static readonly string[] MarkKeys =
        ["GoodBrush", "InfoBrush", "ProgressBrush", "TileBorderBrush"];

    private static Dictionary<string, object>? _original;

    public static void Apply(FrameworkElement window)
    {
        var resources = window.Resources;
        _original ??= TextKeys.Concat(BackgroundKeys).Concat(MarkKeys)
            .Where(resources.Contains).ToDictionary(k => k, k => resources[k]);

        if (!IsOn)
        {
            foreach (var (key, value) in _original) resources[key] = value;
            // The warning and error colours are bright for the dark theme; on the light one they are darkened
            // so the text keeps 4.5:1 contrast on white (amber #8A5A00, red #C42B1C, as Windows uses).
            if (Wpf.Ui.Appearance.ApplicationThemeManager.GetAppTheme() == Wpf.Ui.Appearance.ApplicationTheme.Light)
            {
                resources["WarningTextBrush"] = Frozen(0x8A, 0x5A, 0x00);
                resources["ErrorTextBrush"] = Frozen(0xC4, 0x2B, 0x1C);
            }
            return;
        }

        foreach (var key in TextKeys) resources[key] = SystemColors.WindowTextBrush;
        foreach (var key in BackgroundKeys) resources[key] = SystemColors.WindowBrush;
        foreach (var key in MarkKeys) resources[key] = SystemColors.HighlightBrush;
        // Text on a map tile stays dark: it sits on the tile's own colour, which names what the folder is.
    }

    private static System.Windows.Media.SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
