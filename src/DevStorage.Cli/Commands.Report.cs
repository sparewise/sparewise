using System.Diagnostics;
using DevStorage.Core.Engine;
using DevStorage.Core.Cleanup;

/// <summary>
/// Scheduled reports for many machines: each one writes its status into a shared folder on a
/// schedule, and one command reads the folder back as a single summary. A Windows scheduled task
/// for the signed-in person does the writing, so no administrator rights and no service.
/// </summary>
internal static partial class Commands
{
    private const string ReportTaskName = @"Sparewise\Status report";

    private static async Task<int> ReportAsync(string[] args, bool json, UndoWindow undo)
    {
        if (args.Contains("--unschedule", StringComparer.OrdinalIgnoreCase))
        {
            var (ok, output) = Schtasks(["/Delete", "/TN", ReportTaskName, "/F"]);
            Console.WriteLine(ok ? CliText.T("Scheduled report removed.") : CliText.T("No scheduled report to remove. ") + output.Trim());
            return ok ? 0 : 3;
        }

        if (ValueAfter(args, "--summary") is { } summaryFolder)
        {
            // Alert levels: the organization's policy, unless given here.
            var fromPolicy = StatusReports.Thresholds.FromPolicy(ManagedPolicy.Current);
            long? freeBelow = fromPolicy.FreeBelowBytes;
            double? daysBelow = fromPolicy.DaysUntilFullBelow;
            if (ValueAfter(args, "--free-below") is { } fb)
            {
                if (ParseSize(fb) is not { } parsed) { Console.Error.WriteLine(CliText.T("--free-below needs a size, for example 20GB.")); return 2; }
                freeBelow = parsed > 0 ? parsed : null;
            }
            if (ValueAfter(args, "--days-below") is { } db)
            {
                if (!double.TryParse(db, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var days) || days < 0) { Console.Error.WriteLine(CliText.T("--days-below needs a number of days, for example 30.")); return 2; }
                daysBelow = days > 0 ? days : null;
            }
            var thresholds = new StatusReports.Thresholds(freeBelow, daysBelow);
            var folderFull = Path.GetFullPath(summaryFolder);
            var rows = StatusReports.Read(folderFull, DateTime.UtcNow, thresholds);

            if (ValueAfter(args, "--html") is { } htmlPath)
            {
                var page = FleetReportHtml.Render(rows, folderFull, DateTime.UtcNow, thresholds);
                var htmlTarget = Path.GetFullPath(htmlPath);
                await File.WriteAllTextAsync(htmlTarget, page);
                Console.WriteLine(CliText.F("Fleet report written to {0}", htmlTarget));
                return 0;
            }
            if (ValueAfter(args, "--csv") is { } csvPath)
            {
                var csvTarget = Path.GetFullPath(csvPath);
                await File.WriteAllTextAsync(csvTarget, FleetReportCsv.Render(rows), new System.Text.UTF8Encoding(false));
                Console.WriteLine(CliText.F("Fleet CSV written to {0} ({1} machine(s); open in Excel or Power BI)", csvTarget, rows.Count));
                return 0;
            }
            return ReportSummary(folderFull, rows, thresholds, json);
        }

        if (ValueAfter(args, "--to") is not { } to)
        {
            Console.Error.WriteLine(CliText.T("Usage: report --to FOLDER [--schedule daily|weekly]   writes this machine's status there"));
            Console.Error.WriteLine(CliText.T("       report --summary FOLDER [--json]                one line per machine, most in need first"));
            Console.Error.WriteLine(CliText.T("       report --summary FOLDER --html REPORT.html      the same as a web page to open or share"));
            Console.Error.WriteLine(CliText.T("       report --summary FOLDER --csv REPORT.csv        the same as CSV for Excel or Power BI"));
            Console.Error.WriteLine(CliText.T("       ... [--free-below 20GB] [--days-below 30]        alert levels (else the organization's policy)"));
            Console.Error.WriteLine("       report --unschedule");
            return 2;
        }
        var folder = Path.GetFullPath(to);

        if (ValueAfter(args, "--schedule") is { } every)
        {
            if (every is not ("daily" or "weekly")) { Console.Error.WriteLine(CliText.T("--schedule is daily or weekly.")); return 2; }
            if (!Directory.Exists(folder)) { Console.Error.WriteLine(CliText.F("Folder not found: {0}", folder)); return 2; }
            var exe = DevStorage.Core.StorePackage.LastingPath("sparewise.exe", Environment.ProcessPath ?? "sparewise.exe");
            // A trailing backslash would escape the closing quote, so the folder never ends in one.
            var arguments = $"report --to \"{folder.TrimEnd('\\')}\"";
            // Run through a headless console host so no window flashes up at 09:00.
            var conhost = Path.Combine(Environment.SystemDirectory, "conhost.exe");
            var (program, programArguments) = File.Exists(conhost) ? (conhost, $"--headless \"{exe}\" {arguments}") : (exe, arguments);
            // A task definition file, not /TR: /TR stops at 261 characters, which a share path easily passes.
            var definition = Path.Combine(Path.GetTempPath(), $"devstorage-report-{Guid.NewGuid():N}.xml");
            File.WriteAllText(definition, ReportTaskXml(program, programArguments, every == "daily"), System.Text.Encoding.Unicode);
            (bool ok, string output) result;
            try { result = Schtasks(["/Create", "/F", "/TN", ReportTaskName, "/XML", definition]); }
            finally { File.Delete(definition); }
            var (ok, output) = result;
            Console.WriteLine(ok
                ? CliText.F("This machine will write its status to {0} every {1} at 09:00 (Windows Task Scheduler, \"{2}\").", folder, (every == "daily" ? CliText.T("day") : CliText.T("week")), ReportTaskName)
                : CliText.T("Could not schedule the report: ") + output.Trim());
            if (!ok) return 3;
        }

        // Write now, through a temporary file, so a reader never sees half a report.
        Directory.CreateDirectory(folder);
        var original = Console.Out;
        var captured = new StringWriter();
        Console.SetOut(captured);
        try { await StatusAsync(json: true, undo); }
        finally { Console.SetOut(original); }
        var target = Path.Combine(folder, StatusReports.FileName(Environment.MachineName));
        var temp = target + ".tmp";
        await File.WriteAllTextAsync(temp, captured.ToString());
        File.Move(temp, target, overwrite: true);
        if (!json) Console.WriteLine(CliText.F("Status written to {0}", target));
        else Json(w => { w.WriteStartObject(); w.WriteString("schema", "devstorage.report/1"); w.WriteString("written", target); w.WriteEndObject(); });
        return 0;
    }

