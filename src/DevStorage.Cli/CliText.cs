using System.Globalization;
using System.Reflection;
using System.Text.Json;
using DevStorage.Core;

/// <summary>
/// The command line in the person's language, chosen as the window chooses it: DEVSTORAGE_LANG, then the language
/// saved in Settings, then Windows' display language, else English. The text is written in English; each language
/// is a built-in JSON map from that English to its translation (Localization/cli.*.json), and anything not in the
/// map stays English. JSON output is never translated: agents and scripts read it.
/// </summary>
internal static class CliText
{
    private static readonly string[] Codes =
        ["es", "pt-BR", "fr", "de", "hi", "id", "zh-Hans", "ja", "ko", "it", "ru", "tr", "vi", "ar", "ur", "bn", "sw", "ta", "uk", "pl", "nl", "zh-Hant", "th", "cs", "hu", "ro", "el", "fa", "he"];

    private static Dictionary<string, string>? _map;

    public static string Language { get; private set; } = "en";

    public static string T(string english) => Map().TryGetValue(english, out var t) ? t : english;

    public static string F(string english, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, T(english), args);

    /// <summary>When the drive fills, in days and in the person's language: the same sentence as the window's.</summary>
    public static string Forecast(DevStorage.Core.History.FillEstimate e) =>
        F("At this pace the drive is full in about {0} days, based on {1} scans over {2} days.",
            (int)Math.Ceiling(e.DaysUntilFull), e.SnapshotsUsed, (int)Math.Round(e.ObservedDays));

    private static Dictionary<string, string> Map()
    {
        if (_map is not null) return _map;
        _map = new(StringComparer.Ordinal);
        Language = Choose();
        if (Language == "en") return _map;

        // Non-Latin scripts (Hindi, Arabic, Chinese...) need UTF-8 to reach the console intact.
        try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch (IOException) { }
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"cli.{Language}.json");
        if (stream is null) return _map;
        using var doc = JsonDocument.Parse(stream);
        foreach (var p in doc.RootElement.EnumerateObject())
            if (p.Value.GetString() is { Length: > 0 } v) _map[p.Name] = v;
        return _map;
    }

    private static string Choose()
    {
        // With --json (and over MCP) every line stays English, stderr included: agents and scripts read it.
        var args = Environment.GetCommandLineArgs();
        if (args.Any(a => a.Equals("--json", StringComparison.OrdinalIgnoreCase)) || (args.Length > 1 && args[1] == "mcp")) return "en";
        if (Environment.GetEnvironmentVariable("DEVSTORAGE_LANG") is { Length: > 0 } forced) return Match(forced) ?? "en";
        try
        {
            var saved = Path.Combine(AppPaths.DataDirectory, "language.json");
            if (File.Exists(saved))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(saved));
                if (doc.RootElement.TryGetProperty("language", out var l) && l.GetString() is { } s && Match(s) is { } code) return code;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
        return Match(CultureInfo.CurrentUICulture.Name) ?? "en";
    }

    /// <summary>"es-MX" to "es", "zh-CN" to "zh-Hans", "pt-PT" to "pt-BR"; "zh-TW" to "zh-Hant"; null when not translated.</summary>
    internal static string? Match(string culture)
    {
        if (string.IsNullOrWhiteSpace(culture)) return null;
        if (culture.Equals("en", StringComparison.OrdinalIgnoreCase) || culture.StartsWith("en-", StringComparison.OrdinalIgnoreCase)) return "en";
        var exact = Codes.FirstOrDefault(c => c.Equals(culture, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        if (culture.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            return culture.Contains("Hant", StringComparison.OrdinalIgnoreCase) || culture.EndsWith("TW", StringComparison.OrdinalIgnoreCase)
                   || culture.EndsWith("HK", StringComparison.OrdinalIgnoreCase) || culture.EndsWith("MO", StringComparison.OrdinalIgnoreCase) ? "zh-Hant" : "zh-Hans";
        if (culture.StartsWith("pt", StringComparison.OrdinalIgnoreCase)) return "pt-BR";
        var neutral = culture.Split('-')[0];
        return Codes.FirstOrDefault(c => c.Equals(neutral, StringComparison.OrdinalIgnoreCase));
    }
}
