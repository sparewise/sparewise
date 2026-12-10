using DevStorage.Core.Locations;
using DevStorage.Core.Reporting;
using DevStorage.Core.Scanning;

/// <summary>
/// "Why is my drive full?": the same overview the window's Home shows, from a fresh scan of the
/// known locations (a second or two), as one sentence or JSON for agents.
/// </summary>
internal static partial class Commands
{
    private static async Task<int> OverviewAsync(bool json)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var drive = new DriveCapacityReader().ForPath(Path.GetPathRoot(profile)!);
        if (drive is null) { Console.Error.WriteLine("sparewise: " + CliText.T("the system drive could not be read.")); return 3; }

        var locations = CompositeLocationProvider.Default.GetLocations();
        var results = await new KnownLocationScanner(locations).ScanAsync();
        var overview = StorageOverview.Build(drive, results, locations);

        if (!json)
        {
            Console.WriteLine(overview.Describe());
            foreach (var item in overview.Biggest.Take(8))
                Console.WriteLine($"  {StorageOverview.Size(item.Bytes),10}  {item.Name}{(item.SafeToClear ? "  " + CliText.T("(rebuilds by itself)") : "")}");
            return 0;
        }

        return Json(w =>
        {
            w.WriteStartObject();
            w.WriteString("schema", "devstorage.overview/1");
            w.WriteString("drive", overview.Drive);
            w.WriteNumber("totalBytes", overview.TotalBytes);
            w.WriteNumber("freeBytes", overview.FreeBytes);
            w.WriteNumber("percentFull", overview.PercentFull);
            w.WriteString("summary", overview.Describe());
            w.WriteStartArray("parts");
            foreach (var s in overview.Slices)
            {
                w.WriteStartObject();
                w.WriteString("part", s.Part.ToString());
                w.WriteString("label", StorageOverview.Label(s.Part));
                w.WriteNumber("bytes", s.Bytes);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteNumber("safeToClearBytes", overview.SafeToClearBytes);
            w.WriteStartArray("biggest");
            foreach (var item in overview.Biggest.Take(15))
            {
                w.WriteStartObject();
                w.WriteString("id", item.Id);
                w.WriteString("name", item.Name);
                w.WriteNumber("bytes", item.Bytes);
                w.WriteBoolean("safeToClear", item.SafeToClear);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        });
    }
}
