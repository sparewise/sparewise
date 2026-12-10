using System.Text.Json;
using DevStorage.Core.Engine;

namespace DevStorage.Core.Budgets;

public enum DockerCacheSituation { NoSettingsFile, NoLimitSet, CleanupOff, DefaultLimit, LimitSet, Unreadable }

public sealed record DockerBuildCacheStatus(bool ConfigFound, string ConfigPath, bool? GcEnabled, string? Limit, DockerCacheSituation Situation)
{
    /// <summary>What is set and where to change it, in English.</summary>
    public string Advice => Describe(Wording.English);

    /// <summary>What is set and where to change it, in the words <paramref name="say"/> gives.</summary>
    public string Describe(Wording.Say say)
    {
        var what = Situation switch
        {
            DockerCacheSituation.NoSettingsFile => say("No Docker engine settings file here, so Docker's own default applies."),
            DockerCacheSituation.NoLimitSet => say("No build cache limit is set, so Docker's own default applies."),
            DockerCacheSituation.CleanupOff => say("Build cache cleanup is turned off, so the cache only grows."),
            DockerCacheSituation.DefaultLimit => say("Cleanup is on with Docker's default limit."),
            // Limit is "name = value" as written in the file (kept for --json); people read only the size.
            DockerCacheSituation.LimitSet when Limit!.StartsWith("defaultReservedSpace", StringComparison.Ordinal) =>
                say("Docker always lets the build cache keep at least {0} before cleaning it.", ReadableSize),
            DockerCacheSituation.LimitSet => say("Docker keeps the build cache within {0}.", ReadableSize),
            _ => say("The Docker engine settings file could not be read.")
        };
        return what + " " + say("Change it in Docker Desktop: Settings > Docker Engine, under \"builder\" > \"gc\".");
    }

    /// <summary>The size part of <see cref="Limit"/>, with a space before the unit: "20GB" reads as "20 GB".</summary>
    private string ReadableSize
    {
        get
        {
            var limit = Limit ?? "";
            var value = limit[(limit.IndexOf('=') + 1)..].Trim();
            var m = System.Text.RegularExpressions.Regex.Match(value, @"^(\d+(?:\.\d+)?)\s*([A-Za-z]+)$");
            return m.Success ? $"{m.Groups[1].Value} {m.Groups[2].Value}" : value;
        }
    }
}

/// <summary>
/// Reports Docker's build cache limit (BuildKit garbage collection) from the
/// engine settings file, read only. Docker Desktop keeps those settings in
/// ~/.docker/daemon.json and edits them under Settings > Docker Engine.
///
/// This tool never writes that file: the key names have changed between Docker
/// versions (defaultKeepStorage, then defaultReservedSpace and policies), and a
/// file Docker cannot parse stops Docker from starting. So it says what is set and
/// where to change it, and nothing more (docs.docker.com, "Build garbage collection").
/// </summary>
public static class DockerBuildCacheLimit
{
    public static string DefaultConfigPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".docker", "daemon.json");

    public static DockerBuildCacheStatus Read(string configPath)
    {
        if (!File.Exists(configPath))
            return new(false, configPath, null, null, DockerCacheSituation.NoSettingsFile);

        try
        {
            using var stream = Scanning.AccessTimePreservingFile.OpenRead(configPath);
            using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });

            if (!doc.RootElement.TryGetProperty("builder", out var builder) ||
                !builder.TryGetProperty("gc", out var gc) || gc.ValueKind != JsonValueKind.Object)
            {
                return new(true, configPath, null, null, DockerCacheSituation.NoLimitSet);
            }

            bool? enabled = gc.TryGetProperty("enabled", out var e) && e.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? e.GetBoolean()
                : null;

            // Older and newer Docker use different names; whichever is present is shown as written.
            string? limit = null;
            foreach (var key in new[] { "defaultKeepStorage", "defaultReservedSpace", "defaultMaxUsedSpace" })
            {
                if (gc.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String)
                {
                    limit = $"{key} = {v.GetString()}";
                    break;
                }
            }

            var situation = enabled == false ? DockerCacheSituation.CleanupOff
                : limit is null ? DockerCacheSituation.DefaultLimit
                : DockerCacheSituation.LimitSet;

            return new(true, configPath, enabled, limit, situation);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new(true, configPath, null, null, DockerCacheSituation.Unreadable);
        }
    }
}
