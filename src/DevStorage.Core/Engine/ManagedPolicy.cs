using System.Runtime.Versioning;
using DevStorage.Core.Diagnostics;
using Microsoft.Win32;

namespace DevStorage.Core.Engine;

/// <summary>What a managed computer does about Sparewise updates.</summary>
public enum UpdatePolicy
{
    /// <summary>Updates are installed automatically; the person cannot turn them off.</summary>
    On = 1,
    /// <summary>Updates are on unless the person turns them off in Settings (the default when nothing is managed).</summary>
    PauseAllowed = 2,
    /// <summary>Sparewise never checks for or downloads updates. IT deploys versions itself.</summary>
    Off = 0
}

/// <summary>
/// Where managed settings come from: registry values under a policy key. Abstracted so tests
/// use a key of their own (HKCU\Software\SparewiseTests) and never the real policy keys.
/// </summary>
public interface IPolicyValueSource
{
    /// <summary>A registry value: long for DWORD/QWORD, string, string[] for REG_MULTI_SZ; null when absent.</summary>
    object? Read(string valueName);

    /// <summary>The values of a sub-key, in name order (how Group Policy stores a list element); null when absent.</summary>
    IReadOnlyList<string>? ReadList(string subKeyName);
}

/// <summary>A registry key read as a policy source. Reads only; nothing is ever written to a policy key.</summary>
public sealed class RegistryPolicySource : IPolicyValueSource
{
    public const string PolicySubKey = @"SOFTWARE\Policies\Sparewise";

    private readonly RegistryHive _hive;
    private readonly string _subKey;

    public RegistryPolicySource(RegistryHive hive, string subKey = PolicySubKey)
    {
        _hive = hive;
        _subKey = subKey;
    }

    /// <summary>Where this source reads, for messages ("HKLM\SOFTWARE\Policies\Sparewise").</summary>
    public string Location => (_hive == RegistryHive.LocalMachine ? "HKLM\\" : _hive == RegistryHive.CurrentUser ? "HKCU\\" : _hive + "\\") + _subKey;

    public object? Read(string valueName)
    {
        if (!OperatingSystem.IsWindows()) return null;
        return ReadWindows(valueName);
    }

    [SupportedOSPlatform("windows")]
    private object? ReadWindows(string valueName)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(_hive, RegistryView.Default);
            using var key = root.OpenSubKey(_subKey, writable: false);
            var value = key?.GetValue(valueName);
            return value switch
            {
                null => null,
                int i => (long)i,
                long l => l,
                string s => s,
                string[] many => many,
                byte[] => "(binary)",
                _ => value.ToString()
            };
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    public IReadOnlyList<string>? ReadList(string subKeyName)
    {
        if (!OperatingSystem.IsWindows()) return null;
        return ReadListWindows(subKeyName);
    }

    [SupportedOSPlatform("windows")]
    private IReadOnlyList<string>? ReadListWindows(string subKeyName)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(_hive, RegistryView.Default);
            using var key = root.OpenSubKey(_subKey + "\\" + subKeyName, writable: false);
            if (key is null) return null;
            // Group Policy writes list items as values named 1, 2, 3...: keep that order where the names are numbers.
            return key.GetValueNames()
                .OrderBy(n => int.TryParse(n, out var i) ? i : int.MaxValue).ThenBy(n => n, StringComparer.Ordinal)
                .Select(n => key.GetValue(n)?.ToString() ?? "")
                .Where(v => v.Length > 0)
                .ToList();
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }
}

/// <summary>
/// Settings an organization sets for every copy, through Group Policy or Intune, read from
/// HKLM\SOFTWARE\Policies\Sparewise (first) and HKCU\SOFTWARE\Policies\Sparewise. A managed
/// field replaces the same field in policy.json; fields that are not managed stay the person's.
///
/// Fails closed like the file: one value of the wrong kind, an action name this version does
/// not know or a relative never-touch path makes <see cref="Problem"/> non-null, and then the
/// whole policy is the safe default (nothing unattended) until it is fixed. A policy that
/// silently did less than it seemed to would protect nothing.
///
/// Only read. Sparewise never writes a policy key.
/// </summary>
public sealed record ManagedPolicy
{
    public const long Gigabyte = 1024L * 1024 * 1024;

