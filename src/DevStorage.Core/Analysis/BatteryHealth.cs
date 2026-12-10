using System.Xml.Linq;

namespace DevStorage.Core.Analysis;

/// <summary>One battery: what it held when new, what it holds now, and how many times it has been charged.</summary>
public sealed record BatteryInfo(string Name, long DesignMilliwattHours, long FullChargeMilliwattHours, int? CycleCount)
{
    /// <summary>What it holds now as a share of new, 0-100 (rounded). Null when Windows gave no design capacity.</summary>
    public int? HealthPercent => DesignMilliwattHours > 0
        ? (int)Math.Round(Math.Min(100.0, 100.0 * FullChargeMilliwattHours / DesignMilliwattHours)) : null;
}

/// <summary>
/// Laptop battery wear from Windows' own battery report (powercfg /batteryreport), which needs no administrator
/// rights and reads nothing personal. A battery holding much less than when new runs out sooner however the PC
/// is set up; that is wear, not a program draining it.
/// </summary>
public static class BatteryHealth
{
    /// <summary>The Windows extras row for a battery, in the window's words (translated there).</summary>
    public const string ItemName = "Battery";
    public const string ItemExplanation = "How much charge the battery holds now compared with when it was new. Below 80% it runs out noticeably sooner, whatever the settings.";
    public const string ItemRouteLabel = "Open Power & battery in Settings";

    /// <summary>Below this share of the design capacity, a battery is worn enough to mention.</summary>
    public const int WornBelowPercent = 80;

    /// <summary>The batteries in a battery report's XML; empty when it lists none (a desktop PC).</summary>
    public static IReadOnlyList<BatteryInfo> Parse(string xml)
    {
        var doc = XDocument.Parse(xml);
        long Number(XElement b, string name) => long.TryParse(b.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value, out var n) ? n : 0;
        string Text(XElement b, string name) => b.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() ?? "";
        return doc.Descendants().Where(e => e.Name.LocalName == "Battery")
            .Select(b =>
            {
                var name = string.Join(" ", new[] { Text(b, "Manufacturer"), Text(b, "Id") }.Where(s => s.Length > 0));
                var cycles = int.TryParse(Text(b, "CycleCount"), out var c) && c > 0 ? c : (int?)null;
                return new BatteryInfo(name.Length > 0 ? name : "Battery", Number(b, "DesignCapacity"), Number(b, "FullChargeCapacity"), cycles);
            })
            .Where(b => b.DesignMilliwattHours > 0 || b.FullChargeMilliwattHours > 0)
            .ToList();
    }

    /// <summary>This PC's batteries; empty off Windows, on a desktop, or when the report could not be made.</summary>
    public static IReadOnlyList<BatteryInfo> Read()
    {
        if (!OperatingSystem.IsWindows()) return [];
        var file = Path.Combine(Path.GetTempPath(), "sparewise-battery-" + Guid.NewGuid().ToString("N") + ".xml");
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powercfg.exe", $"/batteryreport /xml /output \"{file}\"")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
            });
            if (p is null) return [];
            p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(20_000)) { try { p.Kill(); } catch (InvalidOperationException) { } return []; }
            return File.Exists(file) ? Parse(OwnDataFile.ReadText(file)) : [];   // our own temporary report
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or System.Xml.XmlException or UnauthorizedAccessException)
        {
            Diagnostics.AppLog.Warn($"Battery report could not be read: {ex.Message}");
            return [];
        }
        finally { try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }
}
