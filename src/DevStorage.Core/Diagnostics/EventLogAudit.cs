using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using DevStorage.Core.Engine;
using Microsoft.Win32;

namespace DevStorage.Core.Diagnostics;

/// <summary>
/// Every change Sparewise applies is also written to the Windows Application event log, under
/// source "Sparewise", so an organization's monitoring (Event Viewer, Sentinel, Splunk, Intune
/// device logs) sees it without reading Sparewise's own files. The file audit
/// (%LocalAppData%\DevStorage\audit.jsonl) stays the record of truth; this is a copy for IT.
///
/// What is written: the run id, who confirmed (a person, or an agent's name and reason), what
/// each step did (action, path, size, result). Never a file's contents.
///
/// Registering the source (so Event Viewer shows the text plainly) needs a write under
/// HKLM\SYSTEM\...\EventLog\Application, which an ordinary user cannot do. It is tried once; when
/// it fails, events are still written under the source name (Event Viewer then prefixes "the
/// description for Event ID ... cannot be found" and shows the text after it), and the app log
/// notes it once. An administrator registers the source with
/// <c>New-EventLog -LogName Application -Source Sparewise</c> or <c>sparewise audit register</c>.
/// Event IDs are documented in docs/enterprise/audit-events.md.
/// </summary>
public static class EventLogAudit
{
    public const string Source = "Sparewise";

    // Event IDs. Kept under 1000 so EventCreate.exe's message table (used when Sparewise registers
    // the source itself) has a text for each; New-EventLog's own message file covers them too.
    public const int PlanAppliedByPerson = 100;
    public const int PlanAppliedUnattended = 101;
    public const int RunUndone = 110;
    public const int SystemActionsApplied = 120;
    public const int SystemActionsUndone = 121;
    public const int ManagedPolicyProblem = 190;

    private const ushort Information = 0x0004;
    private const ushort Warning = 0x0002;

    /// <summary>Where entries go. The default writes to the Application log on Windows; tests capture.</summary>
    public static Action<int, bool, string> Sink { get; set; } = WriteWindows;

    /// <summary>Why the source could not be registered, once known; null while unknown or when it is registered.</summary>
    public static string? RegistrationProblem { get; private set; }

    private static bool _registrationTried;

    /// <summary>An applied plan: one event with every step. Never throws.</summary>
    public static void PlanApplied(Plan plan, string runId, IReadOnlyList<StepOutcome> outcomes, bool confirmedByPerson, DateTime atUtc)
    {
        var text = FormatPlanApplied(plan, runId, outcomes, confirmedByPerson, atUtc);
        Write(confirmedByPerson ? PlanAppliedByPerson : PlanAppliedUnattended, warning: false, text);
    }

    public static string FormatPlanApplied(Plan plan, string runId, IReadOnlyList<StepOutcome> outcomes, bool confirmedByPerson, DateTime atUtc)
    {
        var sb = new StringBuilder();
        sb.Append(confirmedByPerson ? "Sparewise applied a plan confirmed by a person." : "Sparewise applied a plan without a person, as the policy allows (an AI agent or autopilot).");
        sb.Append(" Run ").Append(runId).Append(", plan ").Append(plan.Id).Append(", at ").Append(atUtc.ToString("u")).Append('.');
        var done = outcomes.Count(o => o.Status == StepStatus.Done);
        sb.Append($" Steps: {done} done, {outcomes.Count(o => o.Status == StepStatus.Skipped)} skipped, {outcomes.Count(o => o.Status == StepStatus.Failed)} failed; {Size(outcomes.Sum(o => o.RemovedBytes))} removed from their folders (recoverable: undo window or Recycle Bin).");
        foreach (var o in outcomes.Take(50))
        {
            sb.Append('\n').Append(o.Status).Append(' ').Append(o.Step.Action).Append(' ').Append(o.Step.Path).Append(" (").Append(Size(o.Step.Bytes)).Append(')');
            if (o.Detail is not null) sb.Append(": ").Append(o.Detail);
        }
        if (outcomes.Count > 50) sb.Append($"\n... and {outcomes.Count - 50} more (see audit.jsonl).");
        sb.Append("\nUndo: sparewise undo ").Append(runId);
        return sb.ToString();
    }

    /// <summary>A run put back: items restored from the undo window and folders decompressed.</summary>
    public static void RunUndoneEvent(string runId, int restored, int notRestored, int decompressed, DateTime atUtc) =>
        Write(RunUndone, warning: false, FormatRunUndone(runId, restored, notRestored, decompressed, atUtc));

    public static string FormatRunUndone(string runId, int restored, int notRestored, int decompressed, DateTime atUtc) =>
        $"Sparewise put back run {runId} at {atUtc:u}: {restored} set-aside item(s) restored, {notRestored} could not be (left in the undo window), {decompressed} folder(s) decompressed.";

