using System.Text.Json;
using DevStorage.Core.Analysis;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Diagnostics;

namespace DevStorage.Core.Engine;

/// <summary>
/// Changes to the system that are not files: what starts at sign-in, Windows junk, command-line
/// tools installed with npm, and WSL disks. The same plan → apply → record → undo flow as file
/// plans, so an AI agent (or a script on a VM nobody watches) can do what a person can do in the
/// window, under the person's policy. Nothing here needs administrator rights: changes that do
/// stay with a person at the screen.
/// </summary>
public enum SystemActionKind
{
    /// <summary>One of your own startup programs no longer starts at sign-in. Undo: startup-on.</summary>
    StartupOff,

    /// <summary>A startup program you turned off starts at sign-in again. Undo: startup-off.</summary>
    StartupOn,

    /// <summary>Old temp files, error reports and crash dumps go to the Recycle Bin. Restored from the bin by a person.</summary>
    CleanJunk,

    /// <summary>npm's own <c>npm uninstall -g</c>. Undo: the same version is installed again.</summary>
    NpmUninstall,

    /// <summary>npm's own <c>npm install -g name@version</c>; how an npm uninstall is undone.</summary>
    NpmInstall,

    /// <summary>A WSL disk gives space back to Windows by itself. WSL is shut down first. Not undone: it changes no data.</summary>
    WslSparse,

    /// <summary>The files of one package cache nothing has read for 90 days go to the undo window. Put back with sparewise undo.</summary>
    CacheUnused,

    /// <summary>AI model weights two programs keep byte for byte are stored once (a hard link). Undo: sparewise models unshare.</summary>
    ModelShare
}

/// <summary>One change: what it does to which target, worked out when the plan was made.</summary>
/// <param name="Target">The startup program's name, an npm package name (with @version for install), a WSL distribution, or "all" for junk.</param>
public sealed record SystemActionStep(SystemActionKind Kind, string Target, long Bytes, string Effect);

public sealed record SystemActionPlan(string Id, DateTime CreatedUtc, DateTime ExpiresUtc, IReadOnlyList<SystemActionStep> Steps)
{
    /// <summary>A short code a person types to confirm this specific plan.</summary>
    public string ConfirmationCode => Id[..6].ToUpperInvariant();
}

public sealed record SystemActionOutcome(SystemActionStep Step, StepStatus Status, string Detail);

/// <summary>An applied plan, recorded with who asked for it and why.</summary>
public sealed record SystemActionRun(string RunId, string PlanId, DateTime Utc, string By, string Reason, IReadOnlyList<SystemActionOutcome> Steps)
{
    /// <summary>The changes that would put back what this run did, for the steps that can be put back.</summary>
    public IReadOnlyList<(SystemActionKind Kind, string Target)> UndoSteps => Steps
        .Where(s => s.Status == StepStatus.Done)
        .Select(s => SystemActions.Inverse(s.Step))
        .Where(i => i is not null)
        .Select(i => i!.Value)
        .Reverse()
        .ToList();
}

public sealed record SystemActionResult(bool Applied, string? Refusal, SystemActionRun? Run);

/// <summary>Everything the actions touch, so tests never change the real PC.</summary>
public interface ISystemActionHost
{
    IReadOnlyList<StartupApp> Startup();
    bool SwitchStartup(StartupApp app, bool on);
    IReadOnlyList<JunkFile> Junk();
    JunkCleanResult CleanJunk(IReadOnlyList<JunkFile> files);
    IReadOnlyList<NpmGlobal> Npm();
    Task<bool> NpmUninstall(NpmGlobal package);
    Task<bool> NpmInstall(string nameAtVersion);
    IReadOnlyList<WslDistro> Wsl();
    Task<bool> WslSparse(string name);

    /// <summary>Package caches with an unused part that can be set aside on its own. Fakes have none.</summary>
    IReadOnlyList<CacheAge> UnusedCaches() => [];

    /// <summary>Sets aside one cache's unused part; the held item, or why not.</summary>
    (Cleanup.HeldItem? Held, string? Problem) ClearUnused(CacheAge age) => (null, "not available");

    /// <summary>Model weights kept twice by two programs. Fakes have none.</summary>
    IReadOnlyList<ModelCopy> ModelCopies() => [];

