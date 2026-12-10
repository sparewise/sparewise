using System.Reflection;

namespace DevStorage.App;

/// <summary>Version and support details, shown in the window and the log.</summary>
public static class AppInfo
{
    public static string Version =>
        Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            .Split('+')[0]
        ?? "0.0.0";

    public static string Name => "Sparewise";

    /// <summary>The day this copy was built (from the build), or null when unknown.</summary>
    public static DateTime? BuildDateUtc =>
        Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "BuildDateUtc")?.Value is { } v
        && DateTime.TryParseExact(v, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
               System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d)
            ? d : null;

    /// <summary>
    /// Builds made for testing carry no release number (the project default, 0.1.0), which reads as a
    /// very old version. The title says what it is instead; released builds show their real number.
    /// </summary>
    public static bool TestBuild => Version == "0.1.0";

    public static string WindowTitle => TestBuild ? $"{Name} (test build)" : $"{Name} {Version}";

    /// <summary>
    /// Where "How did it go?" sends people: a short form the owner hosts (for example a Google or
    /// Microsoft form). Empty hides the button. Nothing about the PC is added to the link; people
    /// type what they choose. This is how the launch learns without telemetry.
    /// </summary>
    public static string FeedbackUrl => "";
}