    // Registry value names, shared with packaging/enterprise/Sparewise.admx.
    public const string AllowUnattendedReversibleValue = "AllowUnattendedReversible";
    public const string MaxUnattendedGbValue = "MaxUnattendedGB";
    public const string AutopilotFloorGbValue = "AutopilotFloorGB";
    public const string UnattendedActionsValue = "UnattendedActions";
    public const string ExcludedPathsKey = "ExcludedPaths";
    public const string AutomaticUpdatesValue = "AutomaticUpdates";
    public const string UndoRetentionDaysValue = "UndoRetentionDays";
    public const string UndoMaxGbValue = "UndoMaxGB";
    public const string DisableAgentChangesValue = "DisableAgentChanges";
    public const string FleetAlertFreeBelowGbValue = "FleetAlertFreeBelowGB";
    public const string FleetAlertDaysUntilFullBelowValue = "FleetAlertDaysUntilFullBelow";

    public bool? AllowUnattendedReversible { get; init; }
    public long? MaxUnattendedBytes { get; init; }
    public long? AutopilotFloorBytes { get; init; }
    public IReadOnlySet<SystemActionKind>? UnattendedActions { get; init; }
    public IReadOnlyList<string>? ExcludedPaths { get; init; }
    public UpdatePolicy? AutomaticUpdates { get; init; }
    public TimeSpan? UndoRetention { get; init; }
    /// <summary>The most the undo window may hold; 0 means no limit was set.</summary>
    public long? UndoMaxBytes { get; init; }
    /// <summary>True: AI agents and autopilot may change nothing without a person, whatever else says.</summary>
    public bool? DisableAgentChanges { get; init; }
    /// <summary>Fleet summary: flag a machine with less free space than this.</summary>
    public long? FleetAlertFreeBelowBytes { get; init; }
    /// <summary>Fleet summary: flag a machine that fills up in fewer days than this.</summary>
    public double? FleetAlertDaysUntilFullBelow { get; init; }

    /// <summary>Why the managed settings could not be used; null when they could.</summary>
    public string? Problem { get; init; }

    /// <summary>Nothing is managed: the person's own file decides everything.</summary>
    public static ManagedPolicy None { get; } = new();

    public bool IsEmpty => this == None;

    /// <summary>True when any of the file's fields (what the settings screen edits) is managed, or the policy is broken.</summary>
    public bool ManagesAnything =>
        Problem is not null || AllowUnattendedReversible is not null || MaxUnattendedBytes is not null || AutopilotFloorBytes is not null
        || UnattendedActions is not null || ExcludedPaths is not null || DisableAgentChanges is true;

    /// <summary>Autopilot's switch and floor are not the person's to change.</summary>
    public bool ManagesAutopilot => Problem is not null || AutopilotFloorBytes is not null || AllowUnattendedReversible is not null || DisableAgentChanges is true;

    /// <summary>The agent switch and its size limit are not the person's to change.</summary>
    public bool ManagesAgents => Problem is not null || AllowUnattendedReversible is not null || MaxUnattendedBytes is not null || DisableAgentChanges is true;

    /// <summary>The system-action boxes are not the person's to change.</summary>
    public bool ManagesActions => Problem is not null || UnattendedActions is not null || DisableAgentChanges is true;

    /// <summary>The never-touch list is not the person's to change.</summary>
    public bool ManagesExcludedPaths => Problem is not null || ExcludedPaths is not null;

    /// <summary>The update choice is not the person's: forced on, or off entirely.</summary>
    public bool ManagesUpdates => Problem is not null || AutomaticUpdates is UpdatePolicy.On or UpdatePolicy.Off;

    /// <summary>False only when a policy turns updates off: then nothing checks or downloads.</summary>
    public bool UpdatesAllowed => Problem is null && AutomaticUpdates != UpdatePolicy.Off;

    /// <summary>
    /// How the managed settings are read. The default reads the two policy keys; tests and the
    /// non-Windows build replace it. Read on every call, so a policy pushed while the app runs
    /// counts from the next change on.
    /// </summary>
    public static Func<ManagedPolicy> Provider { get; set; } = ReadRegistry;

