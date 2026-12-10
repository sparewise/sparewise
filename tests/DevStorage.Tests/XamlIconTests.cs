using System.Text.RegularExpressions;
using DevStorage.App;

namespace DevStorage.Tests;

/// <summary>
/// An icon name that does not exist crashes the window at startup (the XAML
/// fails to load before any error handling runs). Every SymbolIcon used in
/// the window's markup must be a real SymbolRegular value.
/// </summary>
public sealed class XamlIconTests
{
    [Fact]
    public void Every_icon_in_the_window_exists()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        string? xaml = null;
        while (folder is not null && xaml is null)
        {
            var candidate = Path.Combine(folder.FullName, "src", "DevStorage.App", "MainWindow.xaml");
            if (File.Exists(candidate)) xaml = candidate;
            folder = folder.Parent;
        }
        if (xaml is null) return; // sources not alongside the binaries

        // Both forms: Icon="{ui:SymbolIcon Name}" and <ui:SymbolIcon Symbol="Name"/>.
        var names = Regex.Matches(File.ReadAllText(xaml), @"\{ui:SymbolIcon\s+(\w+)|SymbolIcon\s+Symbol=""(\w+)""")
            .Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value)
            .Distinct()
            .ToList();
        Assert.NotEmpty(names);
        var invalid = names.Where(n => !Enum.TryParse<Wpf.Ui.Controls.SymbolRegular>(n, out _)).ToList();

        Assert.True(invalid.Count == 0, "These icon names do not exist and would crash the window: " + string.Join(", ", invalid));
        _ = typeof(AppInfo);   // the App assembly, which carries WPF-UI, is referenced
    }
}
