using System.Text.Json;
using DevStorage.Core.Diagnostics;

namespace DevStorage.Core.Engine;

/// <summary>
/// Reads and writes the settings file (policy.json) for the settings screen.
///
/// Reading fails closed exactly like <see cref="PlanStore.LoadPolicy"/>, but also
/// says why, so the screen can tell a person their file was not used. Writing is
/// all or nothing (a temporary file, then a replace), and keeps any field this
/// version does not know, so a newer version's settings survive an older one.
/// </summary>
public static class PolicyFile
{
    private static readonly string[] KnownFields =
        ["allowUnattendedReversible", "maxUnattendedBytes", "excludedPaths", "autopilotFloorBytes", "unattendedActions"];

    /// <summary>
    /// The settings in effect, and why the file was not used if it was not. A managed policy
    /// (<see cref="ManagedPolicy.Current"/>, from the organization's registry keys) replaces the
    /// file field by field; a broken managed policy means the safe default, and says so.
    /// </summary>
    public static (Policy Policy, string? Problem) Inspect(string path) => Inspect(path, ManagedPolicy.Current);

    public static (Policy Policy, string? Problem) Inspect(string path, ManagedPolicy managed)
    {
        var (own, problem) = InspectFile(path);
        // Failing closed turns permissions off; it must not drop the person's never-touch folders too, which
        // would fail open for exactly what they asked to protect. Exclusions only ever protect more.
        if (managed.Problem is not null)
            return (Policy.ClosedKeeping(own.ExcludedPaths),
                "Your organization's policy could not be used: " + managed.Problem + " Nothing runs without a person until it is fixed.");

        return (managed.ApplyTo(own), problem);
    }

    /// <summary>The file alone, without any managed policy: what the person themselves chose.</summary>
    public static (Policy Policy, string? Problem) InspectFile(string path)
    {
        if (!File.Exists(path)) return (Policy.Default, null);

        try
        {
            using var doc = JsonDocument.Parse(OwnDataFile.ReadText(path));
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object)
                return (Policy.Default, "The settings file is not in the expected format.");

            var excluded = r.TryGetProperty("excludedPaths", out var ex)
                ? ex.EnumerateArray().Select(x => x.GetString()!).Where(x => !string.IsNullOrWhiteSpace(x)).ToList()
                : [];

            // Whatever else is wrong with the file, the valid never-touch folders in it still hold: failing closed
            // turns permissions off, and keeping protections is the closed side for them.
            var stillProtected = Policy.ClosedKeeping(excluded.Where(Planner.IsValidExclusion).ToList());

            // A relative exclusion would silently match nothing, which fails open:
            // the folder the person meant to protect would not be. Treat it as broken.
            if (excluded.FirstOrDefault(p => !Planner.IsValidExclusion(p)) is { } relative)
                return (stillProtected, $"The never-touch folder '{relative}' is not a full path, so the file was not used.");

            // An action name this version does not know would protect or allow nothing it
            // seems to: fail closed rather than guess.
            var actionCodes = r.TryGetProperty("unattendedActions", out var ua) ? ua.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : [];
            if (actionCodes.FirstOrDefault(c => SystemActions.Parse(c) is null) is { } unknown)
                return (stillProtected, $"'{unknown}' is not an action this version knows, so the file was not used.");

            return (new Policy
            {
                AllowUnattendedReversible = r.TryGetProperty("allowUnattendedReversible", out var a) && a.GetBoolean(),
                MaxUnattendedBytes = r.TryGetProperty("maxUnattendedBytes", out var m) ? m.GetInt64() : Policy.Default.MaxUnattendedBytes,
                AutopilotFloorBytes = r.TryGetProperty("autopilotFloorBytes", out var f) && f.GetInt64() > 0 ? f.GetInt64() : 0,
                ExcludedPaths = excluded,
                UnattendedActions = actionCodes.Select(c => SystemActions.Parse(c)!.Value).ToHashSet()
            }, null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or IOException or FormatException)
        {
            // A broken policy must fail closed, never open.
            return (Policy.Default, "The settings file could not be read, so it was not used.");
        }
    }

    /// <summary>
    /// Writes <paramref name="policy"/> to <paramref name="path"/>. Returns null on
    /// success, or a sentence saying why nothing was written. Refuses anything the
    /// reader would reject, so a save can never produce a file that fails closed.
    /// </summary>
    public static string? Save(string path, Policy policy)
    {
        if (policy.ExcludedPaths.FirstOrDefault(p => !Planner.IsValidExclusion(p)) is { } relative)
            return $"'{relative}' is not a full path. Choose the folder with Browse instead.";
        if (policy.MaxUnattendedBytes < 0 || policy.AutopilotFloorBytes < 0)
            return "Sizes cannot be below zero.";

        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
            Directory.CreateDirectory(directory);

            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteBoolean("allowUnattendedReversible", policy.AllowUnattendedReversible);
                w.WriteNumber("maxUnattendedBytes", policy.MaxUnattendedBytes);
                w.WriteStartArray("excludedPaths");
                foreach (var p in policy.ExcludedPaths) w.WriteStringValue(p);
                w.WriteEndArray();
                w.WriteNumber("autopilotFloorBytes", policy.AutopilotFloorBytes);
                w.WriteStartArray("unattendedActions");
                foreach (var k in policy.UnattendedActions.OrderBy(k => k)) w.WriteStringValue(SystemActions.Code(k));
                w.WriteEndArray();

                foreach (var extra in UnknownFields(path)) extra.WriteTo(w);
                w.WriteEndObject();
            }

            var temp = path + ".tmp";
            File.WriteAllBytes(temp, buffer.ToArray());
            File.Move(temp, path, overwrite: true);
            AppLog.Info("Settings saved from the settings screen");
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Could not save settings: {ex.Message}");
            return $"The settings could not be saved: {ex.Message}";
        }
    }

    /// <summary>Fields in the current file that this version does not write itself.</summary>
    private static List<JsonProperty> UnknownFields(string path)
    {
        if (!File.Exists(path)) return [];

        try
        {
            // Cloned so the properties outlive the parsed document.
            using var doc = JsonDocument.Parse(OwnDataFile.ReadText(path));
            var root = doc.RootElement.Clone();
            return root.ValueKind == JsonValueKind.Object
                ? root.EnumerateObject().Where(p => !KnownFields.Contains(p.Name)).ToList()
                : [];
        }
        catch (JsonException)
        {
            // An unreadable file has nothing worth keeping; it is replaced whole.
            return [];
        }
    }
}