    /// <summary>Stores one copy once; null on success, or why not.</summary>
    string? ShareModel(ModelCopy copy, string runId) => "not available";

    /// <summary>The bin's maximum and use when adding bytes to a drive's bin would overflow it; null when it fits. Fakes say it fits.</summary>
    (long MaxBytes, long UsedBytes)? BinOverflow(string driveRoot, long addBytes) => null;
}

/// <summary>This PC.</summary>
public sealed class SystemActionHost : ISystemActionHost
{
    public IReadOnlyList<StartupApp> Startup() => StartupApps.ReadAsync().GetAwaiter().GetResult();
    public bool SwitchStartup(StartupApp app, bool on) => StartupApps.Switch(app, on);
    public IReadOnlyList<JunkFile> Junk() => WindowsJunk.Find(DateTime.UtcNow);
    /// <summary>Through the engine like every removal: each file checked again by the junk rule, recorded, measured.</summary>
    public JunkCleanResult CleanJunk(IReadOnlyList<JunkFile> files)
    {
        var executor = new Executor(new UndoWindow(UndoWindow.DefaultRoot),
            (_, _) => new CleanupVerdict { Eligibility = CleanupEligibility.Refused, Reason = "Only junk files are removed here." },
            PlanStore.DefaultAuditPath);
        var outcome = executor.Apply(Removals.Plan(files.Select(Removals.JunkFile)), Policy.Default, confirmedByPerson: true);
        var moved = outcome.Steps.Count(s => s.Status == StepStatus.Done);
        return new JunkCleanResult(moved, outcome.RemovedBytes, outcome.Steps.Count - moved);
    }
    public IReadOnlyList<NpmGlobal> Npm() => NpmGlobals.List();
    public Task<bool> NpmUninstall(NpmGlobal package) => NpmGlobals.UninstallAsync(package);
    public Task<bool> NpmInstall(string nameAtVersion) => NpmGlobals.DefaultRunner(NpmGlobals.Shell, NpmGlobals.ShellArgs("npm install -g " + nameAtVersion));
    public IReadOnlyList<WslDistro> Wsl() => WslDisks.List();
    public Task<bool> WslSparse(string name) => WslDisks.MakeSparseAsync(name);
    public (long MaxBytes, long UsedBytes)? BinOverflow(string driveRoot, long addBytes) => Cleanup.RecycleBinGuard.OverflowRisk(driveRoot, addBytes);
    public IReadOnlyList<ModelCopy> ModelCopies() => ModelSharing.Find();
    public string? ShareModel(ModelCopy copy, string runId) => ModelSharing.Share(copy, runId);
    public IReadOnlyList<CacheAge> UnusedCaches() =>
        CacheStaleness.MeasureKnown(Scanning.LastAccessTracking.Detect(), DateTime.UtcNow).Where(a => CacheStaleness.PartlyClearable.Contains(a.LocationId)).ToList();
    public (Cleanup.HeldItem? Held, string? Problem) ClearUnused(CacheAge age) =>
        CacheStaleness.ClearUnusedPart(age, new UndoWindow(UndoWindow.DefaultRoot), Scanning.LastAccessTracking.Detect(), DateTime.UtcNow);
}

public static class SystemActions
{
    public static readonly TimeSpan PlanLifetime = TimeSpan.FromMinutes(30);

    /// <summary>The name used in the policy file, the CLI and the MCP tools.</summary>
    public static string Code(SystemActionKind kind) => kind switch
    {
        SystemActionKind.StartupOff => "startup-off",
        SystemActionKind.StartupOn => "startup-on",
        SystemActionKind.CleanJunk => "clean-junk",
        SystemActionKind.NpmUninstall => "npm-uninstall",
        SystemActionKind.NpmInstall => "npm-install",
        SystemActionKind.CacheUnused => "cache-unused",
        SystemActionKind.ModelShare => "model-share",
        _ => "wsl-sparse"
    };

    public static SystemActionKind? Parse(string code) =>
        Enum.GetValues<SystemActionKind>().Cast<SystemActionKind?>().FirstOrDefault(k => Code(k!.Value) == code.Trim().ToLowerInvariant());

