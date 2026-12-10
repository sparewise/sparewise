using DevStorage.Core.Cleanup;
using DevStorage.Core.History;
using DevStorage.Core.Locations;
using DevStorage.Core.Models;

namespace DevStorage.Core.Engine;

/// <summary>Turns scan results into engine items, attaching the evidence for each.</summary>
public static class ItemBuilder
{
    public static IReadOnlyList<Item> Build(
        IReadOnlyList<ScanResult> results,
        IReadOnlyList<ArtifactLocation> locations,
        IReadOnlyDictionary<string, RegrowthEstimate>? regrowth = null,
        DevStorage.Core.Scanning.LastAccessAvailability lastAccess = DevStorage.Core.Scanning.LastAccessAvailability.Unknown)
    {
        var byId = locations.ToDictionary(l => l.Id);
        var items = new List<Item>();

        foreach (var result in results.Where(r => r.Exists && r.SizeBytes > 0))
        {
            if (!byId.TryGetValue(result.LocationId, out var location)) continue;

            var proofs = new List<RestoreProof>();

            if (location.RegeneratesAutomatically)
                proofs.Add(new RestoreProof(RestoreProofKind.Regenerates, $"{location.DisplayName} is rebuilt by its tool on next use."));

            if (UninstallRoutes.For(location.Id) is { } route)
                proofs.Add(new RestoreProof(RestoreProofKind.UninstallRoute, route));

            var verdict = CleanupSafety.Evaluate(location, result.ResolvedPath);

            // Removable needs both: the safety rules allow it, and there is proof
            // it regenerates. An uninstall route is a different action (the
            // tool's own uninstaller), never a removal by this engine.
            var removable = verdict.CanDelete && proofs.Any(p => p.Kind == RestoreProofKind.Regenerates);

            items.Add(new Item
            {
                Id = location.Id,
                Name = location.DisplayName,
                Category = location.Category,
                Path = result.ResolvedPath,
                Bytes = result.SizeBytes,
                Proofs = proofs,
                Removable = removable,
                Reason = verdict.Reason,
                ComesBackByDownload = location.Category is ArtifactCategory.PackageCache or ArtifactCategory.AiModels,
                LastUsedUtc = DevStorage.Core.Scanning.LastAccessTracking.EffectiveTimestamp(
                    result.LastAccessUtc, result.LastWriteUtc, lastAccess, result.LargestFileAccessUtc).When,
                LastingSaving30Days = regrowth is not null && regrowth.TryGetValue(location.Id, out var growth)
                    ? growth.LastingSaving(result.SizeBytes)
                    : null
            });
        }

        return items;
    }
}
