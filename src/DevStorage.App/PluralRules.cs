namespace DevStorage.App;

/// <summary>
/// Which plural form a whole-number count takes in a language, from the Unicode CLDR plural rules (integers only:
/// every count in the window is whole). English has two forms; Polish, Ukrainian and Russian need "few" and "many"
/// ("2 pliki", "5 plików"); Arabic has six; Chinese, Japanese and others one. Languages not listed use one/other.
/// </summary>
public static class PluralRules
{
    public const string Zero = "zero", One = "one", Two = "two", Few = "few", Many = "many", Other = "other";

    public static string Category(string language, long n)
    {
        n = Math.Abs(n);
        var mod10 = n % 10;
        var mod100 = n % 100;
        return language switch
        {
            // East Slavic: 1, 21, 31... one; 2-4, 22-24... few; the rest many.
            "ru" or "uk" => mod10 == 1 && mod100 != 11 ? One
                : mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14 ? Few
                : Many,
            // Polish: only 1 is one; 2-4, 22-24... few; the rest many.
            "pl" => n == 1 ? One
                : mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14 ? Few
                : Many,
            // Czech: 1 one; 2-4 few; the rest other (the "many" form is for fractions only).
            "cs" => n == 1 ? One : n is >= 2 and <= 4 ? Few : Other,
            // Arabic: 0 zero, 1 one, 2 two, 3-10 few, 11-99 many (by the last two digits), the rest other.
            "ar" => n == 0 ? Zero : n == 1 ? One : n == 2 ? Two
                : mod100 is >= 3 and <= 10 ? Few
                : mod100 is >= 11 and <= 99 ? Many
                : Other,
            // Hebrew: 1 one, 2 two, the rest other.
            "he" => n == 1 ? One : n == 2 ? Two : Other,
            // Persian: 0 and 1 take the singular.
            "fa" => n <= 1 ? One : Other,
            // 0 and 1 take the singular.
            "fr" or "pt-BR" or "hi" or "bn" => n <= 1 ? One : Other,
            // One form for every count.
            "zh-Hans" or "zh-Hant" or "ja" or "ko" or "th" or "vi" or "id" => Other,
            _ => n == 1 ? One : Other,
        };
    }
}
