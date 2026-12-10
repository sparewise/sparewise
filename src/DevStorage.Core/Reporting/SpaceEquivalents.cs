namespace DevStorage.Core.Reporting;

/// <summary>
/// Freed space in things people know: phone photos and minutes of 4K phone video. Rough on
/// purpose and always said as "about"; the sizes are typical for current phones.
/// </summary>
public static class SpaceEquivalents
{
    /// <summary>A typical phone photo (12 MP HEIC/JPEG).</summary>
    public const long PhotoBytes = 4L * 1000 * 1000;

    /// <summary>One minute of 4K 30 fps phone video.</summary>
    public const long VideoMinuteBytes = 350L * 1000 * 1000;

    /// <summary>(photos, minutes of 4K video), rounded down to a friendly figure; zeros below about one photo.</summary>
    public static (long Photos, long VideoMinutes) For(long bytes)
    {
        if (bytes <= 0) return (0, 0);
        return (Friendly(bytes / PhotoBytes), bytes / VideoMinuteBytes);
    }

    /// <summary>Two significant figures, rounded down, so "about 3,900" rather than "3,927".</summary>
    internal static long Friendly(long n)
    {
        if (n < 100) return n;
        var scale = (long)Math.Pow(10, Math.Floor(Math.Log10(n)) - 1);
        return n / scale * scale;
    }
}