    /// <summary>What puts a done step back, or null when it cannot be put back by the tool.</summary>
    public static (SystemActionKind Kind, string Target)? Inverse(SystemActionStep step) => step.Kind switch
    {
        SystemActionKind.StartupOff => (SystemActionKind.StartupOn, step.Target),
        SystemActionKind.StartupOn => (SystemActionKind.StartupOff, step.Target),
        SystemActionKind.NpmUninstall when VersionOf(step) is { } v => (SystemActionKind.NpmInstall, step.Target + "@" + v),
        SystemActionKind.NpmInstall => (SystemActionKind.NpmUninstall, NameOf(step.Target)),
        _ => null
    };

    /// <summary>The version recorded in an uninstall step's effect ("... version 1.2.3 ...").</summary>
    private static string? VersionOf(SystemActionStep step)
    {
        const string marker = "version ";
        var i = step.Effect.IndexOf(marker, StringComparison.Ordinal);
        if (i < 0) return null;
        var v = new string(step.Effect[(i + marker.Length)..].TakeWhile(c => !char.IsWhiteSpace(c) && c != ')' && c != ',').ToArray());
        return v.Length > 0 && v.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '+') ? v : null;
    }

    private static string NameOf(string nameAtVersion)
    {
        var at = nameAtVersion.LastIndexOf('@');
        return at > 0 ? nameAtVersion[..at] : nameAtVersion;
    }

    /// <summary>
    /// What an agent could do on this PC now, as (kind, target, size, effect). Lists only targets
    /// the tool can change without administrator rights. Changes nothing.
    /// </summary>
    public static IReadOnlyList<SystemActionStep> Available(ISystemActionHost host)
    {
        // The six reads are independent, and the cache and junk ones read many folders: one after another an agent's
        // list took 20 to 55 seconds. Run together, the slowest one sets the time. The list's order stays the same.
        var startupTask = Task.Run(host.Startup);
        var junkTask = Task.Run(host.Junk);
        var npmTask = Task.Run(host.Npm);
        var wslTask = Task.Run(host.Wsl);
        var cachesTask = Task.Run(host.UnusedCaches);
        var copiesTask = Task.Run(host.ModelCopies);

        var list = new List<SystemActionStep>();
        foreach (var a in startupTask.GetAwaiter().GetResult().Where(a => a.CanSwitch && a.TaskPath is null))
            list.Add(Describe(a.State == StartupState.On ? SystemActionKind.StartupOff : SystemActionKind.StartupOn, a.Name, 0, a));
        var junk = junkTask.GetAwaiter().GetResult();
        if (junk.Count > 0)
            list.Add(new(SystemActionKind.CleanJunk, "all", junk.Sum(j => j.Bytes), JunkEffect(junk)));
        foreach (var p in npmTask.GetAwaiter().GetResult())
            list.Add(new(SystemActionKind.NpmUninstall, p.Name, p.Bytes, NpmEffect(p)));
        foreach (var d in wslTask.GetAwaiter().GetResult().Where(d => !d.Sparse))
            list.Add(new(SystemActionKind.WslSparse, d.Name, d.Bytes, WslEffect(d)));
        foreach (var c in cachesTask.GetAwaiter().GetResult())
            list.Add(new(SystemActionKind.CacheUnused, c.LocationId, c.StaleBytes, CacheEffect(c)));
        if (copiesTask.GetAwaiter().GetResult() is { Count: > 0 } copies)
            list.Add(new(SystemActionKind.ModelShare, "all", copies.Sum(c => c.Bytes), ShareEffect(copies)));
        return list;
    }

    private static SystemActionStep Describe(SystemActionKind kind, string name, long bytes, StartupApp a) =>
        new(kind, name, bytes, kind == SystemActionKind.StartupOff
            ? $"{name} no longer starts at sign-in ({a.Source}). Nothing is removed." + (a.ProgramMissing() ? " Its program is no longer on this PC, so it only fails at sign-in now." : "")
            : $"{name} starts at sign-in again ({a.Source}).");

    private static string JunkEffect(IReadOnlyList<JunkFile> junk) =>
        $"{junk.Count} temp files older than 7 days, error reports and crash dumps go to the Recycle Bin.";

    private static string NpmEffect(NpmGlobal p) =>
        $"npm uninstall -g {p.Name} (version {p.Version})" + (p.DataFolder is null ? "." : $"; its data folder {p.DataFolder} is kept.");

    private static string ShareEffect(IReadOnlyList<ModelCopy> copies) =>
        $"{copies.Count} model file(s) two programs keep byte for byte are stored once; both programs keep working and nothing is deleted. Put back with sparewise models unshare.";

    private static string CacheEffect(CacheAge c) =>
        $"The {c.StaleFiles} files of the {c.Name} nothing has read for {c.Days} days go to the undo window; what was used recently stays. Put back with sparewise undo.";

    private static string WslEffect(WslDistro d) =>
        $"The disk of {d.Name} gives space back to Windows by itself from now on. WSL is shut down first, closing Linux windows and programs.";

    /// <summary>
    /// Turns requests ("startup-off:OneDrive", "npm-uninstall:jest", "clean-junk") into a plan,
    /// checking each target exists and can be changed now. Returns the problems instead when any
    /// request cannot be planned, so an agent never gets half a plan it did not ask for.
    /// </summary>
    public static (SystemActionPlan? Plan, IReadOnlyList<string> Problems) Plan(IEnumerable<string> requests, ISystemActionHost host, DateTime? nowUtc = null,
        IReadOnlySet<string>? reinstallable = null)
    {
        var steps = new List<SystemActionStep>();
        var problems = new List<string>();
        IReadOnlyList<StartupApp>? startup = null;
        IReadOnlyList<NpmGlobal>? npm = null;
        IReadOnlyList<WslDistro>? wsl = null;

        foreach (var raw in requests.Select(r => r.Trim()).Where(r => r.Length > 0))
        {
            var colon = raw.IndexOf(':');
            var code = colon < 0 ? raw : raw[..colon];
            var target = colon < 0 ? "" : raw[(colon + 1)..].Trim();
            if (Parse(code) is not { } kind)
            {
                problems.Add($"'{code}' is not an action. Use one of: {string.Join(", ", Enum.GetValues<SystemActionKind>().Select(Code))}.");
                continue;
            }

            switch (kind)
            {
                case SystemActionKind.StartupOff or SystemActionKind.StartupOn:
                {
                    startup ??= host.Startup();
                    var matches = startup.Where(a => string.Equals(a.Name, target, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (matches.Count != 1) { problems.Add(matches.Count == 0 ? $"No startup program named '{target}'." : $"More than one startup program is named '{target}'."); break; }
                    var a = matches[0];
                    if (!a.CanSwitch || a.TaskPath is not null) { problems.Add($"'{a.Name}' needs administrator rights or Windows' own settings to change; a person does it in the window."); break; }
                    var wantOn = kind == SystemActionKind.StartupOn;
                    if ((a.State == StartupState.On) == wantOn) { problems.Add($"'{a.Name}' is already {(wantOn ? "on" : "off")}."); break; }
                    steps.Add(Describe(kind, a.Name, 0, a));
                    break;
                }
                case SystemActionKind.CleanJunk:
                {
                    var junk = host.Junk();
                    if (junk.Count == 0) { problems.Add("There is no Windows junk to clean."); break; }
                    steps.Add(new(kind, "all", junk.Sum(j => j.Bytes), JunkEffect(junk)));
                    break;
                }
                case SystemActionKind.NpmUninstall:
                {
                    npm ??= host.Npm();
                    var p = npm.FirstOrDefault(x => x.Name == target);
                    if (p is null) { problems.Add($"No npm tool named '{target}' is installed."); break; }
                    steps.Add(new(kind, p.Name, p.Bytes, NpmEffect(p)));
                    break;
                }
                case SystemActionKind.NpmInstall:
                {
                    var name = NameOf(target);
                    var version = target.Length > name.Length ? target[(name.Length + 1)..] : "";
                    if (!NpmGlobals.IsSafeName(name) || version.Length == 0 || !version.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '+'))
                    { problems.Add($"npm-install needs name@version, such as jest@29.7.0; '{target}' is not."); break; }
                    // Only what this tool uninstalled can be put back: installing any package an
                    // agent names would let it bring arbitrary code onto the PC.
                    if (reinstallable?.Contains(name + "@" + version) != true)
                    { problems.Add($"npm-install only puts back a tool this app uninstalled; {name}@{version} was not."); break; }
                    steps.Add(new(kind, name + "@" + version, 0, $"npm install -g {name}@{version} (downloads it again)."));
                    break;
                }
                case SystemActionKind.ModelShare:
                {
                    var copies = host.ModelCopies();
                    if (copies.Count == 0) { problems.Add("No model is kept twice by two programs on the same drive."); break; }
                    steps.Add(new(kind, "all", copies.Sum(c => c.Bytes), ShareEffect(copies)));
                    break;
                }
                case SystemActionKind.CacheUnused:
                {
                    var c = host.UnusedCaches().FirstOrDefault(x => string.Equals(x.LocationId, target, StringComparison.OrdinalIgnoreCase));
                    if (c is null) { problems.Add($"No unused part to clear in '{target}'. Caches that can be cleared in part: {string.Join(", ", CacheStaleness.PartlyClearable)}."); break; }
                    steps.Add(new(kind, c.LocationId, c.StaleBytes, CacheEffect(c)));
                    break;
                }
                case SystemActionKind.WslSparse:
                {
                    wsl ??= host.Wsl();
                    var d = wsl.FirstOrDefault(x => string.Equals(x.Name, target, StringComparison.OrdinalIgnoreCase));
                    if (d is null) { problems.Add($"No WSL distribution named '{target}'."); break; }
                    if (d.Sparse) { problems.Add($"The disk of {d.Name} already gives space back by itself."); break; }
                    steps.Add(new(kind, d.Name, d.Bytes, WslEffect(d)));
                    break;
                }
            }
        }

        if (steps.Count == 0 && problems.Count == 0) problems.Add("No actions were asked for.");
        if (problems.Count > 0) return (null, problems);

        var now = nowUtc ?? DateTime.UtcNow;
        return (new SystemActionPlan(Guid.NewGuid().ToString("N"), now, now + PlanLifetime, steps), []);
    }

    /// <summary>
    /// Applies a plan. Without a person's confirmation every step's kind must be listed in the
    /// policy's unattended actions; otherwise nothing runs and the refusal names the line that
    /// would allow it. Each step is checked again against the PC as it is now. Only one change
    /// runs on a PC at a time.
    /// </summary>
    public static async Task<SystemActionResult> ApplyAsync(SystemActionPlan plan, Policy policy, bool confirmedByPerson,
        ISystemActionHost host, SystemActionStore store, string by, string reason, DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.UtcNow;
        if (now > plan.ExpiresUtc) return new(false, "The plan expired; make a new one.", null);

        if (!confirmedByPerson)
        {
            var missing = plan.Steps.Select(s => s.Kind).Distinct().Where(k => !policy.UnattendedActions.Contains(k)).ToList();
            if (missing.Count > 0)
                return new(false, $"The policy does not let these run without a person: {string.Join(", ", missing.Select(Code))}. " +
                                  $"The person can allow them in Settings (policy.json: \"unattendedActions\": [{string.Join(", ", missing.Select(k => "\"" + Code(k) + "\""))}]) " +
                                  $"or run: sparewise actions apply {plan.Id}", null);
        }

        using var guard = store.TryLock();
        if (guard is null) return new(false, "Another change is running on this PC; try again when it has finished.", null);

        var outcomes = new List<SystemActionOutcome>();
        foreach (var step in plan.Steps)
        {
            try
            {
                outcomes.Add(await RunStepAsync(step, host, store));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                outcomes.Add(new(step, StepStatus.Failed, ex.Message));
            }
        }

        var run = new SystemActionRun(Guid.NewGuid().ToString("N"), plan.Id, now, by, reason, outcomes);
        store.SaveRun(run);
        AppLog.Info($"System actions run {run.RunId} by {by}: " + string.Join("; ", outcomes.Select(o => $"{Code(o.Step.Kind)} {o.Step.Target} {o.Status}")));
        // A copy for the organization's monitoring (Windows Application log), with who asked and why.
        EventLogAudit.SystemActionsRun(run, confirmedByPerson, isUndo: reason.StartsWith(UndoReasonPrefix, StringComparison.Ordinal));
        return new(true, null, run);
    }

    private static async Task<SystemActionOutcome> RunStepAsync(SystemActionStep step, ISystemActionHost host, SystemActionStore store)
    {
        switch (step.Kind)
        {
            case SystemActionKind.StartupOff or SystemActionKind.StartupOn:
            {
                var on = step.Kind == SystemActionKind.StartupOn;
                var a = host.Startup().FirstOrDefault(x => string.Equals(x.Name, step.Target, StringComparison.OrdinalIgnoreCase));
                if (a is null) return new(step, StepStatus.Skipped, "It is no longer in the startup list.");
                if ((a.State == StartupState.On) == on) return new(step, StepStatus.Skipped, $"It was already {(on ? "on" : "off")}.");
                if (a.TaskPath is not null || !a.CanSwitch) return new(step, StepStatus.Skipped, "It now needs administrator rights to change.");
                return host.SwitchStartup(a, on) ? new(step, StepStatus.Done, on ? "Starts at sign-in again." : "No longer starts at sign-in.")
                                                 : new(step, StepStatus.Failed, "Windows did not accept the change.");
            }
            case SystemActionKind.CleanJunk:
            {
                var junk = host.Junk();
                if (junk.Count == 0) return new(step, StepStatus.Skipped, "There was no junk left.");
                // Often run by an agent with no person watching: never let a full bin quietly drop the oldest items in it.
                foreach (var drive in junk.GroupBy(j => Path.GetPathRoot(j.Path) ?? "", StringComparer.OrdinalIgnoreCase).Where(g => g.Key.Length > 0))
                    if (host.BinOverflow(drive.Key, drive.Sum(j => j.Bytes)) is { } bin)
                        return new(step, StepStatus.Skipped,
                            $"The Recycle Bin on {drive.Key.TrimEnd('\\')} would overflow ({bin.UsedBytes} of {bin.MaxBytes} bytes used), and Windows would then permanently remove the oldest items in it. A person should look in the bin and empty it first.");
                var r = host.CleanJunk(junk);
                return new(step, r.Moved > 0 ? StepStatus.Done : StepStatus.Failed,
                    $"{r.Moved} files, {r.MovedBytes} bytes, to the Recycle Bin; {r.Left} left (in use or changed).");
            }
            case SystemActionKind.NpmUninstall:
            {
                var p = host.Npm().FirstOrDefault(x => x.Name == step.Target);
                if (p is null) return new(step, StepStatus.Skipped, "It was no longer installed.");
                return await host.NpmUninstall(p) ? new(step, StepStatus.Done, $"Uninstalled; put back with npm install -g {p.Name}@{p.Version}.")
                                                  : new(step, StepStatus.Failed, $"npm did not uninstall it; run npm uninstall -g {p.Name} to see why.");
            }
            case SystemActionKind.NpmInstall:
            {
                // Checked again here, not only when planned: a saved plan is a file. Only an exact version this
                // tool uninstalled is put back, and only a plain name@version ever reaches the command line.
                var name = NameOf(step.Target);
                var version = step.Target.Length > name.Length ? step.Target[(name.Length + 1)..] : "";
                if (!NpmGlobals.IsSafeName(name) || version.Length == 0 || !version.All(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '+')
                    || !store.Reinstallable().Contains(name + "@" + version))
                    return new(step, StepStatus.Failed, "Only a tool this app uninstalled, at that exact version, is put back.");
                if (host.Npm().Any(x => x.Name + "@" + x.Version == step.Target)) return new(step, StepStatus.Skipped, "That version is already installed.");
                return await host.NpmInstall(step.Target) ? new(step, StepStatus.Done, "Installed.")
                                                          : new(step, StepStatus.Failed, $"npm did not install it; run npm install -g {step.Target} to see why.");
            }
            case SystemActionKind.ModelShare:
            {
                var copies = host.ModelCopies();
                if (copies.Count == 0) return new(step, StepStatus.Skipped, "No model is kept twice any more.");
                var runId = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
                var problemsSeen = new List<string>();
                long saved = 0;
                foreach (var copy in copies)
                {
                    if (host.ShareModel(copy, runId) is { } problem) problemsSeen.Add($"{copy.LinkTool}: {copy.LinkModel} ({problem})");
                    else saved += copy.Bytes;
                }
                return saved > 0
                    ? new(step, StepStatus.Done, $"{saved} bytes now stored once; put back with: sparewise models unshare {runId}" + (problemsSeen.Count > 0 ? ". Left: " + string.Join("; ", problemsSeen) : ""))
                    : new(step, StepStatus.Failed, "Nothing was shared: " + string.Join("; ", problemsSeen));
            }
            case SystemActionKind.CacheUnused:
            {
                var c = host.UnusedCaches().FirstOrDefault(x => string.Equals(x.LocationId, step.Target, StringComparison.OrdinalIgnoreCase));
                if (c is null) return new(step, StepStatus.Skipped, "Nothing in it is unused any more.");
                var (held, problem) = host.ClearUnused(c);
                return held is not null
                    ? new(step, StepStatus.Done, $"{held.Bytes} bytes set aside; put back with: sparewise undo {held.Id}")
                    : new(step, StepStatus.Failed, problem ?? "Nothing was set aside.");
            }
            default:
            {
                var d = host.Wsl().FirstOrDefault(x => string.Equals(x.Name, step.Target, StringComparison.OrdinalIgnoreCase));
                if (d is null) return new(step, StepStatus.Skipped, "The distribution is gone.");
                if (d.Sparse) return new(step, StepStatus.Skipped, "It already gives space back.");
                return await host.WslSparse(d.Name) ? new(step, StepStatus.Done, "Gives space back to Windows by itself now.")
                                                    : new(step, StepStatus.Failed, "WSL did not accept it; run wsl --update and try again.");
            }
        }
    }

    /// <summary>
    /// Puts back what a run did, where the tool can: startup switches flipped back, npm tools
    /// installed again at the same version. Junk is restored from the Recycle Bin by a person.
    /// Restoring needs no permission, like undo for file plans.
    /// </summary>
    public static async Task<SystemActionResult> UndoAsync(SystemActionRun run, ISystemActionHost host, SystemActionStore store, string by, DateTime? nowUtc = null)
    {
        var requests = run.UndoSteps.Select(u => Code(u.Kind) + ":" + u.Target).ToList();
        if (requests.Count == 0) return new(false, "Nothing in that run can be put back by the tool.", null);
        var (plan, problems) = Plan(requests, host, nowUtc, store.Reinstallable());
        if (plan is null) return new(false, string.Join(" ", problems), null);
        var undoPolicy = Policy.Default with { UnattendedActions = new HashSet<SystemActionKind>(plan.Steps.Select(s => s.Kind)) };
        return await ApplyAsync(plan, undoPolicy, true, host, store, by, UndoReasonPrefix + run.RunId, nowUtc);
    }

    /// <summary>The reason an undo run records; the event log tells an undo from an apply by it.</summary>
    public const string UndoReasonPrefix = "Undo of run ";
}