    private static int ReportSummary(string folder, IReadOnlyList<StatusReports.Row> rows, StatusReports.Thresholds thresholds, bool json)
    {
        if (json) return Json(w =>
        {
            w.WriteStartObject();
            w.WriteString("schema", "devstorage.report-summary/1");
            w.WriteString("folder", folder);
            w.WriteStartObject("alertLevels");
            if (thresholds.FreeBelowBytes is { } fb) w.WriteNumber("freeBelowBytes", fb);
            if (thresholds.DaysUntilFullBelow is { } db) w.WriteNumber("daysUntilFullBelow", db);
            w.WriteEndObject();
            w.WriteStartArray("machines");
            foreach (var r in rows)
            {
                w.WriteStartObject();
                w.WriteString("machine", r.Machine);
                w.WriteString("utc", r.Utc);
                w.WriteBoolean("stale", r.Stale);
                w.WriteString("drive", r.Drive);
                w.WriteNumber("totalBytes", r.TotalBytes);
                w.WriteNumber("freeBytes", r.FreeBytes);
                if (r.DaysUntilFull is { } d) w.WriteNumber("daysUntilFull", d);
                w.WriteNumber("couldFreeBytes", r.CouldFreeBytes);
                if (StatusReports.ParseVersion(r.Version) is { } v) w.WriteString("version", v.ToString());
                w.WriteStartArray("alerts");
                foreach (var a in r.Alerts) w.WriteStringValue(a);
                w.WriteEndArray();
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        });

        if (rows.Count == 0) { Console.WriteLine(CliText.F("No status reports in {0}.", folder)); return 0; }
        Console.WriteLine(CliText.F("{0} machine(s) in {1}, most in need first", rows.Count, folder) + (thresholds.Describe() is { } levels ? " " + CliText.F("(alert levels: {0})", levels) : "") + ":");
        foreach (var r in rows)
        {
            var full = r.DaysUntilFull is { } d ? CliText.F(", full in about {0} days", d.ToString("0")) : "";
            Console.WriteLine($"  {r.Machine,-20} " + CliText.F("{0} free of {1} ({2}){3}; could free {4}; reported {5}", Size(r.FreeBytes), Size(r.TotalBytes), r.FreeShare.ToString("P0"), full, Size(r.CouldFreeBytes), r.Utc.ToLocalTime().ToString("g")));
            if (r.Stale) Console.WriteLine("    ! " + CliText.F("No report for {0} days.", (DateTime.UtcNow - r.Utc).TotalDays.ToString("0")));
            foreach (var a in r.Alerts) Console.WriteLine("    ! " + a);
        }
        return 0;
    }

    /// <summary>A task for the signed-in person only (no stored password, no administrator), at 09:00, caught up later if missed.</summary>
    private static string ReportTaskXml(string program, string arguments, bool daily)
    {
        static string X(string s) => System.Security.SecurityElement.Escape(s);
        var start = DateTime.Today.AddHours(9).ToString("yyyy-MM-dd'T'HH:mm:ss");
        var schedule = daily
            ? "<ScheduleByDay><DaysInterval>1</DaysInterval></ScheduleByDay>"
            : $"<ScheduleByWeek><WeeksInterval>1</WeeksInterval><DaysOfWeek><{DateTime.Today.DayOfWeek} /></DaysOfWeek></ScheduleByWeek>";
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>Sparewise writes this machine's storage status to a folder.</Description></RegistrationInfo>
              <Triggers><CalendarTrigger><StartBoundary>{start}</StartBoundary><Enabled>true</Enabled>{schedule}</CalendarTrigger></Triggers>
              <Principals><Principal id="Author"><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
              <Settings>
                <StartWhenAvailable>true</StartWhenAvailable>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT30M</ExecutionTimeLimit>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
              </Settings>
              <Actions Context="Author"><Exec><Command>{X(program)}</Command><Arguments>{X(arguments)}</Arguments></Exec></Actions>
            </Task>
            """;
    }

    private static (bool Ok, string Output) Schtasks(string[] arguments)
    {
        var info = new ProcessStartInfo("schtasks.exe") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in arguments) info.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(info)!;
            var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit();
            return (p.ExitCode == 0, output);
        }
        catch (System.ComponentModel.Win32Exception ex) { return (false, ex.Message); }
    }
}
