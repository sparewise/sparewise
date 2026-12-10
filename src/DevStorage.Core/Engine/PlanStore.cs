using System.Text;
using System.Text.Json;
using DevStorage.Core.Diagnostics;

namespace DevStorage.Core.Engine;

/// <summary>
/// Persists plans between "plan" and "apply", and reads the policy file.
/// Reflection-free JSON so it survives trimming.
/// </summary>
public sealed class PlanStore
{
    private readonly string _folder;

    public PlanStore(string folder) => _folder = folder;

    public static string DefaultFolder => Path.Combine(AppPaths.DataDirectory, "plans");
    public static string DefaultPolicyPath => Path.Combine(AppPaths.DataDirectory, "policy.json");
    public static string DefaultAuditPath => Path.Combine(AppPaths.DataDirectory, "audit.jsonl");

    public void Save(Plan plan)
    {
        Directory.CreateDirectory(_folder);

        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteString("id", plan.Id);
            json.WriteString("createdUtc", plan.CreatedUtc);
            json.WriteString("expiresUtc", plan.ExpiresUtc);
            json.WriteNumber("targetBytes", plan.TargetBytes);
            if (plan.Source is not null) json.WriteString("source", plan.Source);
            json.WriteStartArray("steps");
            foreach (var s in plan.Steps)
            {
                json.WriteStartObject();
                json.WriteString("itemId", s.ItemId);
                json.WriteString("name", s.Name);
                json.WriteString("path", s.Path);
                json.WriteNumber("bytes", s.Bytes);
                json.WriteString("action", s.Action.ToString());
                json.WriteString("reason", s.Reason);
                if (s.FreesNowBytes != 0) json.WriteNumber("freesNowBytes", s.FreesNowBytes);
                if (s.OnlyIfShort) json.WriteBoolean("onlyIfShort", true);
                if (s.VerifiedCopy is not null) json.WriteString("verifiedCopy", s.VerifiedCopy);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }

        File.WriteAllBytes(Path.Combine(_folder, plan.Id + ".json"), buffer.ToArray());
    }

    /// <summary>Deletes saved plans that expired more than a day ago.</summary>
    public void RemoveExpired(DateTime? nowUtc = null)
    {
        if (!Directory.Exists(_folder)) return;
        var cutoff = (nowUtc ?? DateTime.UtcNow).AddDays(-1);

        foreach (var file in Directory.EnumerateFiles(_folder, "*.json"))
        {
            var id = Path.GetFileNameWithoutExtension(file);
            if (Load(id) is { } plan && plan.ExpiresUtc < cutoff)
            {
                try { File.Delete(file); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    public Plan? Load(string id)
    {
        // Plan IDs are hex GUIDs; anything else is not a plan file name we wrote.
        if (id.Length != 32 || !id.All(Uri.IsHexDigit)) return null;

        var file = Path.Combine(_folder, id + ".json");
        if (!File.Exists(file)) return null;

        try
        {
            using var doc = JsonDocument.Parse(OwnDataFile.ReadText(file));
            var r = doc.RootElement;

            return new Plan
            {
                Id = r.GetProperty("id").GetString()!,
                CreatedUtc = r.GetProperty("createdUtc").GetDateTime().ToUniversalTime(),
                ExpiresUtc = r.GetProperty("expiresUtc").GetDateTime().ToUniversalTime(),
                TargetBytes = r.GetProperty("targetBytes").GetInt64(),
                Source = r.TryGetProperty("source", out var source) ? source.GetString() : null,
                Steps = r.GetProperty("steps").EnumerateArray().Select(s => new PlanStep
                {
                    ItemId = s.GetProperty("itemId").GetString()!,
                    Name = s.GetProperty("name").GetString()!,
                    Path = s.GetProperty("path").GetString()!,
                    Bytes = s.GetProperty("bytes").GetInt64(),
                    Action = Enum.Parse<ActionKind>(s.GetProperty("action").GetString()!),
                    Reason = s.GetProperty("reason").GetString()!,
                    FreesNowBytes = s.TryGetProperty("freesNowBytes", out var now) ? now.GetInt64() : 0,
                    OnlyIfShort = s.TryGetProperty("onlyIfShort", out var spare) && spare.GetBoolean(),
                    VerifiedCopy = s.TryGetProperty("verifiedCopy", out var copy) ? copy.GetString() : null
                }).ToList()
            };
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException
                                      or ArgumentException or FormatException or IOException)
        {
            AppLog.Warn($"Unreadable plan '{file}': {ex.Message}");
            return null;
        }
    }

    /// <summary>The policy, or the default (nothing unattended) if the file is missing or unreadable.</summary>
    public static Policy LoadPolicy(string path)
    {
        ManagedPolicy.LogOnce();
        var (policy, problem) = PolicyFile.Inspect(path);
        if (problem is not null) AppLog.Warn($"Policy {path}: {problem} Using the safe default.");
        if (AgentPause.Until(path, DateTime.UtcNow) is { } until) AppLog.Info($"Agents are paused from the window until {until:u}; nothing runs unattended.");
        return AgentPause.ApplyTo(policy, path, DateTime.UtcNow);
    }
}