/// <summary>Saved action plans and runs, and the one-change-at-a-time lock. Reflection-free JSON.</summary>
public sealed class SystemActionStore(string folder)
{
    public static string DefaultFolder => Path.Combine(AppPaths.DataDirectory, "actions");

    public void SavePlan(SystemActionPlan plan) => Write(Path.Combine(folder, "plans", plan.Id + ".json"), w =>
    {
        w.WriteString("id", plan.Id);
        w.WriteString("createdUtc", plan.CreatedUtc);
        w.WriteString("expiresUtc", plan.ExpiresUtc);
        WriteSteps(w, plan.Steps.Select(s => (s, (SystemActionOutcome?)null)));
    });

    /// <summary>Ids are the 32 hex digits this store made; anything else (such as a path) is not looked up.</summary>
    private static bool IsId(string id) => id.Length == 32 && id.All(Uri.IsHexDigit);

    public SystemActionPlan? LoadPlan(string id) => !IsId(id) ? null : Read(Path.Combine(folder, "plans", id + ".json"), r =>
        new SystemActionPlan(r.GetProperty("id").GetString()!, r.GetProperty("createdUtc").GetDateTime(), r.GetProperty("expiresUtc").GetDateTime(),
            r.GetProperty("steps").EnumerateArray().Select(ReadStep).ToList()));

