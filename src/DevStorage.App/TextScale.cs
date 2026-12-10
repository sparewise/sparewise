using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace DevStorage.App;

/// <summary>
/// Windows' "Text size" setting (Settings > Accessibility > Text size, 100 to 225 %).
/// Windows applies it to its own apps but not to WPF windows, so a person who needs
/// larger text would get small text here. The window's content is scaled to match,
/// and again whenever the setting changes. DEVSTORAGE_TEXT_SCALE overrides it for
/// previews and tests, so checking 200 % never touches the person's own setting.
/// </summary>
public static class TextScale
{
    /// <summary>The percentage to use: the override, else Windows' setting, else 100.</summary>
    public static int Read() =>
        Parse(Environment.GetEnvironmentVariable("DEVSTORAGE_TEXT_SCALE"))
        ?? Clamp(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Accessibility", "TextScaleFactor", null) as int?)
        ?? 100;

    /// <summary>A percentage written as text, kept within Windows' range; null when not a number.</summary>
    public static int? Parse(string? text) => int.TryParse(text, out var v) ? Clamp(v) : null;

    private static int? Clamp(int? value) => value is { } v ? Math.Clamp(v, 100, 225) : null;

    /// <summary>Scales the window's content (text, icons and spacing together, so nothing overlaps).</summary>
    public static void Apply(Window window)
    {
        if (window.Content is not FrameworkElement content) return;
        var factor = Read() / 100.0;
        content.LayoutTransform = factor > 1 ? new ScaleTransform(factor, factor) : Transform.Identity;
    }
}