    public static ManagedPolicy Current => Provider();

    /// <summary>The machine's keys: HKLM wins over HKCU, field by field.</summary>
    public static ManagedPolicy ReadRegistry()
    {
        if (!OperatingSystem.IsWindows()) return None;
        return Read([new RegistryPolicySource(RegistryHive.LocalMachine), new RegistryPolicySource(RegistryHive.CurrentUser)]);
    }

    /// <summary>Reads the first source that has each value; a broken value anywhere breaks the whole policy.</summary>
    public static ManagedPolicy Read(IReadOnlyList<IPolicyValueSource> sources)
    {
        var problems = new List<string>();

        bool? Flag(string name)
        {
            var v = First(sources, s => s.Read(name));
            if (v is null) return null;
            if (v is long n && n is 0 or 1) return n == 1;
            problems.Add($"{name} must be 0 or 1.");
            return null;
        }

        long? Number(string name, long min, long max)
        {
            var v = First(sources, s => s.Read(name));
            if (v is null) return null;
            if (v is long n && n >= min && n <= max) return n;
            problems.Add($"{name} must be a number from {min} to {max}.");
            return null;
        }

        var allow = Flag(AllowUnattendedReversibleValue);
        var maxGb = Number(MaxUnattendedGbValue, 1, 1_000_000);
        var floorGb = Number(AutopilotFloorGbValue, 0, 1_000_000);
        var disable = Flag(DisableAgentChangesValue);
        var retentionDays = Number(UndoRetentionDaysValue, 1, 365);
        var undoMaxGb = Number(UndoMaxGbValue, 0, 1_000_000);
        var fleetFreeGb = Number(FleetAlertFreeBelowGbValue, 0, 1_000_000);
        var fleetDays = Number(FleetAlertDaysUntilFullBelowValue, 0, 3650);

        UpdatePolicy? updates = null;
        if (First(sources, s => s.Read(AutomaticUpdatesValue)) is { } u)
        {
            if (u is long code && code is >= 0 and <= 2) updates = (UpdatePolicy)(int)code;
            else problems.Add($"{AutomaticUpdatesValue} must be 0 (off), 1 (on) or 2 (pause allowed).");
        }

        HashSet<SystemActionKind>? actions = null;
        if (First(sources, s => s.Read(UnattendedActionsValue)) is { } a)
        {
            var codes = a switch
            {
                string[] many => many,
                string one => one.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                _ => null
            };
            if (codes is null) problems.Add($"{UnattendedActionsValue} must be a list of action names.");
            else
            {
                actions = [];
                foreach (var code in codes.Where(c => c.Length > 0))
                {
                    if (SystemActions.Parse(code) is { } kind) actions.Add(kind);
                    else problems.Add($"'{code}' in {UnattendedActionsValue} is not an action this version knows.");
                }
            }
        }

        List<string>? excluded = null;
        var list = First(sources, s => s.ReadList(ExcludedPathsKey));
        if (list is not null)
        {
            excluded = list.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
            if (excluded.FirstOrDefault(p => !Planner.IsValidExclusion(p)) is { } relative)
                problems.Add($"The never-touch folder '{relative}' in {ExcludedPathsKey} is not a full path.");
        }

        if (problems.Count > 0)
            return new ManagedPolicy { Problem = string.Join(" ", problems) };

        if (allow is null && maxGb is null && floorGb is null && disable is null && retentionDays is null && undoMaxGb is null
            && updates is null && actions is null && excluded is null && fleetFreeGb is null && fleetDays is null)
            return None;

        return new ManagedPolicy
        {
            AllowUnattendedReversible = allow,
            MaxUnattendedBytes = maxGb * Gigabyte,
            AutopilotFloorBytes = floorGb * Gigabyte,
            UnattendedActions = actions,
            ExcludedPaths = excluded,
            AutomaticUpdates = updates,
            UndoRetention = retentionDays is { } d ? TimeSpan.FromDays(d) : null,
            UndoMaxBytes = undoMaxGb * Gigabyte,
            DisableAgentChanges = disable,
            FleetAlertFreeBelowBytes = fleetFreeGb * Gigabyte,
            FleetAlertDaysUntilFullBelow = fleetDays
        };
    }