    public void SaveRun(SystemActionRun run) => Write(Path.Combine(folder, "runs", run.RunId + ".json"), w =>
    {
        w.WriteString("runId", run.RunId);
        w.WriteString("planId", run.PlanId);
        w.WriteString("utc", run.Utc);
        w.WriteString("by", run.By);
        w.WriteString("reason", run.Reason);
        WriteSteps(w, run.Steps.Select(o => (o.Step, (SystemActionOutcome?)o)));
    });

    public SystemActionRun? LoadRun(string id) => !IsId(id) ? null : Read(Path.Combine(folder, "runs", id + ".json"), r =>
        new SystemActionRun(r.GetProperty("runId").GetString()!, r.GetProperty("planId").GetString()!, r.GetProperty("utc").GetDateTime(),
            r.GetProperty("by").GetString()!, r.GetProperty("reason").GetString()!,
            r.GetProperty("steps").EnumerateArray().Select(s => new SystemActionOutcome(ReadStep(s),
                Enum.Parse<StepStatus>(s.GetProperty("status").GetString()!), s.GetProperty("detail").GetString()!)).ToList()));

    /// <summary>Every recorded run, newest first, for the window's "changes made by agents".</summary>
    public IReadOnlyList<SystemActionRun> Runs()
    {
        var dir = Path.Combine(folder, "runs");
        if (!Directory.Exists(dir)) return [];
        return Directory.EnumerateFiles(dir, "*.json").Select(f => LoadRun(Path.GetFileNameWithoutExtension(f)))
            .Where(r => r is not null).Select(r => r!).OrderByDescending(r => r.Utc).ToList();
    }

