using System.Text;
using System.Text.RegularExpressions;
using DevStorage.Core.Diagnostics;

namespace DevStorage.Core.Budgets;

/// <summary>What is set for Gradle's cache cleanup, as found on disk.</summary>
public enum GradleRetentionState
{
    /// <summary>No Gradle home: Gradle has not been used here.</summary>
    NoGradle,

    /// <summary>Gradle's own defaults apply (30 days downloaded, 7 days built).</summary>
    Defaults,

    /// <summary>This tool's init script is in place.</summary>
    SetHere,

    /// <summary>Another init script already sets cache cleanup; it is left alone.</summary>
    SetElsewhere
}

public sealed record GradleRetentionStatus(
    GradleRetentionState State, string GradleHome, int? DownloadedDays, int? CreatedDays, string? OtherScript);

/// <summary>
/// Keeps Gradle's cache from growing back by using Gradle's own setting: how many
/// days an unused entry is kept before Gradle removes it by itself. Gradle 8.0 and
/// later read this from an init script in the Gradle home's init.d folder, which
/// is the only supported place for it (docs.gradle.org, "Gradle-managed
/// Directories", cache cleanup).
///
/// Only ever writes one file, marked as this tool's, and undo deletes only that
/// file. If any other init script already configures cleanup, nothing is written:
/// two scripts setting the same values would leave the result to load order.
/// The script checks the Gradle version first, so older Gradle ignores it rather
/// than failing the build.
/// </summary>
public static class GradleRetention
{
    public const string FileName = "devstorage-cache-retention.init.gradle";
    public const string Marker = "// Written by Sparewise.";

    /// <summary>Gradle's documented defaults.</summary>
    public const int DefaultDownloadedDays = 30;
    public const int DefaultCreatedDays = 7;

    public const int MinimumDays = 1;
    public const int MaximumDays = 365;

    private static readonly Regex Days = new(@"(downloadedResources|createdResources)\.removeUnusedEntriesAfterDays\s*=\s*(\d+)");

    /// <summary>GRADLE_USER_HOME when set, as Gradle itself does; otherwise ~/.gradle.</summary>
    public static string DefaultGradleHome()
    {
        var overridden = Environment.GetEnvironmentVariable("GRADLE_USER_HOME");
        return !string.IsNullOrWhiteSpace(overridden) && Path.IsPathRooted(overridden)
            ? overridden
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gradle");
    }

    public static GradleRetentionStatus Read(string gradleHome)
    {
        if (!Directory.Exists(gradleHome))
            return new(GradleRetentionState.NoGradle, gradleHome, null, null, null);

        var initD = Path.Combine(gradleHome, "init.d");
        var ours = Path.Combine(initD, FileName);

        if (Directory.Exists(initD))
        {
            foreach (var script in Directory.EnumerateFiles(initD))
            {
                if (string.Equals(Path.GetFileName(script), FileName, StringComparison.OrdinalIgnoreCase)) continue;
                if (!script.EndsWith(".gradle", StringComparison.OrdinalIgnoreCase) &&
                    !script.EndsWith(".gradle.kts", StringComparison.OrdinalIgnoreCase)) continue;

                var text = ReadSmall(script);
                if (text is not null && text.Contains("RemoveUnusedEntries", StringComparison.OrdinalIgnoreCase))
                    return new(GradleRetentionState.SetElsewhere, gradleHome, null, null, script);
            }
        }

        if (File.Exists(ours) && ReadSmall(ours) is { } content && content.Contains(Marker, StringComparison.Ordinal))
        {
            int? downloaded = null, created = null;
            foreach (Match m in Days.Matches(content))
            {
                var value = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                if (m.Groups[1].Value == "downloadedResources") downloaded = value; else created = value;
            }
            return new(GradleRetentionState.SetHere, gradleHome, downloaded, created, null);
        }

        return new(GradleRetentionState.Defaults, gradleHome, DefaultDownloadedDays, DefaultCreatedDays, null);
    }

    /// <summary>The script that sets the given retention, exactly as it is written.</summary>
    public static string Script(int downloadedDays, int createdDays) =>
        $$"""
        {{Marker}} Delete this file to go back to Gradle's defaults
        // (30 days for downloaded files, 7 for files Gradle built).
        // Gradle removes cache entries unused for longer than this, by itself.
        import org.gradle.util.GradleVersion

        if (GradleVersion.current() >= GradleVersion.version("8.0")) {
            beforeSettings { settings ->
                settings.caches {
                    downloadedResources.removeUnusedEntriesAfterDays = {{downloadedDays}}
                    createdResources.removeUnusedEntriesAfterDays = {{createdDays}}
                }
            }
        }

        """;

    /// <summary>Writes the script. Returns null on success, or why nothing was written.</summary>
    public static string? Apply(string gradleHome, int downloadedDays, int createdDays)
    {
        if (downloadedDays is < MinimumDays or > MaximumDays || createdDays is < MinimumDays or > MaximumDays)
            return $"Days must be between {MinimumDays} and {MaximumDays}.";

        var status = Read(gradleHome);
        switch (status.State)
        {
            case GradleRetentionState.NoGradle:
                return "Gradle has not been used on this computer, so there is nothing to limit.";
            case GradleRetentionState.SetElsewhere:
                return $"Gradle's cache cleanup is already set in {status.OtherScript}. It was left as it is.";
        }

        try
        {
            var initD = Path.Combine(gradleHome, "init.d");
            Directory.CreateDirectory(initD);
            var target = Path.Combine(initD, FileName);
            var temp = target + ".tmp";
            File.WriteAllText(temp, Script(downloadedDays, createdDays), new UTF8Encoding(false));
            File.Move(temp, target, overwrite: true);
            AppLog.Info($"Gradle retention set: {downloadedDays} days downloaded, {createdDays} days built");
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Could not write the Gradle setting: {ex.Message}";
        }
    }

    /// <summary>Removes this tool's script, and only if it is this tool's. Returns null on success.</summary>
    public static string? Reset(string gradleHome)
    {
        var target = Path.Combine(gradleHome, "init.d", FileName);
        if (!File.Exists(target)) return null;

        if (ReadSmall(target) is not { } text || !text.Contains(Marker, StringComparison.Ordinal))
            return $"{target} was not written by Sparewise, so it was left alone.";

        try
        {
            File.Delete(target);
            AppLog.Info("Gradle retention reset to Gradle's defaults");
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"Could not remove the Gradle setting: {ex.Message}";
        }
    }

    /// <summary>
    /// Init scripts are small; anything large is not read at all. Read without
    /// touching access times: other scripts are the person's own files.
    /// </summary>
    private static string? ReadSmall(string path)
    {
        try
        {
            if (new FileInfo(path).Length > 256 * 1024) return null;
            using var stream = Scanning.AccessTimePreservingFile.OpenRead(path);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
