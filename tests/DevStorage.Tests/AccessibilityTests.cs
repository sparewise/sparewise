using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace DevStorage.Tests;

/// <summary>
/// Reads the window's markup as data, so these run on every system, not only
/// Windows: every control a person can reach has a name a screen reader can say,
/// and every fixed text colour is readable on the dark card it sits on (WCAG AA).
/// </summary>
public class AccessibilityTests
{
    // WPF-UI's dark card: its CardBackgroundFillColorDefault over the window backdrop.
    private const string DarkCard = "#FF2B2B2B";

    // The storage map's label colour; the tiles are checked against it separately.
    private const string MapLabel = "#FF141414";

    private const double TextContrast = 4.5;      // WCAG 2.1 AA, normal text
    private const double NonTextContrast = 3.0;   // WCAG 2.1 AA, UI components

    private static readonly string[] Interactive = ["Button", "ToggleSwitch", "CheckBox", "TextBox", "ListBox", "ComboBox", "Expander"];

    [Fact]
    public void Every_control_a_person_can_reach_has_a_name()
    {
        var unnamed = Window().Descendants()
            .Where(e => Interactive.Contains(e.Name.LocalName))
            .Where(e => !HasName(e))
            .Select(Describe)
            .ToList();

        Assert.True(unnamed.Count == 0, "These controls have no name for screen readers:\n" + string.Join("\n", unnamed));
    }

    [Fact]
    public void Fixed_text_colours_are_readable_on_the_dark_card()
    {
        var failures = new List<string>();

        foreach (var element in Window().Descendants())
        {
            if (Attribute(element, "Foreground") is not { } colour || !colour.StartsWith('#')) continue;
            if (colour.Equals(MapLabel, StringComparison.OrdinalIgnoreCase)) continue;

            var needed = element.Name.LocalName == "ProgressBar" ? NonTextContrast : TextContrast;
            var ratio = Contrast(colour, DarkCard);
            if (ratio < needed) failures.Add($"{Describe(element)}: {colour} is {ratio:F2}:1, needs {needed}:1");
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact]
    public void Map_tiles_stand_out_and_their_labels_are_readable()
    {
        var palette = Regex.Matches(Source("src", "DevStorage.App", "ViewModels", "MainViewModel.Overview.cs"), "\"(#[0-9A-Fa-f]{8})\"")
            .Select(m => m.Groups[1].Value)
            .Distinct()
            .ToList();

        Assert.True(palette.Count >= 6, "The tile colours were not found in MainViewModel.Overview.cs.");
        foreach (var tile in palette)
        {
            Assert.True(Contrast(MapLabel, tile) >= TextContrast, $"Labels on {tile} are {Contrast(MapLabel, tile):F2}:1");
            Assert.True(Contrast(tile, DarkCard) >= NonTextContrast, $"Tile {tile} is {Contrast(tile, DarkCard):F2}:1 against the card");
        }
    }

    [Fact]
    public void Status_colours_used_for_text_by_the_view_models_are_readable()
    {
        foreach (var file in new[] { "ActionRowViewModel.cs", "DeltaRowViewModel.cs" })
        {
            foreach (Match m in Regex.Matches(Source("src", "DevStorage.App", "ViewModels", file), "\"(#[0-9A-Fa-f]{8})\""))
            {
                var ratio = Contrast(m.Groups[1].Value, DarkCard);
                Assert.True(ratio >= TextContrast, $"{file}: {m.Groups[1].Value} is {ratio:F2}:1");
            }
        }
    }

    [Theory]
    [InlineData("#FFFFFFFF", "#FF000000", 21.0)]
    [InlineData("#FF777777", "#FFFFFFFF", 4.48)]
    public void Contrast_matches_the_published_formula(string a, string b, double expected) =>
        Assert.Equal(expected, Contrast(a, b), 2);

    // ---- helpers -------------------------------------------------------------

    private static bool HasName(XElement e)
    {
        if (!string.IsNullOrWhiteSpace(Attribute(e, "Content"))) return true;
        if (!string.IsNullOrWhiteSpace(Attribute(e, "AutomationProperties.Name"))) return true;
        if (!string.IsNullOrWhiteSpace(Attribute(e, "Header"))) return true;

        // A button whose content is text written inside it is named by that text.
        return e.Name.LocalName == "Button" && e.Elements().Any(c => !c.Name.LocalName.Contains('.'));
    }

    private static string? Attribute(XElement e, string name) =>
        e.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value;

    private static string Describe(XElement e) =>
        $"<{e.Name.LocalName}> {Attribute(e, "AutomationProperties.AutomationId") ?? Attribute(e, "Content") ?? Attribute(e, "Text") ?? ""} (line {((System.Xml.IXmlLineInfo)e).LineNumber})";

    private static XElement Window() =>
        XElement.Parse(Source("src", "DevStorage.App", "MainWindow.xaml"), LoadOptions.SetLineInfo);

    private static string Source(params string[] parts)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null)
        {
            var candidate = Path.Combine([folder.FullName, .. parts]);
            if (File.Exists(candidate)) return File.ReadAllText(candidate);
            folder = folder.Parent;
        }
        throw new FileNotFoundException("Source file not found above the test binaries.", Path.Combine(parts));
    }

    /// <summary>WCAG 2.1 contrast ratio between two opaque #AARRGGBB colours.</summary>
    private static double Contrast(string a, string b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(string hex)
    {
        var rgb = hex.TrimStart('#');
        rgb = rgb[^6..];
        double Channel(int i)
        {
            var c = int.Parse(rgb.Substring(i, 2), NumberStyles.HexNumber) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
    }
}