    /// <summary>npm tools this app uninstalled (name@version), the only ones npm-install may put back.</summary>
    public IReadOnlySet<string> Reinstallable() => Runs()
        .SelectMany(r => r.Steps)
        .Where(s => s.Status == StepStatus.Done && s.Step.Kind == SystemActionKind.NpmUninstall)
        .Select(s => SystemActions.Inverse(s.Step))
        .Where(i => i is not null)
        .Select(i => i!.Value.Target)
        .ToHashSet(StringComparer.Ordinal);

    /// <summary>True while some process (an agent, the command line, the window) is applying system actions.</summary>
    public bool ChangeRunning => File.Exists(Path.Combine(folder, "change.lock"));

    private static int _heldHere;

    /// <summary>True while this process itself holds the lock: the window's own undo, not an agent's change.</summary>
    public static bool ChangingInThisProcess => Volatile.Read(ref _heldHere) > 0;

    /// <summary>Held while a change runs; null when another one already holds it.</summary>
    public IDisposable? TryLock()
    {
        Directory.CreateDirectory(folder);
        try
        {
            var file = new FileStream(Path.Combine(folder, "change.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            Interlocked.Increment(ref _heldHere);
            return new Held(file);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>The lock file, and the count of locks this process holds, released together once.</summary>
    private sealed class Held(FileStream file) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0) return;
            file.Dispose();
            Interlocked.Decrement(ref _heldHere);
        }
    }

    private static void WriteSteps(Utf8JsonWriter w, IEnumerable<(SystemActionStep Step, SystemActionOutcome? Outcome)> steps)
    {
        w.WriteStartArray("steps");
        foreach (var (s, o) in steps)
        {
            w.WriteStartObject();
            w.WriteString("kind", SystemActions.Code(s.Kind));
            w.WriteString("target", s.Target);
            w.WriteNumber("bytes", s.Bytes);
            w.WriteString("effect", s.Effect);
            if (o is not null)
            {
                w.WriteString("status", o.Status.ToString());
                w.WriteString("detail", o.Detail);
            }
            w.WriteEndObject();
        }
        w.WriteEndArray();
    }

    private static SystemActionStep ReadStep(JsonElement s) =>
        new(SystemActions.Parse(s.GetProperty("kind").GetString()!) ?? throw new JsonException("Unknown action"),
            s.GetProperty("target").GetString()!, s.GetProperty("bytes").GetInt64(), s.GetProperty("effect").GetString()!);

    private static void Write(string path, Action<Utf8JsonWriter> body)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            body(w);
            w.WriteEndObject();
        }
        File.WriteAllBytes(path, buffer.ToArray());
    }

    private static T? Read<T>(string path, Func<JsonElement, T> parse) where T : class
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var doc = JsonDocument.Parse(OwnDataFile.ReadText(path));
            return parse(doc.RootElement);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException)
        {
            return null;
        }
    }
}
