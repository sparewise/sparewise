using System.Text;
using System.Text.Json;
using DevStorage.Core.Cleanup;
using DevStorage.Core.History;
using DevStorage.Core.Locations;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Reporting;

/// <summary>
/// The scan as JSON, for AI agents and scripts rather than people.
///
/// The format is versioned by <see cref="Schema"/>; fields are only ever added
/// within a version, never renamed or removed, so an agent written against v1
/// keeps working. Written with Utf8JsonWriter rather than reflection so it
/// survives trimming in the published CLI.
///
/// Everything here is data. Paths and names come from the user's disk and can
/// contain anything, so they are only ever emitted as JSON string values, and
/// nothing in the output is phrased as an instruction to whoever reads it.
/// </summary>
public static class MachineReport
{
    public const string Schema = "devstorage.scan/1";

    public static string Build(
        IReadOnlyList<ScanResult> results,
        IReadOnlyList<ArtifactLocation> locations,
        IReadOnlyList<DriveCapacity> drives,
        LastAccessAvailability lastAccess,
        DateTime takenAtUtc,
        TimeSpan duration,
        string toolVersion,
        IReadOnlyDictionary<string, RegrowthEstimate>? regrowth = null,
        long heldBytes = 0)
    {
        var byId = locations.ToDictionary(l => l.Id);
        using var buffer = new MemoryStream();

        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteString("schema", Schema);
            json.WriteString("toolVersion", toolVersion);
            json.WriteString("takenAtUtc", takenAtUtc.ToUniversalTime());
            json.WriteNumber("durationSeconds", Math.Round(duration.TotalSeconds, 2));
            json.WriteString("lastAccessTracking", lastAccess.ToString());
            json.WriteBoolean("modifiesDisk", false);

            json.WriteStartArray("drives");
            foreach (var drive in drives)
            {
                json.WriteStartObject();
                json.WriteString("name", drive.Name);
                json.WriteNumber("totalBytes", drive.TotalBytes);
                json.WriteNumber("freeBytes", drive.FreeBytes);
                json.WriteEndObject();
            }
            json.WriteEndArray();

            long total = 0, regenerating = 0, deletable = 0;

            json.WriteStartArray("items");
            foreach (var result in results.Where(r => r.Exists))
            {
                if (!byId.TryGetValue(result.LocationId, out var location)) continue;

                var verdict = CleanupSafety.Evaluate(location, result.ResolvedPath);
                var (usedAt, isUsage) = LastAccessTracking.EffectiveTimestamp(
                    result.LastAccessUtc, result.LastWriteUtc, lastAccess, result.LargestFileAccessUtc);

                total += result.SizeBytes;
                if (location.RegeneratesAutomatically) regenerating += result.SizeBytes;
                if (verdict.CanDelete) deletable += result.SizeBytes;

                json.WriteStartObject();
                json.WriteString("id", location.Id);
                json.WriteString("name", location.DisplayName);
                json.WriteString("category", location.Category.ToString());
                json.WriteString("path", result.ResolvedPath);
                json.WriteNumber("bytes", result.SizeBytes);
                json.WriteNumber("files", result.FileCount);

                if (usedAt is { } at)
                {
                    json.WriteString("lastUsedUtc", at.ToUniversalTime());
                    // "modified" means access times are not recorded here, so the
                    // date is a lower bound on use, not a measurement of it.
                    json.WriteString("lastUsedBasis", isUsage ? "accessed" : "modified");
                }

                json.WriteBoolean("regeneratesAutomatically", location.RegeneratesAutomatically);
                json.WriteBoolean("deletable", verdict.CanDelete);
                json.WriteString("verdict", verdict.Eligibility.ToString());
                json.WriteString("verdictReason", verdict.Reason);

                if (location.CleanupCommand is { } command) json.WriteString("toolCleanupCommand", command);
                if (UninstallRoutes.For(location.Id) is { } route) json.WriteString("uninstallRoute", route);
                if (location.DocsUrl is { } docs) json.WriteString("docsUrl", docs);

                if (SelfCleaningTable.For(location.Id) is { } self)
                {
                    json.WriteStartObject("selfCleaning");
                    json.WriteString("status", self.Status.ToString());
                    json.WriteString("detail", self.Detail);
                    json.WriteEndObject();
                }

                if (regrowth is not null && regrowth.TryGetValue(location.Id, out var growth))
                {
                    json.WriteStartObject("regrowth");
                    json.WriteNumber("bytesPerDay", Math.Round(growth.BytesPerDay));
                    json.WriteString("basis", growth.Basis.ToString());
                    json.WriteNumber("lastingSaving30DaysBytes", growth.LastingSaving(result.SizeBytes));
                    json.WriteEndObject();
                }

                if (result.ErrorNote is { } note) json.WriteString("errorNote", note);
                // Some folders could not be read: the size is a floor, said so per item and in the totals.
                if (result.DeniedDirectories > 0)
                {
                    json.WriteBoolean("partlyMeasured", true);
                    json.WriteNumber("unreadableFolders", result.DeniedDirectories);
                }
                json.WriteEndObject();
            }
            json.WriteEndArray();

            json.WriteStartObject("totals");
            json.WriteNumber("bytes", total);
            json.WriteNumber("regeneratingBytes", regenerating);
            // What the delete rules allow, the figure to quote as "can be freed": regeneratingBytes also holds folders
            // that rebuild but are never removed whole (Temp).
            json.WriteNumber("deletableBytes", deletable);
            // Moved into the undo window: gone from its location but still on the
            // disk until released. Reported so held data never looks deleted.
            json.WriteNumber("heldInUndoWindowBytes", heldBytes);
            var partly = results.Count(r => r.Exists && r.DeniedDirectories > 0);
            json.WriteBoolean("partlyMeasured", partly > 0);
            json.WriteNumber("partlyMeasuredLocations", partly);
            json.WriteEndObject();

            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