    private static T? First<T>(IReadOnlyList<IPolicyValueSource> sources, Func<IPolicyValueSource, T?> read) where T : class
    {
        foreach (var s in sources)
            if (read(s) is { } v) return v;
        return null;
    }

    /// <summary>
    /// The person's policy with every managed field replaced. A broken managed policy gives the
    /// safe default; "disable agent changes" turns every unattended permission off.
    /// </summary>
    public Policy ApplyTo(Policy own)
    {
        // Broken: every permission off, but the person's never-touch folders still hold (they only ever protect more).
        if (Problem is not null) return Policy.ClosedKeeping(own.ExcludedPaths);
        if (IsEmpty) return own;

        var merged = new Policy
        {
            AllowUnattendedReversible = AllowUnattendedReversible ?? own.AllowUnattendedReversible,
            MaxUnattendedBytes = MaxUnattendedBytes ?? own.MaxUnattendedBytes,
            AutopilotFloorBytes = AutopilotFloorBytes ?? own.AutopilotFloorBytes,
            UnattendedActions = UnattendedActions ?? own.UnattendedActions,
            // Added to the person's own, not instead of them: never-touch folders only ever protect more, and IT adding
            // one should not unprotect what the person chose.
            ExcludedPaths = ExcludedPaths is null ? own.ExcludedPaths
                : ExcludedPaths.Concat(own.ExcludedPaths).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
        };

        if (DisableAgentChanges is true)
            merged = merged with { AllowUnattendedReversible = false, AutopilotFloorBytes = 0, UnattendedActions = new HashSet<SystemActionKind>() };

        return merged;
    }

    /// <summary>One line for logs and status: what is managed, or that nothing is.</summary>
    public string Describe()
    {
        if (Problem is not null) return "Managed policy not used (" + Problem + "); nothing runs unattended.";
        if (IsEmpty) return "No managed policy.";
        var parts = new List<string>();
        if (DisableAgentChanges is true) parts.Add("agent changes disabled");
        if (AllowUnattendedReversible is { } a) parts.Add("unattended reversible " + (a ? "allowed" : "not allowed"));
        if (MaxUnattendedBytes is { } m) parts.Add($"up to {m / Gigabyte} GB");
        if (AutopilotFloorBytes is { } f) parts.Add(f > 0 ? $"autopilot floor {f / Gigabyte} GB" : "autopilot off");
        if (UnattendedActions is { } acts) parts.Add("actions: " + (acts.Count == 0 ? "none" : string.Join(", ", acts.OrderBy(k => k).Select(SystemActions.Code))));
        if (ExcludedPaths is { } ex) parts.Add($"{ex.Count} never-touch folder(s)");
        if (AutomaticUpdates is { } u) parts.Add("updates " + u switch { UpdatePolicy.On => "on", UpdatePolicy.Off => "off", _ => "pause allowed" });
        if (UndoRetention is { } r) parts.Add($"undo window {r.TotalDays:0} days");
        if (UndoMaxBytes is { } b) parts.Add(b > 0 ? $"undo window up to {b / Gigabyte} GB" : "undo window size unlimited");
        if (FleetAlertFreeBelowBytes is { } ff) parts.Add($"fleet alert under {ff / Gigabyte} GB free");
        if (FleetAlertDaysUntilFullBelow is { } fd) parts.Add($"fleet alert under {fd:0} days until full");
        return "Managed policy: " + string.Join("; ", parts) + ".";
    }

    /// <summary>Logs the managed policy once per process, so a support log says what applied.</summary>
    private static bool _logged;
    public static void LogOnce()
    {
        if (_logged) return;
        _logged = true;
        var m = Current;
        if (m.Problem is not null)
        {
            AppLog.Warn(m.Describe());
            EventLogAudit.PolicyProblem(m.Problem);   // a warning IT can alert on
        }
        else if (!m.IsEmpty) AppLog.Info(m.Describe());
    }
}
