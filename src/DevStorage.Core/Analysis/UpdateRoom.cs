using System.Diagnostics;
using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace DevStorage.Core.Analysis;

/// <summary>One line of Windows Update's own history.</summary>
/// <param name="ResultCode">Windows Update's result: 2 succeeded, 3 succeeded with errors, 4 failed, 5 aborted.</param>
public sealed record UpdateHistoryEntry(DateTime Utc, string Title, int ResultCode, int HResult);

/// <summary>An update Windows could not install because the drive was full, and the room it still needs.</summary>
public sealed record UpdateRoomNeed(DateTime FailedUtc, string Title, long NeededFreeBytes, long ShortfallBytes);

/// <summary>
/// "Room for Windows Update": whether an update failed because the drive was full, read from
/// Windows Update's own history rather than guessed from free space. Only the two disk-full
/// errors count, and an update installed successfully later is no longer reported.
///
/// How much room is needed is Microsoft's published guidance, not a measurement: about 20 GB
/// free for a feature update (a new Windows version) and 10 GB for the monthly ones. Reading
/// only; the plan that makes the room comes from the ordinary planner, under the usual rules.
/// </summary>
public static class UpdateRoom
{
    /// <summary>ERROR_DISK_FULL and ERROR_HANDLE_DISK_FULL, as Windows Update reports them.</summary>
    public static readonly IReadOnlySet<int> DiskFull = new HashSet<int> { unchecked((int)0x80070070), unchecked((int)0x80070027) };

    public const long MonthlyUpdateBytes = 10L * 1024 * 1024 * 1024;
    public const long FeatureUpdateBytes = 20L * 1024 * 1024 * 1024;

    /// <summary>Older failures are not reported: Windows has likely moved on to a newer update.</summary>
    public static readonly TimeSpan LookBack = TimeSpan.FromDays(30);

    private const int Succeeded = 2, SucceededWithErrors = 3, Failed = 4;

    public static UpdateRoomNeed? Check(IEnumerable<UpdateHistoryEntry> history, long freeBytes, DateTime nowUtc)
    {
        var entries = history.ToList();
        var failure = entries
            .Where(e => DiskFull.Contains(e.HResult) && nowUtc - e.Utc <= LookBack)
            .Where(f => !entries.Any(e => e.Utc > f.Utc && e.Title == f.Title && e.ResultCode is Succeeded or SucceededWithErrors))
            .OrderByDescending(e => e.Utc)
            .FirstOrDefault();
        if (failure is null) return null;

        var needed = IsFeatureUpdate(failure.Title) ? FeatureUpdateBytes : MonthlyUpdateBytes;
        return new UpdateRoomNeed(failure.Utc, failure.Title, needed, Math.Max(0, needed - freeBytes));
    }

    /// <summary>A new Windows version rather than a monthly update, by the words Windows Update uses.</summary>
    internal static bool IsFeatureUpdate(string title) =>
        title.Contains("Feature update", StringComparison.OrdinalIgnoreCase) ||
        title.Contains("Windows 11, version", StringComparison.OrdinalIgnoreCase) && !title.Contains("Cumulative", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Windows Update's installs over the look-back period, from the System event log, where its client
    /// writes each install's result (19 installed, 20 failed with its error code; its Operational log
    /// has only downloads),
    /// read with Windows' own wevtutil, so no extra library and nothing that needs COM. Readable
    /// without administrator rights. Empty where it cannot be read.
    /// </summary>
    public static IReadOnlyList<UpdateHistoryEntry> ReadHistory(int max = 200)
    {
        if (!OperatingSystem.IsWindows()) return [];
        try
        {
            var start = new ProcessStartInfo("wevtutil.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            start.ArgumentList.Add("qe");
            start.ArgumentList.Add("System");
            start.ArgumentList.Add("/q:*[System[Provider[@Name='Microsoft-Windows-WindowsUpdateClient'] and (EventID=19 or EventID=20) and " +
                                   $"TimeCreated[timediff(@SystemTime) <= {(long)LookBack.TotalMilliseconds}]]]");
            start.ArgumentList.Add($"/c:{max}");
            start.ArgumentList.Add("/rd:true");
            start.ArgumentList.Add("/f:xml");

            using var process = Process.Start(start);
            if (process is null) return [];
            var errors = process.StandardError.ReadToEndAsync();
            var xml = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(15_000))
            {
                try { process.Kill(); } catch (InvalidOperationException) { }
                return [];
            }
            _ = errors.Wait(2_000);
            return process.ExitCode == 0 ? ParseEvents(xml) : [];
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return [];
        }
    }

    /// <summary>wevtutil's XML: a run of Event elements with no root, so they are wrapped in one.</summary>
    internal static IReadOnlyList<UpdateHistoryEntry> ParseEvents(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return [];
        XElement root;
        try { root = XElement.Parse("<Events>" + xml + "</Events>"); }
        catch (XmlException) { return []; }

        var entries = new List<UpdateHistoryEntry>();
        foreach (var ev in root.Elements().Where(e => e.Name.LocalName == "Event"))
        {
            var system = ev.Elements().FirstOrDefault(e => e.Name.LocalName == "System");
            var id = system?.Elements().FirstOrDefault(e => e.Name.LocalName == "EventID")?.Value;
            var time = system?.Elements().FirstOrDefault(e => e.Name.LocalName == "TimeCreated")?.Attribute("SystemTime")?.Value;
            if (id is not ("19" or "20") ||
                !DateTime.TryParse(time, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var utc))
                continue;

            string? title = null, error = null;
            foreach (var d in ev.Descendants().Where(e => e.Name.LocalName == "Data"))
            {
                var name = (string?)d.Attribute("Name");
                if (string.Equals(name, "updateTitle", StringComparison.OrdinalIgnoreCase)) title = d.Value;
                else if (string.Equals(name, "errorCode", StringComparison.OrdinalIgnoreCase)) error = d.Value;
            }

            entries.Add(new UpdateHistoryEntry(DateTime.SpecifyKind(utc, DateTimeKind.Utc), title ?? "",
                id == "19" ? Succeeded : Failed, id == "20" && error is not null ? ErrorCode(error) : 0));
        }
        return entries;
    }

    /// <summary>"0x80070070" (or the same number in decimal) as an HRESULT.</summary>
    internal static int ErrorCode(string text)
    {
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            uint.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
            return unchecked((int)hex);
        return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) && n >= int.MinValue && n <= uint.MaxValue
            ? unchecked((int)(uint)(n & 0xFFFFFFFF))
            : 0;
    }
}
