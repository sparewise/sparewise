using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DevStorage.App;

namespace DevStorage.Tests;

/// <summary>
/// Every language covers every fixed text in the window, and nothing else.
/// A text added to the window without translations fails here, so no language
/// silently falls back to English.
/// </summary>
public sealed class LocalizationTests
{
    /// <summary>Kept in English on purpose: the product name.</summary>
    private static readonly HashSet<string> NotTranslated = ["Sparewise", "›", "OneDrive"];

    private static string? Source(params string[] parts)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null)
        {
            var candidate = Path.Combine([folder.FullName, "src", "DevStorage.App", .. parts]);
            if (File.Exists(candidate) || Directory.Exists(candidate)) return candidate;
            folder = folder.Parent;
        }
        return null;
    }

    private static HashSet<string> WindowTexts()
    {
        var xaml = Source("MainWindow.xaml");
        Assert.NotNull(xaml);
        string[] attributes = ["Content", "Text", "Header", "ToolTip", "Title", "AutomationProperties.Name", "PlaceholderText"];
        var texts = XDocument.Load(xaml!).Descendants()
            .SelectMany(e => e.Attributes())
            .Where(a => attributes.Contains(a.Name.LocalName) && !a.Value.StartsWith('{') && a.Value.Length > 0)
            .Select(a => a.Value)
            .Where(v => !NotTranslated.Contains(v))
            .ToHashSet(StringComparer.Ordinal);
        texts.Add("Language");
        texts.UnionWith(CodeTexts());
        texts.UnionWith(SystemItemTexts());
        texts.UnionWith(["Run", "Run (all users)", "Startup folder", "Startup folder (all users)", "Scheduled task", "Scheduled task (when Windows starts)"]);   // StartupApp.Source
        texts.UnionWith(DevStorage.Core.Locations.SelfCleaningTable.Ids.Select(id => DevStorage.Core.Locations.SelfCleaningTable.For(id)!.Detail));
        return texts;
    }

    /// <summary>Every literal passed to Localizer.T or Localizer.F in the app's code.</summary>
    private static IEnumerable<string> CodeTexts()
    {
        var folder = Source("ViewModels");
        Assert.NotNull(folder);
        var files = Directory.GetFiles(folder!, "*.cs").Append(Source("Localizer.cs")!).Append(Source("BackgroundMonitor.cs")!).Append(Source("MainWindow.xaml.cs")!).Append(Source("App.xaml.cs")!).Append(Source("IStartupRegistration.cs")!);
        foreach (var file in files)
        {
            var code = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(code, @"Localizer\.[TF]\(""((?:[^""\\]|\\.)*)"""))
                yield return Regex.Unescape(m.Groups[1].Value);
            // Localizer.N(count, "one", "many", ...): both wordings need translating.
            foreach (Match m in Regex.Matches(code, @"Localizer\.N\([^,""]+,\s*""((?:[^""\\]|\\.)*)"",\s*""((?:[^""\\]|\\.)*)"""))
            {
                yield return Regex.Unescape(m.Groups[1].Value);
                yield return Regex.Unescape(m.Groups[2].Value);
            }
        }

        // Engine sentences the window shows through a Wording.Say (the window passes Localizer.F).
        string[] engineFiles =
        [
            "Engine/PolicySettings.cs", "Budgets/DockerBuildCacheLimit.cs", "Budgets/VisualStudioPackageCache.cs",
            "Scanning/LastAccessTracking.cs", "History/GrowthAlertPolicy.cs", "Locations/FolderGuide.cs", "Advice/ActionPlanner.cs", "Analysis/BrowserExtensions.cs"
        ];
        foreach (var name in engineFiles)
        {
            var path = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(folder!))!, "DevStorage.Core", name);
            Assert.True(File.Exists(path), path);
            foreach (Match m in Regex.Matches(File.ReadAllText(path), @"\bsay\(""((?:[^""\\]|\\.)*)"""))
                yield return Regex.Unescape(m.Groups[1].Value);
        }

        // The names of known folders ("npm cache", "Temporary files"): rows, map tiles and plans show them.
        var locations = Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(folder!))!, "DevStorage.Core", "Locations");
        foreach (var file in Directory.GetFiles(locations, "*.cs"))
            foreach (Match m in Regex.Matches(File.ReadAllText(file), @"^\s+new\(""[^""]+"",\s*""([^""]+)""", RegexOptions.Multiline))
                yield return m.Groups[1].Value;
    }

    /// <summary>What the Windows extras rows show, generated from a drive holding every item.</summary>
    private static IEnumerable<string> SystemItemTexts()
    {
        using var s = new SandboxDirectory();
        s.CreateFile("hiberfil.sys", 10);
        s.CreateFile("pagefile.sys", 10);
        s.CreateFile("Windows.old/a.bin", 10);
        s.CreateFile("Windows/SoftwareDistribution/Download/a.bin", 10);
        s.CreateFile("Windows/ServiceProfiles/NetworkService/AppData/Local/Microsoft/Windows/DeliveryOptimization/Cache/a.bin", 10);
        s.CreateFile("local/Microsoft/Windows/Explorer/thumbcache_1.db", 10);
        s.CreateFile("data/Microsoft/Windows/WER/a.wer", 10);
        s.CreateFile("System Volume Information/a", 1);
        s.CreateFile("Windows/WinSxS/a.dll", 1);
        var items = DevStorage.Core.Analysis.WindowsSystemItems.Read(s.Root, Path.Combine(s.Root, "Windows"), 10,
            localAppData: Path.Combine(s.Root, "local"), programData: Path.Combine(s.Root, "data"));
        Assert.Equal(10, items.Count);

        foreach (var i in items)
        {
            yield return i.Name;
            yield return i.Explanation;
            if (i.RouteKind == DevStorage.Core.Analysis.SystemRouteKind.Open) yield return i.RouteLabel;
        }
        yield return DevStorage.Core.Analysis.WindowsSystemItems.NeedsAdminNote;
        foreach (var t in new[] { DevStorage.Core.Analysis.StabilityTimeline.ItemName, DevStorage.Core.Analysis.StabilityTimeline.ItemExplanation, DevStorage.Core.Analysis.StabilityTimeline.ItemRouteLabel,
                     DevStorage.Core.Analysis.BatteryHealth.ItemName, DevStorage.Core.Analysis.BatteryHealth.ItemExplanation, DevStorage.Core.Analysis.BatteryHealth.ItemRouteLabel })
            yield return t;
        yield return DevStorage.Core.Analysis.WindowsSystemItems.PartlyMeasuredNote;
        yield return DevStorage.Core.Analysis.WindowsSystemItems.BrowserExplanation;
        yield return DevStorage.Core.Analysis.WindowsSystemItems.BrowserRouteLabel;
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Translations_keep_every_value_placeholder(string code)
    {
        foreach (var (english, translated) in Localizer.ReadTranslations(code))
        foreach (Match p in Regex.Matches(english, @"\{\d+(:[^}]*)?\}"))
            Assert.True(translated.Contains(p.Value, StringComparison.Ordinal), $"{code}: \"{translated}\" lost {p.Value}");
    }

    public static TheoryData<string> Languages()
    {
        var data = new TheoryData<string>();
        foreach (var (code, _) in Localizer.Languages.Where(l => l.Code != "en")) data.Add(code);
        return data;
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Every_fixed_text_in_the_window_is_translated(string code)
    {
        var translations = Localizer.ReadTranslations(code);
        var missing = WindowTexts().Where(t => !translations.ContainsKey(t)).ToList();

        Assert.True(missing.Count == 0, $"{code} is missing: " + string.Join(" | ", missing));
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void No_translation_is_left_for_text_the_window_no_longer_has(string code)
    {
        var texts = WindowTexts();
        // "TEXT|few" (zero, two, few, many) is an extra plural form of TEXT for languages that need one (see PluralRules).
        static string Base(string key) => Regex.Replace(key, @"\|(zero|two|few|many)$", "");
        var stale = Localizer.ReadTranslations(code).Keys.Where(k => !texts.Contains(Base(k))).ToList();

        Assert.True(stale.Count == 0, $"{code} has translations for text not in the window: " + string.Join(" | ", stale));
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void Translations_keep_numbers_and_ellipses(string code)
    {
        foreach (var (english, translated) in Localizer.ReadTranslations(code))
        {
            foreach (Match n in Regex.Matches(english, @"\d+"))
                Assert.True(translated.Contains(n.Value, StringComparison.Ordinal), $"{code}: \"{translated}\" lost {n.Value}");
            if (english.EndsWith("...", StringComparison.Ordinal))
                Assert.True(translated.EndsWith("...", StringComparison.Ordinal), $"{code}: \"{translated}\" lost its ...");
        }
    }

    [Fact]
    public void Every_language_listed_has_a_file_built_into_the_app()
    {
        foreach (var (code, _) in Localizer.Languages.Where(l => l.Code != "en"))
            Assert.NotEmpty(Localizer.ReadTranslations(code));
    }

    [Theory]
    [InlineData("es-MX", "es")]
    [InlineData("pt-PT", "pt-BR")]
    [InlineData("zh-CN", "zh-Hans")]
    [InlineData("zh-TW", "zh-Hant")]
    [InlineData("zh-HK", "zh-Hant")]
    [InlineData("uk-UA", "uk")]
    [InlineData("pl-PL", "pl")]
    [InlineData("nl-BE", "nl")]
    [InlineData("de-AT", "de")]
    [InlineData("ja-JP", "ja")]
    [InlineData("en-GB", "en")]
    [InlineData("ko-KR", "ko")]
    [InlineData("it-CH", "it")]
    [InlineData("ru-RU", "ru")]
    [InlineData("tr-TR", "tr")]
    [InlineData("vi-VN", "vi")]
    [InlineData("ar-SA", "ar")]
    [InlineData("ur-PK", "ur")]
    [InlineData("bn-BD", "bn")]
    [InlineData("sw-KE", "sw")]
    [InlineData("ta-IN", "ta")]
    [InlineData("th-TH", "th")]
    [InlineData("cs-CZ", "cs")]
    [InlineData("hu-HU", "hu")]
    [InlineData("ro-RO", "ro")]
    [InlineData("el-GR", "el")]
    [InlineData("fa-IR", "fa")]
    [InlineData("he-IL", "he")]
    [InlineData("iw-IL", "he")]
    [InlineData("am-ET", null)]
    public void Windows_display_languages_map_to_a_translation(string culture, string? expected)
    {
        Assert.Equal(expected, Localizer.Match(culture));
    }

    [Fact]
    public void The_translation_files_are_valid_json_with_text_values()
    {
        var folder = Source("Localization");
        Assert.NotNull(folder);
        foreach (var file in Directory.GetFiles(folder!, "*.json"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            foreach (var p in doc.RootElement.EnumerateObject())
                Assert.False(string.IsNullOrWhiteSpace(p.Value.GetString()), $"{Path.GetFileName(file)}: empty text for \"{p.Name}\"");
        }
    }
}
