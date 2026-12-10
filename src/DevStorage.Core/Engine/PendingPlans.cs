using System.Text.Json;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Locations;
using DevStorage.Core.Models;

namespace DevStorage.Core.Engine;

/// <summary>
/// Plans an agent or the command line made and nobody has applied yet: the window shows them with
/// Approve and Dismiss, so a plan an agent was not allowed to apply alone does not wait unseen.
/// A plan counts as done once the audit log records a run of it; expired plans are never offered.
/// </summary>
public static class PendingPlans
{
    public static IReadOnlyList<Plan> List(string planFolder, string auditPath, DateTime nowUtc)
    {
        if (!Directory.Exists(planFolder)) return [];
        var applied = AppliedPlanIds(auditPath);
        var store = new PlanStore(planFolder);
        return Directory.EnumerateFiles(planFolder, "*.json")
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .Where(id => !applied.Contains(id))
            .Select(store.Load)
            // An agent's plans only; plans saved before sources were recorded keep being offered as before.
            .Where(p => p is not null && p.ExpiresUtc > nowUtc && p.Steps.Count > 0 && p.Source is null or PlanSources.Agent)
            .Select(p => p!)
            .OrderByDescending(p => p.CreatedUtc)
            .ToList();
    }

    /// <summary>Dismissing removes the saved plan (a file this tool wrote); nothing on the disk changes.</summary>
    public static void Dismiss(string planFolder, string planId)
    {
        if (planId.Length != 32 || !planId.All(Uri.IsHexDigit)) return;
        try { File.Delete(Path.Combine(planFolder, planId + ".json")); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static HashSet<string> AppliedPlanIds(string auditPath)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(auditPath)) return ids;
        try
        {
            foreach (var line in OwnDataFile.ReadText(auditPath).Split('\n'))
            {
                if (line.Length < 2) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (doc.RootElement.TryGetProperty("planId", out var id) && id.ValueKind == JsonValueKind.String)
                        ids.Add(id.GetString()!);
                }
                catch (JsonException) { }
            }
        }
        catch (IOException) { }
        return ids;
    }

    /// <summary>
    /// The safety verdict for a saved plan, the same as `sparewise apply` uses: a step must point exactly
    /// at where its known location really is, then that location's own rule decides. A plan file edited
    /// to call some other folder "npm cache" is refused.
    /// </summary>
    public static Func<string, string, CleanupVerdict> Verdict(IEnumerable<ArtifactLocation> locations, IPathResolver resolver)
    {
        var byId = locations.GroupBy(l => l.Id).ToDictionary(g => g.Key, g => g.First());
        return (id, path) => !byId.TryGetValue(id, out var location)
            ? new CleanupVerdict { Eligibility = CleanupEligibility.Refused, Reason = "Unknown location." }
            : !SamePath(resolver.Resolve(location.PathTemplate), path)
                ? new CleanupVerdict { Eligibility = CleanupEligibility.Refused, Reason = $"The path is not where {location.DisplayName} is." }
                : CleanupSafety.Evaluate(location, path);
    }

    private static bool SamePath(string? a, string b) =>
        a is not null && string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
