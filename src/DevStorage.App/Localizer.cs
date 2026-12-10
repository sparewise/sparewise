using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using DevStorage.Core;

namespace DevStorage.App;

/// <summary>
/// Shows the window in the person's language.
///
/// The window is written in English. Each language is a JSON file mapping that
/// English text to its translation (Localization/*.json, built into the app).
/// Every element is translated as it loads, including rows in lists, so the
/// window's markup stays plain English and nothing can be missed by hand. Only
/// fixed text is translated here; text that is bound to data is not touched.
/// A missing translation falls back to English.
/// </summary>
public static class Localizer
{
    /// <summary>Languages with a translation, as (code, name in that language).</summary>
    public static IReadOnlyList<(string Code, string Name)> Languages { get; } =
    [
        ("en", "English"),
        ("es", "Español"),
        ("pt-BR", "Português (Brasil)"),
        ("fr", "Français"),
        ("de", "Deutsch"),
        ("hi", "हिन्दी"),
        ("id", "Bahasa Indonesia"),
        ("zh-Hans", "简体中文"),
        ("ja", "日本語"),
        ("ko", "한국어"),
        ("it", "Italiano"),
        ("ru", "Русский"),
        ("tr", "Türkçe"),
        ("vi", "Tiếng Việt"),
        ("ar", "العربية"),
        ("ur", "اردو"),
        ("bn", "বাংলা"),
        ("sw", "Kiswahili"),
        ("ta", "தமிழ்"),
        ("uk", "Українська"),
        ("pl", "Polski"),
        ("nl", "Nederlands"),
        ("zh-Hant", "繁體中文"),
        ("th", "ไทย"),
        ("cs", "Čeština"),
        ("hu", "Magyar"),
        ("ro", "Română"),
        ("el", "Ελληνικά"),
        ("fa", "فارسی"),
        ("he", "עברית")
    ];

    private static Dictionary<string, string> _map = new(StringComparer.Ordinal);
    private static bool _installed;

    public static string Language { get; private set; } = "en";

    public static string SettingsPath { get; set; } = Path.Combine(AppPaths.DataDirectory, "language.json");

    /// <summary>The translation of an English text, or the text itself.</summary>
    public static string T(string english) => _map.TryGetValue(english, out var t) ? t : english;

    /// <summary>
    /// A message about a count, with its own wording for exactly one ("1 file
    /// shown", not "1 files shown"). The count is {0}; further values follow it.
    /// </summary>
    /// <remarks>
    /// The form follows the language's CLDR plural rules (<see cref="PluralRules"/>): "one" uses
    /// <paramref name="englishOne"/>'s translation (so Russian 21 is singular, French 0 too); "other" and "many"
    /// use <paramref name="englishMany"/>'s; "few", "two", "zero" and "many" can each have their own translation
    /// under the many-key with "|few" (and so on) appended, and fall back to the many-key's translation.
    /// </remarks>
    public static string N(int count, string englishOne, string englishMany, params object?[] more)
    {
        var category = PluralRules.Category(Language, count);
        var template = category == PluralRules.One ? englishOne : englishMany;
        if (category is not (PluralRules.One or PluralRules.Other)
            && _map.TryGetValue(englishMany + "|" + category, out var form))
            template = form;
        return F(template, [count.ToString("N0", CultureInfo.CurrentCulture), .. more]);   // 4,209, not 4209
    }

    /// <summary>Languages written right to left; the window mirrors for them.</summary>
    private static readonly HashSet<string> RightToLeft = new(StringComparer.OrdinalIgnoreCase) { "ar", "ur", "fa", "he" };

    /// <summary>
    /// The window reads right to left: the menu on the right, text aligned right.
    /// DEVSTORAGE_RTL=1 mirrors any language, to check the layout before translations exist.
    /// </summary>
    public static bool IsRightToLeft =>
        RightToLeft.Contains(Language) || Environment.GetEnvironmentVariable("DEVSTORAGE_RTL") == "1";

    /// <summary>
    /// A message with values in it: the English template ("Found {0} locations")
    /// is translated, then filled in. A translation that breaks the template
    /// falls back to English rather than failing.
    /// </summary>
    public static string F(string englishFormat, params object?[] values)
    {
        try
        {
            return string.Format(CultureInfo.CurrentCulture, T(englishFormat), values);
        }
        catch (FormatException)
        {
            return string.Format(CultureInfo.CurrentCulture, englishFormat, values);
        }
    }