    /// <summary>System actions (startup switches, junk, npm tools, WSL disks...) applied or undone, with who asked and why.</summary>
    public static void SystemActionsRun(SystemActionRun run, bool confirmedByPerson, bool isUndo)
    {
        var text = FormatSystemActions(run, confirmedByPerson, isUndo);
        Write(isUndo ? SystemActionsUndone : SystemActionsApplied, warning: false, text);
    }

    public static string FormatSystemActions(SystemActionRun run, bool confirmedByPerson, bool isUndo)
    {
        var sb = new StringBuilder();
        sb.Append(isUndo ? "Sparewise put back system actions." : "Sparewise applied system actions.");
        sb.Append(" Run ").Append(run.RunId).Append(" at ").Append(run.Utc.ToString("u")).Append(", by ").Append(run.By)
          .Append(confirmedByPerson ? " (confirmed by a person)" : " (an AI agent, under the policy)").Append(". Reason: ").Append(run.Reason).Append('.');
        foreach (var o in run.Steps)
        {
            sb.Append('\n').Append(o.Status).Append(' ').Append(SystemActions.Code(o.Step.Kind)).Append(' ').Append(o.Step.Target);
            if (o.Detail.Length > 0) sb.Append(": ").Append(o.Detail);
        }
        if (!isUndo) sb.Append("\nUndo: sparewise actions undo ").Append(run.RunId);
        return sb.ToString();
    }

    /// <summary>The organization's policy could not be used: a warning IT can alert on.</summary>
    public static void PolicyProblem(string problem) =>
        Write(ManagedPolicyProblem, warning: true, "Sparewise could not use the organization's policy (HKLM/HKCU\\SOFTWARE\\Policies\\Sparewise), so nothing runs without a person on this computer until it is fixed. " + problem);

    private static void Write(int eventId, bool warning, string text)
    {
        try { Sink(eventId, warning, text); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // The file audit already has the record; the event log is a copy and must never break a change.
            AppLog.Warn($"Event log entry {eventId} not written: {ex.Message}");
        }
    }

    private static void WriteWindows(int eventId, bool warning, string text)
    {
        if (!OperatingSystem.IsWindows()) return;
        TryRegisterSource();
        ReportWindows(eventId, warning, text);
    }

    /// <summary>
    /// Registers the source once per process when allowed (administrator); otherwise remembers why not.
    /// Returns true when the source is registered, by this call or earlier.
    /// </summary>
    public static bool TryRegisterSource()
    {
        if (!OperatingSystem.IsWindows()) { RegistrationProblem = "Not Windows."; return false; }
        if (_registrationTried) return RegistrationProblem is null;
        _registrationTried = true;
        return RegisterWindows();
    }

    [SupportedOSPlatform("windows")]
    private static bool RegisterWindows()
    {
        const string key = @"SYSTEM\CurrentControlSet\Services\EventLog\Application\" + Source;
        try
        {
            using (var existing = Registry.LocalMachine.OpenSubKey(key, writable: false))
            {
                if (existing is not null) { RegistrationProblem = null; return true; }
            }
            using var created = Registry.LocalMachine.CreateSubKey(key, writable: true);
            // EventCreate.exe's message table says "%1" for IDs 1..1000: the text is shown as written.
            created.SetValue("EventMessageFile", @"%SystemRoot%\System32\EventCreate.exe", RegistryValueKind.ExpandString);
            created.SetValue("TypesSupported", 7, RegistryValueKind.DWord);
            RegistrationProblem = null;
            AppLog.Info("Event log source Sparewise registered in the Application log");
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            // An ordinary user cannot write there. Events are still written; Event Viewer adds a note before the text.
            RegistrationProblem = "Registering the event source needs administrator rights (" + ex.GetType().Name + "). Events are still written to the Application log under source Sparewise; an administrator can run: New-EventLog -LogName Application -Source Sparewise";
            AppLog.Info(RegistrationProblem);
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static void ReportWindows(int eventId, bool warning, string text)
    {
        var handle = RegisterEventSourceW(null, Source);
        if (handle == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            // One insertion string, so the text reads the same whichever message file the source has.
            if (text.Length > 31000) text = text[..31000] + "...";
            if (!ReportEventW(handle, warning ? Warning : Information, 0, (uint)eventId, IntPtr.Zero, 1, 0, [text], IntPtr.Zero))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        finally
        {
            DeregisterEventSource(handle);
        }
    }

    private static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes; var i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return v.ToString(i == 0 ? "0" : "0.0", System.Globalization.CultureInfo.InvariantCulture) + " " + units[i];
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr RegisterEventSourceW(string? serverName, string sourceName);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeregisterEventSource(IntPtr handle);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReportEventW(IntPtr handle, ushort type, ushort category, uint eventId, IntPtr userSid,
        ushort stringCount, uint dataSize, string[] strings, IntPtr rawData);
}