    /// <summary>The language saved in Settings, else Windows' display language when translated, else English.</summary>
    public static string ChooseLanguage()
    {
        if (Environment.GetEnvironmentVariable("DEVSTORAGE_LANG") is { Length: > 0 } forced) return Match(forced) ?? "en";

        try
        {
            if (File.Exists(SettingsPath))
            {
                using var doc = JsonDocument.Parse(OwnDataFile.ReadText(SettingsPath));
                if (doc.RootElement.TryGetProperty("language", out var l) && l.GetString() is { } saved && Match(saved) is { } code)
                    return code;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException) { }

        return Match(CultureInfo.CurrentUICulture.Name) ?? "en";
    }

    /// <summary>Maps a culture name to a translated language: "es-MX" to "es", "zh-CN" to "zh-Hans", "zh-TW" to "zh-Hant".</summary>
    public static string? Match(string culture)
    {
        if (string.IsNullOrWhiteSpace(culture)) return null;
        var exact = Languages.FirstOrDefault(l => l.Code.Equals(culture, StringComparison.OrdinalIgnoreCase)).Code;
        if (exact is not null) return exact;

        if (culture.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return culture.Contains("Hant", StringComparison.OrdinalIgnoreCase) || culture.EndsWith("TW", StringComparison.OrdinalIgnoreCase)
                   || culture.EndsWith("HK", StringComparison.OrdinalIgnoreCase) || culture.EndsWith("MO", StringComparison.OrdinalIgnoreCase)
                ? "zh-Hant"
                : "zh-Hans";
        if (culture.StartsWith("pt", StringComparison.OrdinalIgnoreCase)) return "pt-BR";
        if (culture.StartsWith("iw", StringComparison.OrdinalIgnoreCase)) return "he";   // Hebrew's old code

        var neutral = culture.Split('-')[0];
        return Languages.FirstOrDefault(l => l.Code.Equals(neutral, StringComparison.OrdinalIgnoreCase)).Code;
    }

    public static void Save(string code)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new Dictionary<string, string> { ["language"] = code }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The translations for a language, read from the app's built-in files.</summary>
    public static Dictionary<string, string> ReadTranslations(string code)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (code == "en") return map;

        using var stream = typeof(Localizer).Assembly.GetManifestResourceStream($"DevStorage.App.Localization.{code}.json");
        if (stream is null) return map;
        using var doc = JsonDocument.Parse(stream);
        foreach (var p in doc.RootElement.EnumerateObject())
            if (p.Value.GetString() is { Length: > 0 } t) map[p.Name] = t;
        return map;
    }

    /// <summary>Loads a language and starts translating every element as it appears.</summary>
    public static void Use(string code)
    {
        Language = code;
        _map = ReadTranslations(code);
        DevStorage.Core.Diagnostics.AppLog.Info($"Language {code}: {_map.Count} translations");
        if (_map.Count == 0 || _installed) return;

        _installed = true;
        EventManager.RegisterClassHandler(typeof(FrameworkElement), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => Translate((DependencyObject)sender)), handledEventsToo: true);
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler((sender, _) => Translate((DependencyObject)sender)), handledEventsToo: true);
    }

    /// <summary>Translates an element and everything declared inside it, shown or not.</summary>
    public static void TranslateTree(DependencyObject root)
    {
        if (_map.Count == 0) return;
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            Translate(d);
            if (d is ItemsControl items) FollowRows(items);
            foreach (var child in LogicalTreeHelper.GetChildren(d))
                if (child is DependencyObject o) stack.Push(o);
        }
    }

    // Rows of a list are built from a template after the window loads, and WPF does not raise
    // Loaded for template parts through a class handler. Each list therefore translates its own
    // rows as it makes them, including lists nested inside a row.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DependencyObject, object> Followed = new();

    private static void FollowRows(ItemsControl items)
    {
        if (Followed.TryGetValue(items, out _)) return;
        Followed.Add(items, items);
        var generator = items.ItemContainerGenerator;
        void TranslateRows()
        {
            foreach (var item in items.Items)
                if (generator.ContainerFromItem(item) is FrameworkElement row) TranslateRow(row);
        }
        generator.StatusChanged += (_, _) =>
        {
            if (generator.Status == System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated) TranslateRows();
        };
        TranslateRows();
    }

    private static void TranslateRow(FrameworkElement row)
    {
        if (!Followed.TryGetValue(row, out _))
        {
            Followed.Add(row, row);
            row.Loaded += (_, _) => TranslateVisualTree(row);   // the template is applied by then
        }
        if (row.IsLoaded) TranslateVisualTree(row);
    }

    private static void TranslateVisualTree(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>([root]);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            Translate(d);
            if (d is ItemsControl nested && !ReferenceEquals(nested, root)) FollowRows(nested);
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
                stack.Push(System.Windows.Media.VisualTreeHelper.GetChild(d, i));
        }
    }

    private static void Translate(DependencyObject d)
    {
        switch (d)
        {
            case TextBlock:
                Swap(d, TextBlock.TextProperty);
                break;
            case HeaderedContentControl:
                Swap(d, HeaderedContentControl.HeaderProperty);
                Swap(d, ContentControl.ContentProperty);
                break;
            case ContentControl:
                Swap(d, ContentControl.ContentProperty);
                break;
        }

        if (d is Window) Swap(d, Window.TitleProperty);
        if (d is Wpf.Ui.Controls.TextBox) Swap(d, Wpf.Ui.Controls.TextBox.PlaceholderTextProperty);
        Swap(d, FrameworkElement.ToolTipProperty);
        Swap(d, AutomationProperties.NameProperty);
    }

    private static void Swap(DependencyObject d, DependencyProperty property)
    {
        if (BindingOperations.IsDataBound(d, property)) return;
        if (d.GetValue(property) is string s && s.Length > 0 && _map.TryGetValue(s, out var t))
            d.SetValue(property, t);
    }
}
