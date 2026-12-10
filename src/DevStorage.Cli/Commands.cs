using System.Globalization;
using System.Text;
using System.Text.Json;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Engine;
using DevStorage.Core.History;
using DevStorage.Core.Locations;
using DevStorage.Core.Scanning;
using DevStorage.Data;

/// <summary>
/// The commands that can change the disk, all through the engine:
///
///   plan  --free 20GB [--only id,id] [--json]   propose; changes nothing
///   apply &lt;plan-id&gt; [--json]                    run a plan (confirmation or policy)
///   undo  &lt;run-id&gt; [--json]                     restore what a run held
///   held  [--json]                              list the undo window
///
/// Apply asks the person at the console to type the plan's code. When input is
/// not a console (an agent or script), it runs only if the policy file allows
/// unattended, fully reversible plans within its cap.
/// </summary>
internal static partial class Commands
{
    /// <summary>Set by the MCP server around a tool call: what runs now was asked for by an agent.</summary>
    internal static readonly AsyncLocal<bool> ForAgent = new();

    /// <summary>
    /// Who asked for a plan or free: an agent (an MCP call, or no console to type into, as apply decides too) or a
    /// person at a console. The window offers only an agent's plans for approval; a person needs no reminder of theirs.
    /// </summary>
    private static string AskedPlanSource() => ForAgent.Value || Console.IsInputRedirected ? PlanSources.Agent : PlanSources.Person;

    public static bool Handles(string[] args) =>
        args.Length > 0 && args[0] is "plan" or "apply" or "undo" or "held" or "unused-nuget" or "release" or "autopilot" or "downloads" or "worktrees" or "docker" or "models" or "growth" or "media" or "limits" or "map" or "apps" or "system" or "actions" or "status" or "watch" or "report" or "overview" or "free" or "audit" or "hibernate" or "restore-project" or "clear-projects" || (args.Length > 0 && UnderstandCommands.Contains(args[0]));

    /// <summary>Programs holding what steps left in use, named by Windows' Restart Manager; empty when nothing stayed.</summary>
    private static IReadOnlyList<string> HeldOpenBy(ApplyOutcome outcome) =>
        outcome.Steps.Any(s => s.LeftInUse > 0)
            ? DevStorage.Core.Cleanup.InUseBy.Programs(outcome.Steps.Where(s => s.LeftInUse > 0).SelectMany(s => DevStorage.Core.Cleanup.InUseBy.FilesLeftIn(s.Step.Path)))
            : [];

    public static async Task<int> RunAsync(string[] args)
    {
        var json = args.Contains("--json", StringComparer.OrdinalIgnoreCase);
        var undo = new UndoWindow(UndoWindow.DefaultRoot);

        // Interrupted moves are settled every time: that corrects only the tool's own records, so `held` is true.
        undo.Recover();
        // Expired holds move on to the Recycle Bin, and stale plans go, only with a command that changes the disk
        // anyway. `held`, `status`, the reports and every MCP tool marked read-only must change nothing.
        if (ChangesDisk(args)) Housekeeping.Run(undo);

        if (UnderstandCommands.Contains(args[0])) return await UnderstandAsync(args, json);

        return args[0] switch
        {
            "unused-nuget" => await UnusedNuGetAsync(args, json),
            "release" => Release(args, undo),
            "autopilot" => await AutopilotAsync(args, json, undo),
            "downloads" => Downloads(json),
            "worktrees" => await WorktreesAsync(args, json),
            "docker" => Docker(json),
            "models" => ModelsCommand(args, json),
            "hibernate" => Hibernate(args, json),
            "restore-project" => RestoreProject(args, json),
            "clear-projects" => await ClearProjects(args, json),
            "growth" => await GrowthAsync(args, json),
            "media" => await MediaAsync(args, json),
            "map" => await MapAsync(args, json),
            "apps" => await AppsAsync(json),
            "system" => await SystemAsync(json),
            "limits" => Limits(args, json),
            "plan" => await PlanAsync(args, json),
            "apply" => Apply(args, json, undo),
            "actions" => await ActionsAsync(args, json),
            "status" when args.Contains("--refresh-kept", StringComparer.OrdinalIgnoreCase) => RefreshKept(),
            "status" => await StatusAsync(json, undo, args.Contains("--fresh", StringComparer.OrdinalIgnoreCase)),
            "watch" => await WatchAsync(args),
            "report" => await ReportAsync(args, json, undo),
            "overview" => await OverviewAsync(json),
            "free" => await FreeGoalAsync(args, json, undo),
            "undo" => Undo(args, json, undo),
            "audit" => Audit(args, json),
            _ => Held(json, undo)
        };
    }

    /// <summary>The commands that change the disk (and so may also tidy the undo window and old plans).</summary>
    internal static bool ChangesDisk(string[] args) => args[0] switch
    {
        "apply" or "undo" or "free" or "release" => true,
        "autopilot" => args.Contains("--apply", StringComparer.OrdinalIgnoreCase),
        "actions" => args.Length > 1 && args[1] is "apply" or "undo",
        _ => false
    };

    /// <summary>
    /// audit            : where changes are recorded (the file, and the Windows Application log under source Sparewise).
    /// audit register   : registers the event source so Event Viewer shows the text plainly (administrator; events are written either way).
    /// </summary>
    private static int Audit(string[] args, bool json)
    {
        var register = args.Contains("register", StringComparer.OrdinalIgnoreCase);
        var registered = register ? DevStorage.Core.Diagnostics.EventLogAudit.TryRegisterSource() : false;
        var problem = DevStorage.Core.Diagnostics.EventLogAudit.RegistrationProblem;
        if (json)
        {
            return Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.audit/1");
                w.WriteString("file", PlanStore.DefaultAuditPath);
                w.WriteString("eventLog", "Application");
                w.WriteString("eventSource", DevStorage.Core.Diagnostics.EventLogAudit.Source);
                if (register) w.WriteBoolean("sourceRegistered", registered);
                if (problem is not null) w.WriteString("registrationProblem", problem);
                w.WriteEndObject();
            });
        }
        Console.WriteLine(CliText.F("Changes are recorded in {0}", PlanStore.DefaultAuditPath));
        Console.WriteLine(CliText.F("and in the Windows Application event log under source \"{0}\" (IDs 100-190; see docs/enterprise/audit-events.md).", DevStorage.Core.Diagnostics.EventLogAudit.Source));
        if (register)
            Console.WriteLine(registered ? CliText.T("Event source registered: Event Viewer shows the entries plainly.") : CliText.T("Event source not registered. ") + problem);
        return register && !registered ? 3 : 0;
    }

    private static async Task<int> PlanAsync(string[] args, bool json)
    {
        // Two kinds of plan: --free <size> removes regenerating caches (the space
        // returns when released); --compress shrinks cold folders in place (the
        // space returns now, nothing is removed).
        var compress = args.Contains("--compress", StringComparer.OrdinalIgnoreCase);
        var freeText = ValueAfter(args, "--free");
        long target = 0;
        if (!compress && (freeText is null || ParseSize(freeText) is not { } parsed || (target = parsed) <= 0))
            return Fail(CliText.T("plan needs --free <size> (for example --free 20GB) or --compress"), 2);

        var only = ValueAfter(args, "--only")?
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var locations = CompositeLocationProvider.Default.GetLocations();
        if (only is not null) locations = locations.Where(l => only.Contains(l.Id)).ToList();

        var results = await new KnownLocationScanner(locations).ScanAsync();

        IReadOnlyDictionary<string, RegrowthEstimate>? regrowth = null;
        try
        {
            regrowth = RegrowthAnalyzer.Analyse(await new SqliteSnapshotStore(SqliteSnapshotStore.DefaultDatabasePath).GetAllAsync());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            // History is an input to ranking, not a requirement for planning.
        }

        var policy = PlanStore.LoadPolicy(PlanStore.DefaultPolicyPath);
        var items = ItemBuilder.Build(results, locations, regrowth, LastAccessTracking.Detect()).ToList();

        // --nuget-projects <root>: offer only the package versions no project
        // under that root uses, instead of the whole packages folder.
        if (ValueAfter(args, "--nuget-projects") is { } nugetRoot)
        {
            if (!Directory.Exists(nugetRoot)) return Fail(CliText.F("No such folder: {0}", nugetRoot), 2);

            var nuget = locations.FirstOrDefault(l => l.Id == "nuget-packages");
            if (nuget is not null)
            {
                var reach = await DevStorage.Core.Analysis.NuGetReachability.AnalyseAsync([nugetRoot]);
                if (reach.ProjectsFound == 0)
                    return Fail($"No restored .NET projects were found under {nugetRoot}, so no package version can be judged unused.", 2);
                items.RemoveAll(i => i.Id == "nuget-packages");

                foreach (var unused in reach.Unused.Where(u => u.Bytes > 0))
                {
                    var verdict = CleanupSafety.Evaluate(nuget, unused.Path);
                    items.Add(new Item
                    {
                        Id = "nuget-packages",
                        Name = $"NuGet {unused.Id} {unused.Version}",
                        Category = nuget.Category,
                        Path = unused.Path,
                        Bytes = unused.Bytes,
                        Proofs = [new RestoreProof(RestoreProofKind.Regenerates,
                            $"No project under {nugetRoot} uses this version ({reach.ProjectsFound} projects checked); NuGet downloads it again if one does.")],
                        Removable = verdict.CanDelete,
                        Reason = verdict.Reason
                    });
                }
            }
        }
        var plan = compress
            ? Planner.CompressCold(items, path => DevStorage.Core.Compression.WofCompressor.Estimate(path, 16L * 1024 * 1024).SavingFraction, policy)
            : Planner.FreeBytes(items, target, UndoWindow.DefaultRoot, policy, unusedParts: DevStorage.Core.Analysis.CacheStaleness.MeasureKnown(LastAccessTracking.Detect(), DateTime.UtcNow));
        new PlanStore(PlanStore.DefaultFolder).Save(plan with { Source = AskedPlanSource() });

        if (json)
        {
            Console.WriteLine(PlanJson(plan, policy));
            return 0;
        }

        Console.WriteLine(CliText.F("Plan {0}: what would happen. Nothing has changed yet. (Good until {1})", plan.Id, plan.ExpiresUtc.ToLocalTime().ToString("HH:mm")) + "\n");
        if (plan.Steps.Count == 0)
        {
            Console.WriteLine("  " + CliText.T("Nothing removable was found. Nothing will change."));
            return 0;
        }

        // Largest first, so the list reads the way people expect; the order of applying is the plan's own.
        foreach (var step in plan.Steps.OrderBy(s => s.OnlyIfShort).ThenByDescending(s => s.Bytes))
            Console.WriteLine($"  {Size(step.Bytes),10}  {Wording.Action(step.Action),-14}  {DevStorage.Core.Locations.ChromiumAppCacheProvider.Describe(step.ItemId, step.Name)}{(step.OnlyIfShort ? "  " + CliText.T("(only if needed)") : "")}\n              {step.Path}");

        if (compress)
        {
            Console.WriteLine("\n  " + CliText.F("Frees about {0} now (estimated from samples; the real saving is measured).", Size(plan.FreesNowBytes)));
            Console.WriteLine("  " + Wording.ShrinkExplained);
        }
        else
        {
            Console.WriteLine("\n  " + CliText.F("Total {0} of {1} asked for.", Size(plan.PlannedBytes), Size(plan.TargetBytes)) +
                              (plan.PlannedBytes < plan.TargetBytes ? " " + CliText.T("That is all that rebuilds by itself.") : "") +
                              (plan.TotalBytes > plan.PlannedBytes ? " " + CliText.T("Items marked (only if needed) are used only when a program keeps files open in the others.") : ""));
            Console.WriteLine("  " + Wording.SetAsideExplained);
        }
        Console.WriteLine("\n  " + CliText.F("Nothing has changed. To go ahead:  sparewise apply {0}", plan.Id));
        return 0;
    }

    /// <summary>
    /// autopilot --floor 50GB [--apply] [--json] : keep the drive holding the user
    /// profile above a free-space floor. Proposes compression first (space now),
    /// then removal for any remaining shortfall (space on release). With --apply,
    /// applies only the compression plan, and only if the policy allows unattended
    /// reversible plans or a person confirms at the console.
    /// </summary>
    private static async Task<int> AutopilotAsync(string[] args, bool json, UndoWindow undo)
    {
        if (ValueAfter(args, "--floor") is not { } floorText || ParseSize(floorText) is not { } floor || floor <= 0)
            return Fail(CliText.T("autopilot needs --floor <size>, for example --floor 50GB"), 2);

        if (args.Contains("--apply", StringComparer.OrdinalIgnoreCase) && DevStorage.Core.Analysis.MachineProfile.Read().ProfileResetsAtSignOut)
            return Fail("This profile is reset at sign-out (virtual desktop or temporary profile), so shrinking folders in it would not last. Size the profile container or image instead.", 3);

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var drive = new DriveInfo(Path.GetPathRoot(profile)!);
        var free = drive.AvailableFreeSpace;

        var locations = CompositeLocationProvider.Default.GetLocations();
        var results = await new KnownLocationScanner(locations).ScanAsync();
        var items = ItemBuilder.Build(results, locations, null, LastAccessTracking.Detect());
        var policy = PlanStore.LoadPolicy(PlanStore.DefaultPolicyPath);

        var decision = Autopilot.Decide(free, floor, items,
            path => DevStorage.Core.Compression.WofCompressor.Estimate(path, 16L * 1024 * 1024).SavingFraction,
            UndoWindow.DefaultRoot, policy);

        var store = new PlanStore(PlanStore.DefaultFolder);
        // Always autopilot's, even when an agent asked: agents poll autopilot_check, and each call would otherwise put
        // two more cards on Home for an hour. An agent still applies these with apply_plan.
        if (decision.Compress.Steps.Count > 0) store.Save(decision.Compress with { Source = PlanSources.Autopilot });
        if (decision.Remove is not null) store.Save(decision.Remove with { Source = PlanSources.Autopilot });

        ApplyOutcome? applied = null;
        if (args.Contains("--apply", StringComparer.OrdinalIgnoreCase) && decision.Compress.Steps.Count > 0)
        {
            var confirmed = false;
            if (!Console.IsInputRedirected)
            {
                Console.Write(CliText.F("Shrink {0} unused folder(s) now, freeing about {1}? Nothing is deleted. Type {2} to confirm: ", decision.Compress.Steps.Count, Size(decision.Compress.FreesNowBytes), decision.Compress.ConfirmationCode));
                confirmed = string.Equals(Console.ReadLine()?.Trim(), decision.Compress.ConfirmationCode, StringComparison.OrdinalIgnoreCase);
                if (!confirmed) { Console.WriteLine(CliText.T("Cancelled. Nothing changed.")); return 1; }
            }

            var executor = new Executor(undo, (_, _) => new CleanupVerdict
            {
                Eligibility = CleanupEligibility.Refused, Reason = "autopilot only compresses"
            }, PlanStore.DefaultAuditPath);

            applied = executor.Apply(decision.Compress, policy, confirmed);
        }

        if (json)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.autopilot/1");
                w.WriteString("drive", drive.Name);
                w.WriteNumber("freeBytes", decision.FreeBytes);
                w.WriteNumber("floorBytes", decision.FloorBytes);
                w.WriteNumber("shortfallBytes", decision.ShortfallBytes);
                if (decision.Compress.Steps.Count > 0)
                {
                    w.WriteString("compressPlanId", decision.Compress.Id);
                    w.WriteNumber("compressFreesNowBytes", decision.Compress.FreesNowBytes);
                }
                if (decision.Remove is not null)
                {
                    w.WriteString("removePlanId", decision.Remove.Id);
                    w.WriteNumber("removeBytes", decision.Remove.TotalBytes);
                    w.WriteString("removeNote", "Set aside so it can be put back: the space does not come back straight away.");
                }
                if (applied is not null)
                {
                    w.WriteBoolean("applied", applied.Applied);
                    if (applied.RunId is not null) w.WriteString("runId", applied.RunId);
                    if (applied.Refusal is not null) w.WriteString("refusal", applied.Refusal);
                }
                w.WriteEndObject();
            }
            Console.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
            return applied is { Applied: false } ? 3 : 0;
        }

        Console.WriteLine(CliText.F("Drive {0}: {1} free. You asked to keep at least {2} free.", drive.Name, Size(decision.FreeBytes), Size(decision.FloorBytes)));
        if (!decision.Needed)
        {
            Console.WriteLine("  " + CliText.T("There is enough free space. Nothing to do."));
            return 0;
        }

        Console.WriteLine("  " + CliText.F("{0} short of that.", Size(decision.ShortfallBytes)) + "\n");
        if (decision.Compress.Steps.Count > 0)
        {
            Console.WriteLine("  1. " + CliText.F("Shrink folders you have not used in a month (frees about {0} now, deletes nothing):  plan {1}", Size(decision.Compress.FreesNowBytes), decision.Compress.Id));
            foreach (var s in decision.Compress.Steps) Console.WriteLine($"       {Size(s.FreesNowBytes),10}  {s.Name}");
        }
        if (decision.Remove is not null)
        {
            Console.WriteLine($"\n  {(decision.Compress.Steps.Count > 0 ? 2 : 1)}. " + CliText.F("Set aside caches that rebuild themselves ({0}; the space does not come back straight away):  plan {1}", Size(decision.Remove.TotalBytes), decision.Remove.Id));
            foreach (var s in decision.Remove.Steps) Console.WriteLine($"       {Size(s.Bytes),10}  {s.Name}");
        }
        if (decision.Compress.Steps.Count == 0 && decision.Remove is null)
            Console.WriteLine("  " + CliText.T("Nothing to propose."));

        if (applied is not null)
        {
            Console.WriteLine(applied.Applied
                ? "\n  " + CliText.F("Shrunk. To put them back to full size:  sparewise undo {0}", applied.RunId)
                : "\n  " + CliText.F("Not applied: {0}", applied.Refusal));
        }
        else
        {
            Console.WriteLine("\n  " + CliText.T("Nothing has changed. To go ahead with one:  sparewise apply <plan id>"));
        }

        return applied is { Applied: false } ? 3 : 0;
    }

    /// <summary>
    /// release &lt;held-id&gt; | --expired : permanently delete items already in the
    /// undo window, returning their space. The only permanent deletion in the
    /// tool: a person at the console only, never unattended, never through MCP.
    /// </summary>
    private static int Release(string[] args, UndoWindow undo)
    {
        if (Console.IsInputRedirected)
            return Fail(CliText.T("release deletes for good, so it needs a person at the console to confirm; it cannot run unattended."), 3);

        var held = undo.List();
        var targets = args.Contains("--expired", StringComparer.OrdinalIgnoreCase)
            ? held.Where(i => i.ExpiresAtUtc <= DateTime.UtcNow).ToList()
            : held.Where(i => args.Length > 1 && i.Id == args[1]).ToList();

        if (targets.Count == 0)
        {
            Console.WriteLine(CliText.T("Nothing to delete. See what is set aside with:  sparewise held"));
            return 0;
        }

        Console.WriteLine(CliText.F("This deletes {0} for good. It does not go to the {1}:", Size(targets.Sum(t => t.Bytes)), CliText.T(Wording.BinName)));
        foreach (var t in targets) Console.WriteLine($"  {Size(t.Bytes),10}  {t.OriginalPath}");
        Console.WriteLine("\n" + CliText.T("Each of these rebuilds by itself, but once deleted it cannot be put back."));
        Console.Write(CliText.F("Type {0} to confirm, anything else to cancel:", Wording.DeleteForGoodWord) + " ");

        if (!string.Equals(Console.ReadLine()?.Trim(), Wording.DeleteForGoodWord, StringComparison.Ordinal))
        {
            Console.WriteLine(CliText.T("Cancelled. Nothing changed."));
            return 1;
        }

        var failed = 0;
        foreach (var t in targets)
        {
            var result = undo.Release(t.Id);
            Console.WriteLine($"  {(result.Released ? CliText.T("Deleted") : CliText.T("Not deleted")),-13} {t.OriginalPath}{(result.Error is null ? "" : "  (" + result.Error + ")")}");
            if (!result.Released) failed++;
        }

        return failed == 0 ? 0 : 3;
    }

    /// <summary>
    /// downloads [--json] : large files in Downloads and the address Windows
    /// recorded for each. Read-only; Downloads is never removable by this tool.
    /// </summary>
    private static int Downloads(bool json)
    {
        var report = DevStorage.Core.Analysis.DownloadsProvenance.Analyse();

        if (json)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.downloads/1");
                w.WriteBoolean("modifiesDisk", false);
                w.WriteString("folder", report.Folder);
                w.WriteNumber("totalBytes", report.TotalBytes);
                w.WriteNumber("withRecordedSourceBytes", report.WithSourceBytes);
                w.WriteString("note", "sourceUrl is where Windows recorded the file came from; availability is not checked.");
                w.WriteStartArray("files");
                foreach (var f in report.Files)
                {
                    w.WriteStartObject();
                    w.WriteString("path", f.Path);
                    w.WriteNumber("bytes", f.Bytes);
                    if (f.SourceUrl is not null) w.WriteString("sourceUrl", f.SourceUrl);
                    w.WriteBoolean("looksLikeInstaller", f.LooksLikeInstaller);
                    if (f.LooksLikeAiModel)
                    {
                        w.WriteBoolean("looksLikeAiModel", true);
                        w.WriteString("modelNote", "An AI model file. A tool such as KoboldCpp or llama.cpp may load it from here; ask the person before suggesting removal.");
                    }
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            Console.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
            return 0;
        }

        Console.WriteLine(CliText.F("Large files in {0}: {1} ({2})\n", report.Folder, report.Files.Count, Size(report.TotalBytes)));
        foreach (var f in report.Files.Take(20))
        {
            Console.WriteLine($"  {Size(f.Bytes),10}  {Path.GetFileName(f.Path)}");
            if (f.SourceHost is not null) Console.WriteLine(CliText.F("              from {0}", f.SourceHost));
        }
        if (report.Files.Count > 20) Console.WriteLine(CliText.F("  ... and {0} more", report.Files.Count - 20));

        Console.WriteLine(CliText.F("\n  {0} of that has a recorded download address, so it can", Size(report.WithSourceBytes)));
        Console.WriteLine(CliText.T("  usually be fetched again. Availability is not checked. Nothing was changed; this tool"));
        Console.WriteLine(CliText.T("  never removes anything from Downloads, so delete what you no longer need yourself."));
        return 0;
    }

    /// <summary>
    /// worktrees &lt;root&gt; [--json] : extra git worktrees under a folder, with
    /// git's own removal command for those merged and clean. Read-only.
    /// </summary>
    private static async Task<int> WorktreesAsync(string[] args, bool json)
    {
        var root = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
        if (root is null || !Directory.Exists(root))
            return Fail(CliText.T("worktrees needs the folder your repositories are in, for example: worktrees C:\\code"), 2);

        // C:/code came back as "C:/code\projects\..." in every path: one form of separator throughout.
        var worktrees = await DevStorage.Core.Analysis.GitWorktrees.AnalyseAsync(Path.GetFullPath(root));

        if (json)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.worktrees/1");
                w.WriteBoolean("modifiesDisk", false);
                w.WriteStartArray("worktrees");
                foreach (var t in worktrees)
                {
                    w.WriteStartObject();
                    w.WriteString("repository", t.RepositoryPath);
                    w.WriteString("path", t.Path);
                    if (t.Branch is not null) w.WriteString("branch", t.Branch);
                    w.WriteString("state", t.State.ToString());
                    w.WriteNumber("bytes", t.Bytes);
                    w.WriteString("reason", t.Reason);
                    if (t.State != DevStorage.Core.Analysis.WorktreeState.InUse) w.WriteString("removeCommand", t.RemoveCommand);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            Console.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
            return 0;
        }

        if (worktrees.Count == 0)
        {
            Console.WriteLine(CliText.F("No extra git checkouts (worktrees) under {0} (or git is not installed).", root));
            return 0;
        }

        foreach (var t in worktrees)
        {
            Console.WriteLine($"  {Size(t.Bytes),10}  {t.State,-15} {t.Path}");
            Console.WriteLine($"              {t.Reason}");
            if (t.State != DevStorage.Core.Analysis.WorktreeState.InUse) Console.WriteLine($"              {t.RemoveCommand}");
        }

        Console.WriteLine(CliText.T("\n  Nothing was changed. Checkouts in use are never suggested, because they may have unsaved work."));
        return 0;
    }

    /// <summary>
    /// media [--no-duplicates] [--json] : the largest videos, recordings and raw
    /// photos in the personal folders, and files saved more than once. Report only.
    /// </summary>
    private static async Task<int> SystemAsync(bool json)
    {
        // system: large Windows items with Windows' own way to reduce each. Read only.
        var items = await DevStorage.Core.Analysis.WindowsSystemItems.ReadAsync();

        if (json)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.system/1");
                w.WriteBoolean("modifiesDisk", false);
                w.WriteStartArray("items");
                foreach (var i in items)
                {
                    w.WriteStartObject();
                    w.WriteString("id", i.Id);
                    w.WriteString("name", i.Name);
                    if (i.SizeBytes is { } b) w.WriteNumber("bytes", b); else w.WriteNull("bytes");
                    if (i.SizeNote is not null) w.WriteString("sizeNote", i.SizeNote);
                    w.WriteString("explanation", i.Explanation);
                    w.WriteString("routeKind", i.RouteKind.ToString());
                    w.WriteString("routeLabel", i.RouteLabel);
                    w.WriteString("route", i.Route);
                    if (i.RouteArguments.Length > 0) w.WriteString("routeArguments", i.RouteArguments);
                    w.WriteBoolean("countsAsFreeable", i.CountsAsFreeable);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            Console.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
            return 0;
        }

        if (items.Count == 0)
        {
            Console.WriteLine(CliText.T("No large Windows items found. Nothing was changed."));
            return 0;
        }

        foreach (var i in items)
        {
            var size = i.SizeBytes is { } b ? Size(b) : "needs admin";
            Console.WriteLine($"  {size,10}  {i.Name}");
            Console.WriteLine($"              {i.Explanation}");
            if (i.RouteKind == DevStorage.Core.Analysis.SystemRouteKind.AdminCommand)
                Console.WriteLine(CliText.F("              In Terminal (Admin): {0}", i.Route));
            else if (i.RouteKind == DevStorage.Core.Analysis.SystemRouteKind.Open)
                Console.WriteLine($"              {i.RouteLabel}: {i.Route}{(i.RouteArguments.Length > 0 ? " " + i.RouteArguments : "")}");
            Console.WriteLine();
        }
        Console.WriteLine(CliText.T("Each is removed with Windows' own tool. Nothing was changed."));
        return 0;
    }

    private static async Task<int> AppsAsync(bool json)
    {
        // apps: installed programs by size, with when each was last used. Read only.
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine(CliText.T("apps lists Windows programs; on this system use its package manager."));
            return 2;
        }

        if (!json) Console.WriteLine(CliText.T("Listing installed apps (reads folder listings only)...") + "\n");
        var started = System.Diagnostics.Stopwatch.StartNew();
        var apps = await DevStorage.Core.Analysis.InstalledApps.ListAsync();

        if (json)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.apps/1");
                w.WriteBoolean("modifiesDisk", false);
                w.WriteNumber("durationSeconds", Math.Round(started.Elapsed.TotalSeconds, 2));
                w.WriteStartArray("apps");
                foreach (var a in apps)
                {
                    w.WriteStartObject();
                    w.WriteString("name", a.Name);
                    if (a.Publisher is not null) w.WriteString("publisher", a.Publisher);
                    if (a.Version is not null) w.WriteString("version", a.Version);
                    w.WriteNumber("bytes", a.SizeBytes);
                    w.WriteBoolean("sizeMeasured", a.SizeMeasured);
                    if (a.InstalledOn is { } i) w.WriteString("installedOn", i.ToString("yyyy-MM-dd"));
                    if (a.LastUsedUtc is { } u) w.WriteString("lastUsedUtc", u);
                    if (a.InstallLocation is not null) w.WriteString("installLocation", a.InstallLocation);
                    w.WriteString("uninstall", "Settings > Apps > Installed apps, or the app's own uninstaller");
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            Console.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
            return 0;
        }

        foreach (var a in apps.Take(40))
        {
            var used = a.LastUsedUtc is { } u ? CliText.F("used {0}", u.ToLocalTime().ToString("yyyy-MM-dd")) : CliText.T("last use unknown");
            Console.WriteLine($"  {Size(a.SizeBytes),10}{(a.SizeMeasured ? " " : "~")} {used,-18} {a.Name}");
        }
        Console.WriteLine("\n" + CliText.F("{0} apps, {1} in total, listed in {2}s.", apps.Count, Size(apps.Sum(a => a.SizeBytes)), started.Elapsed.TotalSeconds.ToString("F1")));
        Console.WriteLine(CliText.T("~ means the size the installer declared; the others were measured."));
        Console.WriteLine(CliText.T("To remove one: Settings > Apps > Installed apps, or Uninstall in the app window. Nothing was changed."));
        return 0;
    }

    private static async Task<int> MapAsync(string[] args, bool json)
    {
        // map [folder] [--depth N]: every folder with its size, largest first.
        // Default root is the system drive. Lists folders only, never opens a file.
        var positional = args.Skip(1).Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        var depthIndex = Array.FindIndex(args, a => a.Equals("--depth", StringComparison.OrdinalIgnoreCase));
        var depth = 2;
        if (depthIndex >= 0)
        {
            if (depthIndex + 1 >= args.Length || !int.TryParse(args[depthIndex + 1], out depth) || depth is < 1 or > 10)
            {
                Console.Error.WriteLine(CliText.T("--depth needs a number from 1 to 10."));
                return 2;
            }
            positional.Remove(args[depthIndex + 1]);
        }
        if (ValueAfter(args, "--save") is { } savePath) positional.Remove(savePath);

        var root = positional.FirstOrDefault()
                   ?? Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.System))
                   ?? "/";
        if (!Directory.Exists(root))
        {
            Console.Error.WriteLine(CliText.F("Folder not found: {0}", root));
            return 2;
        }

        if (!json) Console.WriteLine(CliText.F("Mapping {0} (lists folders only, opens no files)...", root));
        // --mft reads the drive's Master File Table directly (seconds; needs administrator), the
        // way WizTree does, and refuses without those rights (the window's elevated helper uses it).
        // --fast does the same with a snapshot and the change journal, so a second map re-reads
        // only what changed; without administrator rights it maps the usual way and says so.
        var mft = args.Contains("--mft", StringComparer.OrdinalIgnoreCase);
        var fast = args.Contains("--fast", StringComparer.OrdinalIgnoreCase);
        DevStorage.Core.Scanning.FolderTree tree;
        DevStorage.Core.Scanning.FastMapResult? fastResult = null;
        string method = "walk";
        string? fallbackReason = null;
        double? fastSeconds = null, walkSeconds = null;
        DevStorage.Core.Scanning.FolderTree? snapshotTree = null;
        DateTime? snapshotUtc = null;
        try
        {
            if (fast)
            {
                var attempt = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("The file table can be read on Windows only.");
                    fastResult = await Task.Run(() => DevStorage.Core.Scanning.MftReader.MapFast(root));
                    method = fastResult.Method;
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidDataException or IOException or PlatformNotSupportedException or NotSupportedException)
                {
                    // No administrator rights: the drive's saved snapshot, as of the last fast map, answers in seconds
                    // when the whole drive was asked for; files changed since are not seen, and the answer says so.
                    if (ex is UnauthorizedAccessException && Path.GetPathRoot(root) is { } r && string.Equals(r.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) &&
                        DevStorage.Core.Scanning.MftReader.TreeFromSnapshot(root) is { } saved && DevStorage.Core.Scanning.MftReader.SnapshotTimeUtc(root) is { } at)
                    {
                        snapshotTree = saved;
                        snapshotUtc = at;
                        method = "mft-snapshot";
                        fallbackReason = $"Without administrator rights, this is the drive as of the last fast map ({at.ToLocalTime():g}); files changed since are not seen. Run as administrator to bring it up to date.";
                    }
                    else
                        fallbackReason = ex is UnauthorizedAccessException
                            ? "Reading the drive's file table needs administrator rights; mapped the usual way instead."
                            : $"The drive's file table could not be read ({ex.Message}); mapped the usual way instead.";
                }
                fastSeconds = Math.Round(attempt.Elapsed.TotalSeconds, 2);
            }

            if (fastResult is not null) tree = fastResult.Tree;
            else if (snapshotTree is not null) tree = snapshotTree;
            else if (mft) tree = await Task.Run(() => DevStorage.Core.Scanning.MftReader.Map(root));
            else
            {
                var walk = System.Diagnostics.Stopwatch.StartNew();
                tree = await DevStorage.Core.Scanning.FolderTreeBuilder.BuildAsync(root);
                walkSeconds = Math.Round(walk.Elapsed.TotalSeconds, 2);
            }
        }
        catch (UnauthorizedAccessException)
        {
            return Fail(CliText.T("Reading the drive directly needs administrator permission. Run without --mft, or as administrator."), 3);
        }
        catch (InvalidDataException ex)
        {
            return Fail($"Could not read the drive directly: {ex.Message} Run without --mft.", 3);
        }
        if (fastResult is not null) method = fastResult.Method;
        else if (mft) method = "mft-full";
        if (!json && fallbackReason is not null) Console.WriteLine(fallbackReason);
        if (!json && fastResult?.Note is { } fastNote) Console.WriteLine(fastNote);

        // --save <file>: the window's elevated helper hands its map over in a file.
        if (ValueAfter(args, "--save") is { Length: > 0 } saveTo)
        {
            DevStorage.Core.Scanning.FolderTreeFile.Save(tree, saveTo);
            Console.WriteLine(CliText.F("Saved the map of {0} ({1:N0} folders) to {2}.", tree.Root.FullPath, tree.FolderCount, saveTo));
            return 0;
        }

        if (json)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.map/1");
                w.WriteBoolean("modifiesDisk", false);
                w.WriteString("root", tree.Root.FullPath);
                w.WriteNumber("folders", tree.FolderCount);
                w.WriteNumber("deniedFolders", tree.DeniedCount);
                w.WriteNumber("durationSeconds", Math.Round(tree.Elapsed.TotalSeconds, 2));
                // How the map was made: "walk" (every folder listed), "mft-full" (the whole file table read,
                // administrator) or "mft-incremental" (only the records the change journal named re-read).
                w.WriteString("method", method);
                if (fast)
                {
                    w.WriteBoolean("fastRequested", true);
                    w.WriteBoolean("fellBack", fastResult is null);
                    if (fallbackReason is not null) w.WriteString("fallbackReason", fallbackReason);
                    if (snapshotUtc is { } su) w.WriteString("snapshotUtc", su);   // method "mft-snapshot": the drive as of this time
                    if (fastSeconds is { } fs) w.WriteNumber("fastSeconds", fs);   // the fast attempt, whether it worked or not
                }
                if (walkSeconds is { } ws) w.WriteNumber("walkSeconds", ws);
                if (fastResult is { } fr)
                {
                    w.WriteString("snapshot", fr.Verdict.ToString());
                    w.WriteNumber("journalRecords", fr.JournalRecords);
                    w.WriteNumber("recordsReread", fr.RecordsReread);
                    w.WriteNumber("snapshotLoadSeconds", Math.Round(fr.SnapshotLoad.TotalSeconds, 2));
                    w.WriteNumber("tableReadSeconds", Math.Round(fr.TableRead.TotalSeconds, 2));
                    w.WriteBoolean("snapshotSaved", fr.SnapshotSaved);
                    if (fr.Note is not null) w.WriteString("note", fr.Note);
                }
                w.WritePropertyName("tree");
                WriteNode(w, tree.Root, depth);
                w.WriteEndObject();
            }
            Console.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
            return 0;
        }

        Console.WriteLine(CliText.F("{0} in {1:N0} files and {2:N0} folders, mapped in {3:F1}s.", Size(tree.Root.Bytes), tree.Root.FileCount, tree.FolderCount, tree.Elapsed.TotalSeconds));
        if (fastResult is { } fr2)
            Console.WriteLine(fr2.Method == "mft-incremental"
                ? CliText.F("From the file table: {0:N0} changed records re-read ({1:N0} journal entries), snapshot loaded in {2:F1}s.", fr2.RecordsReread, fr2.JournalRecords, fr2.SnapshotLoad.TotalSeconds)
                : CliText.F("From the file table, read in full ({0}); the next --fast map re-reads only what changed.", fr2.Verdict));
        if (tree.DeniedCount > 0)
            Console.WriteLine(CliText.F("{0:N0} folders could not be read without admin rights; their size is not included.", tree.DeniedCount));
        Console.WriteLine();
        PrintNode(tree.Root, 0, depth);
        return 0;

        static void PrintNode(DevStorage.Core.Scanning.FolderNode node, int level, int maxDepth)
        {
            if (level > 0) Console.WriteLine($"{Size(node.Bytes),10}  {new string(' ', (level - 1) * 2)}{node.Name}{(node.Denied ? CliText.T("  (no access)") : "")}");
            if (level >= maxDepth) return;
            foreach (var child in node.Children.Take(level == 0 ? 20 : 8)) PrintNode(child, level + 1, maxDepth);
        }

        static void WriteNode(Utf8JsonWriter w, DevStorage.Core.Scanning.FolderNode node, int remaining)
        {
            w.WriteStartObject();
            w.WriteString("name", node.Name);
            w.WriteNumber("bytes", node.Bytes);
            w.WriteNumber("files", node.FileCount);
            if (node.Denied) w.WriteBoolean("denied", true);
            if (remaining > 0 && node.Children.Count > 0)
            {
                w.WriteStartArray("children");
                foreach (var c in node.Children.Take(50)) WriteNode(w, c, remaining - 1);
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
    }

    private static async Task<int> MediaAsync(string[] args, bool json)
    {
        var duplicates = !args.Contains("--no-duplicates", StringComparer.OrdinalIgnoreCase);
        if (!json) Console.WriteLine(duplicates ? CliText.T("Looking for large media and duplicates (this reads large files, so it takes a while)...\n") : "");

        var report = await DevStorage.Core.Analysis.MediaReport.AnalyseAsync(findDuplicates: duplicates);

        if (json)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.media/1");
                w.WriteBoolean("modifiesDisk", false);
                w.WriteStartArray("folders");
                foreach (var f in report.Folders) w.WriteStringValue(f);
                w.WriteEndArray();
                w.WriteStartArray("largest");
                foreach (var m in report.Largest.Take(50))
                {
                    w.WriteStartObject();
                    w.WriteString("path", m.Path);
                    w.WriteNumber("bytes", m.Bytes);
                    w.WriteString("lastUsedUtc", m.LastUsedUtc);
                    w.WriteBoolean("cloudOnly", m.CloudOnly);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteNumber("duplicateBytes", report.DuplicateBytes);
                w.WriteStartArray("duplicates");
                foreach (var d in report.Duplicates)
                {
                    w.WriteStartObject();
                    w.WriteNumber("sizeBytes", d.SizeBytes);
                    w.WriteStartArray("paths");
                    foreach (var p in d.Paths) w.WriteStringValue(p);
                    w.WriteEndArray();
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            Console.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
            return 0;
        }

        Console.WriteLine(CliText.F("Largest media in {0}:\n", string.Join(", ", report.Folders.Select(Path.GetFileName))));
        foreach (var m in report.Largest.Take(20))
            Console.WriteLine(CliText.F("  {0,10}  last opened {1:yyyy-MM-dd}  {2}{3}", Size(m.Bytes), m.LastUsedUtc.ToLocalTime(), m.Path, (m.CloudOnly ? CliText.T("  (in the cloud only)") : "")));
        if (report.Largest.Count == 0) Console.WriteLine(CliText.T("  No media files over 200 MB."));

        if (duplicates)
        {
            Console.WriteLine(CliText.F("\nSaved more than once (identical content): {0} could be freed by keeping one copy.", Size(report.DuplicateBytes)));
            foreach (var d in report.Duplicates.Take(10))
            {
                Console.WriteLine(CliText.F("  {0,10} each:", Size(d.SizeBytes)));
                foreach (var p in d.Paths) Console.WriteLine($"              {p}");
            }
        }

        Console.WriteLine(CliText.T("\n  Nothing was changed. These are your own files, so this tool never removes them;"));
        Console.WriteLine(CliText.T("  move finished footage to an external drive, or delete copies you do not need."));
        return 0;
    }

    /// <summary>growth [--days 30] [--json] : what grew most over a span, from stored scan history.</summary>
    private static async Task<int> GrowthAsync(string[] args, bool json)
    {
        var days = ValueAfter(args, "--days") is { } d && double.TryParse(d, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var parsed) && parsed > 0 ? parsed : 30;

        IReadOnlyList<DevStorage.Core.History.Snapshot> history;
        try
        {
            history = await new SqliteSnapshotStore(SqliteSnapshotStore.DefaultDatabasePath).GetAllAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            return Fail($"Cannot read the scan history: {ex.Message}", 1);
        }

        var result = DevStorage.Core.History.GrowthWindow.Select(history, days);

        if (json)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.growth/1");
                w.WriteBoolean("modifiesDisk", false);
                w.WriteNumber("requestedDays", days);
                if (result is not null)
                {
                    w.WriteString("fromUtc", result.Baseline.TakenAtUtc);
                    w.WriteString("toUtc", result.Latest.TakenAtUtc);
                    w.WriteNumber("actualDays", Math.Round(result.ActualDays, 1));
                    w.WriteNumber("totalDeltaBytes", result.Delta.TotalDeltaBytes);
                    w.WriteStartArray("growers");
                    foreach (var g in result.Growers)
                    {
                        w.WriteStartObject();
                        w.WriteString("id", g.LocationId);
                        w.WriteString("name", DevStorage.Core.Locations.ChromiumAppCacheProvider.Describe(g.LocationId, g.DisplayName));
                        w.WriteNumber("deltaBytes", g.DeltaBytes);
                        w.WriteNumber("currentBytes", g.CurrentBytes);
                        w.WriteEndObject();
                    }
                    w.WriteEndArray();
                }
                else
                {
                    w.WriteString("problem", "Not enough history yet: at least two scans are needed.");
                }
                w.WriteEndObject();
            }
            Console.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
            return 0;
        }

        if (result is null)
        {
            Console.WriteLine(CliText.T("Not enough history yet. Scan again in a few days (or schedule --quiet scans)."));
            return 0;
        }

        // Worded as the window words it, so it is translated the same way.
        var shownDays = (int)Math.Round(result.ActualDays < days - 0.5 ? result.ActualDays : days);
        Console.WriteLine(CliText.F(shownDays == 1 ? "What grew most over the last {0} day" : "What grew most over the last {0} days", shownDays) +
                          (result.ActualDays < days - 0.5 ? " " + CliText.T("(history only goes back that far)") : "") + ":\n");
        // Names padded to the longest shown (within reason), so "now" lines up even past 30 characters.
        var shown = result.Growers.Take(15)
            .Select(g => (g, Name: DevStorage.Core.Locations.ChromiumAppCacheProvider.Describe(g.LocationId, g.DisplayName))).ToList();
        var width = Math.Min(48, shown.Select(s => s.Name.Length).DefaultIfEmpty(0).Max());
        foreach (var (g, name) in shown)
            Console.WriteLine(CliText.F("  +{0,10}  {1,-30} now {2}", Size(g.DeltaBytes), name.PadRight(width), Size(g.CurrentBytes)));
        if (result.Growers.Count == 0) Console.WriteLine(CliText.T("  Nothing grew."));

        Console.WriteLine(CliText.F("\n  Net change across tracked locations: {0}{1}.", (result.Delta.TotalDeltaBytes >= 0 ? "+" : "-"), Size(Math.Abs(result.Delta.TotalDeltaBytes))));
        Console.WriteLine(CliText.T("  Locations first tracked during this span are not counted as growth."));
        return 0;
    }

    private static bool SamePath(string? a, string b) =>
        a is not null && string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>models [--json] : local AI models one by one, with last use and the tool's remove command.</summary>
    private static int Models(bool json)
    {
        var models = DevStorage.Core.Analysis.ModelInventory.Analyse();
        var unfinished = DevStorage.Core.Analysis.ModelInventory.UnfinishedDownloads(DateTime.UtcNow);
        var (unusedFiles, unusedBytes) = DevStorage.Core.Analysis.ModelInventory.OllamaUnused(DateTime.UtcNow);
        var ollamaRoute = DevStorage.Core.Analysis.ModelInventory.OllamaKeepsUnused
            ? CliText.T("Ollama keeps them because OLLAMA_NOPRUNE is set; without it, Ollama removes them when it starts.")
            : CliText.T("Ollama removes them itself when it starts: quit Ollama and open it again.");
        var usage = LastAccessTracking.Detect() == LastAccessAvailability.Enabled ? "used" : "modified";

        if (json)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.models/1");
                w.WriteBoolean("modifiesDisk", false);
                w.WriteString("lastUsedBasis", usage == "used" ? "accessed" : "modified");
                w.WriteStartArray("models");
                foreach (var m in models)
                {
                    w.WriteStartObject();
                    w.WriteString("tool", m.Tool);
                    w.WriteString("name", m.Name);
                    w.WriteNumber("bytes", m.Bytes);
                    if (m.LastUsedUtc is { } at) w.WriteString("lastUsedUtc", at);
                    w.WriteString("removeCommand", m.RemoveCommand);
                    if (m.OldVersions > 0) { w.WriteNumber("oldVersions", m.OldVersions); w.WriteNumber("oldVersionsBytes", m.OldVersionsBytes); }
                    if (m.SharedWith.Count > 0)
                    {
                        w.WriteStartArray("sharedWith"); foreach (var n in m.SharedWith) w.WriteStringValue(n); w.WriteEndArray();
                        w.WriteNumber("freedIfRemovedBytes", m.FreedIfRemovedBytes ?? 0);
                    }
                    if (m.AlsoIn.Count > 0)
                    {
                        w.WriteStartArray("alsoIn"); foreach (var n in m.AlsoIn) w.WriteStringValue(n); w.WriteEndArray();
                        w.WriteNumber("duplicateBytes", m.DuplicateBytes);
                    }
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                // Downloads that stopped part way, a day or more untouched: space no model can load.
                w.WriteStartArray("unfinished");
                foreach (var d in unfinished)
                {
                    w.WriteStartObject();
                    w.WriteString("tool", d.Tool);
                    if (d.Model.Length > 0) w.WriteString("model", d.Model);
                    w.WriteString("path", d.Path);
                    w.WriteNumber("bytes", d.Bytes);
                    w.WriteString("lastWrittenUtc", d.LastWriteUtc);
                    w.WriteString("resume", d.ResumeHint);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                // Ollama files no model uses any more: Ollama removes them itself when it starts.
                if (unusedFiles > 0)
                {
                    w.WriteStartObject("ollamaUnused");
                    w.WriteNumber("files", unusedFiles);
                    w.WriteNumber("bytes", unusedBytes);
                    w.WriteString("route", ollamaRoute);
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }
            Console.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
            return 0;
        }

        if (unusedFiles > 0)
            Console.WriteLine($"  {Size(unusedBytes),10}  {CliText.T("Ollama files no model uses")} ({unusedFiles}). {ollamaRoute}\n");
        foreach (var d in unfinished)
            Console.WriteLine(CliText.F("  {0,10}  Unfinished {1} download{2}, untouched since {3:yyyy-MM-dd}: {4}\n              {5}.", Size(d.Bytes), d.Tool, (d.Model.Length > 0 ? CliText.F(" of {0}", d.Model) : ""), d.LastWriteUtc.ToLocalTime(), d.Path, d.ResumeHint));
        if (unfinished.Count > 0) Console.WriteLine();

        if (models.Count == 0)
        {
            Console.WriteLine(CliText.T("No Ollama, Hugging Face or LM Studio models found."));
            return 0;
        }

        Console.WriteLine(CliText.F("Local models, largest first (dates are when last {0}):\n", usage));
        foreach (var m in models)
        {
            var when = m.LastUsedUtc is { } at ? $"{usage} {at.ToLocalTime():yyyy-MM-dd}" : "";
            Console.WriteLine($"  {Size(m.Bytes),10}  {m.Tool,-13} {m.Name,-45} {when}");
            if (m.OldVersions > 0)
                Console.WriteLine(CliText.F("              {0} older version(s) kept: {1}. {2} lets you remove only those.", m.OldVersions, Size(m.OldVersionsBytes), "hf cache prune"));
            if (m.SharedWith.Count > 0)
                Console.WriteLine(CliText.F("              Same files as {0}; removing only this frees {1}.", string.Join(", ", m.SharedWith), Size(m.FreedIfRemovedBytes ?? 0)));
            if (m.AlsoIn.Count > 0)
                Console.WriteLine(CliText.F("              Stored twice: the same {0} file is also in {1}. Keep it in one tool.", Size(m.DuplicateBytes), string.Join(", ", m.AlsoIn)));
        }

        Console.WriteLine(CliText.T("\n  Nothing was changed. Remove a model with its tool, for example:"));
        Console.WriteLine($"    {models[0].RemoveCommand}");
        return 0;
    }

    /// <summary>docker [--json] : what Docker itself says is reclaimable. Read-only.</summary>
    private static int Docker(bool json)
    {
        var report = DevStorage.Core.Analysis.DockerReclaimable.Analyse();
        var images = report.Running ? DevStorage.Core.Analysis.DockerImages.List() ?? [] : [];

        if (json)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.docker/1");
                w.WriteBoolean("modifiesDisk", false);
                w.WriteBoolean("running", report.Running);
                if (report.Problem is not null) w.WriteString("problem", report.Problem);
                w.WriteNumber("reclaimableBytes", report.ReclaimableBytes);
                w.WriteString("note", "Pruning frees space inside Docker's virtual disk; on Windows the disk file must then be compacted to return it.");
                w.WriteStartArray("usage");
                foreach (var u in report.Usage)
                {
                    w.WriteStartObject();
                    w.WriteString("type", u.Type);
                    w.WriteNumber("total", u.Total);
                    w.WriteNumber("active", u.Active);
                    w.WriteNumber("sizeBytes", u.SizeBytes);
                    w.WriteNumber("reclaimableBytes", u.ReclaimableShownBytes);
                    if (u.Overcounted) w.WriteNumber("dockerReportedReclaimableBytes", u.ReclaimableBytes);
                    if (u.Command is not null) w.WriteString("dockerCommand", u.Command);
                    if (u.Caution is not null) w.WriteString("caution", u.Caution);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteStartArray("images");
                foreach (var i in images)
                {
                    w.WriteStartObject();
                    w.WriteString("name", i.Name);
                    w.WriteNumber("bytes", i.Bytes);
                    w.WriteNumber("containers", i.Containers);
                    w.WriteBoolean("running", i.Running);
                    w.WriteBoolean("unused", i.Unused);
                    if (i.LastUsedUtc is { } used) w.WriteString("lastUsedUtc", used);
                    w.WriteString("removeCommand", i.RemoveCommand);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            Console.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
            return 0;
        }

        if (!report.Running)
        {
            Console.WriteLine(report.Problem);
            return 0;
        }

        Console.WriteLine(CliText.T("What Docker says is reclaimable:\n"));
        foreach (var u in report.Usage)
        {
            Console.WriteLine(CliText.F("  {0,-14} {1,10} of {2,10}   ({3} of {4} in use)", u.Type, Size(u.ReclaimableShownBytes), Size(u.SizeBytes), u.Active, u.Total) +
                (u.Overcounted ? CliText.F("  (Docker said {0}, more than the total; shown capped)", Size(u.ReclaimableBytes)) : ""));
            if (u.Command is not null && u.ReclaimableBytes > 0) Console.WriteLine($"                 {u.Command}");
            if (u.Caution is not null && u.ReclaimableBytes > 0) Console.WriteLine($"                 {u.Caution}");
        }

        if (images.Any(i => i.Unused))
        {
            Console.WriteLine(CliText.T("\nImages no container was made from (used by nothing on this PC):"));
            foreach (var i in images.Where(i => i.Unused)) Console.WriteLine($"  {Size(i.Bytes),10}  {i.Name}   {i.RemoveCommand}");
        }
        foreach (var i in images.Where(i => !i.Unused && i.LastUsedUtc is { } u && DateTime.UtcNow - u > TimeSpan.FromDays(90)))
            Console.WriteLine(CliText.F("  {0,10}  {1}  last used {2:yyyy-MM-dd}", Size(i.Bytes), i.Name, i.LastUsedUtc));

        Console.WriteLine(CliText.F("\n  {0} in total. Pruning frees space inside Docker's virtual disk;", Size(report.ReclaimableBytes)));
        Console.WriteLine(CliText.T("  on Windows that disk does not shrink by itself (see the virtual disk advice in a scan)."));
        Console.WriteLine(CliText.T("  Nothing was changed."));
        return 0;
    }

    private static async Task<int> UnusedNuGetAsync(string[] args, bool json)
    {
        var root = args.Skip(1).FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal));
        if (root is null || !Directory.Exists(root))
            return Fail(CliText.T("unused-nuget needs the folder your projects are in, for example: unused-nuget C:\\code"), 2);

        var result = await DevStorage.Core.Analysis.NuGetReachability.AnalyseAsync([Path.GetFullPath(root)]);

        if (json)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.unused-nuget/1");
                w.WriteBoolean("modifiesDisk", false);
                w.WriteString("packagesFolder", result.PackagesFolder);
                w.WriteString("projectsRoot", root);
                w.WriteNumber("projectsFound", result.ProjectsFound);
                w.WriteNumber("versionsCached", result.VersionsCached);
                w.WriteNumber("versionsReferenced", result.VersionsReferenced);
                // Without projects nothing is judged, and no version is listed as unused.
                var judged = result.ProjectsFound > 0;
                w.WriteBoolean("judged", judged);
                w.WriteNumber("unusedBytes", judged ? result.UnusedBytes : 0);
                w.WriteNumber("sdkPacksNotJudged", result.SdkPacks.Count);
                w.WriteNumber("sdkPackBytes", result.SdkPackBytes);
                w.WriteStartArray("unused");
                foreach (var u in judged ? result.Unused : [])
                {
                    w.WriteStartObject();
                    w.WriteString("id", u.Id);
                    w.WriteString("version", u.Version);
                    w.WriteString("path", u.Path);
                    w.WriteNumber("bytes", u.Bytes);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            Console.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
            return 0;
        }

        Console.WriteLine(CliText.F("NuGet packages folder: {0}", result.PackagesFolder));
        Console.WriteLine(CliText.F("Projects found under {0}: {1}\n", root, result.ProjectsFound));

        // With no projects, "used by none of them" is true of every package and
        // means nothing; saying it would read as advice to remove them all.
        if (result.ProjectsFound == 0)
        {
            Console.WriteLine(CliText.T("  No restored .NET projects there (no obj\\project.assets.json), so nothing can be judged."));
            Console.WriteLine(CliText.T("  Point it at the folder that holds your .NET projects, after building them once."));
            return 0;
        }
        Console.WriteLine(CliText.F("  {0:N0} package versions cached, ", result.VersionsCached) +
                          CliText.F("{0:N0} not used by any of those projects ({1}).\n", result.Unused.Count, Size(result.UnusedBytes)));

        foreach (var u in result.Unused.Take(15))
            Console.WriteLine($"  {Size(u.Bytes),10}  {u.Id} {u.Version}");
        if (result.Unused.Count > 15) Console.WriteLine(CliText.F("  ... and {0:N0} more", result.Unused.Count - 15));

        if (result.SdkPacks.Count > 0)
        {
            Console.WriteLine(CliText.F("\n  Not judged: {0} .NET SDK and build packs ({1}).", result.SdkPacks.Count, Size(result.SdkPackBytes)));
            Console.WriteLine(CliText.T("  The SDK uses these for publishing and targeting, and project files do not"));
            Console.WriteLine(CliText.T("  reliably record that, so they are never called unused."));
        }

        Console.WriteLine(CliText.T("\n  Only projects under that folder were checked. A project elsewhere that needs"));
        Console.WriteLine(CliText.T("  one of these will download it again on its next restore. Nothing was changed."));
        Console.WriteLine(CliText.F("  To plan removing them:  sparewise plan --free <size> --only nuget-packages --nuget-projects \"{0}\"", root));
        return 0;
    }

    private static int Apply(string[] args, bool json, UndoWindow undo)
    {
        if (args.Length < 2) return Fail(CliText.T("apply needs a plan id"), 2);

        var plan = new PlanStore(PlanStore.DefaultFolder).Load(args[1]);
        if (plan is null) return Fail(CliText.F("No plan with id {0}", args[1]), 2);

        var policy = PlanStore.LoadPolicy(PlanStore.DefaultPolicyPath);
        var confirmed = false;

        if (!Console.IsInputRedirected)
        {
            // A person at a console confirms. With --json the question goes to stderr so stdout stays one JSON object.
            var say = json ? Console.Error : Console.Out;
            say.WriteLine(plan.TotalBytes > plan.PlannedBytes
                ? CliText.F("This changes {0}, at most {1} if a program keeps files open, in up to {2} place(s):", Size(plan.PlannedBytes), Size(plan.TotalBytes), plan.Steps.Count)
                : CliText.F("This changes {0} in {1} place(s):", Size(plan.TotalBytes), plan.Steps.Count));
            foreach (var step in plan.Steps) say.WriteLine($"  {Size(step.Bytes),10}  {Wording.Action(step.Action),-14}  {step.Path}{(step.OnlyIfShort ? "  " + CliText.T("(only if needed)") : "")}");
            say.Write("\n" + CliText.F("Type {0} to confirm, anything else to cancel:", plan.ConfirmationCode) + " ");

            confirmed = string.Equals(Console.ReadLine()?.Trim(), plan.ConfirmationCode, StringComparison.OrdinalIgnoreCase);
            if (!confirmed)
            {
                if (json) Console.WriteLine(OutcomeJson(new ApplyOutcome { Applied = false, RunId = null, Refusal = "Cancelled by the person.", Steps = [] }, plan.Id, plan));
                else Console.WriteLine(CliText.T("Cancelled. Nothing changed."));
                return 1;
            }
        }

        var locations = CompositeLocationProvider.Default.GetLocations().ToDictionary(l => l.Id);
        // A step must point exactly at where its location really is: a saved plan is a file, and one edited to
        // call some other folder "npm cache" must not pass because that folder happens to look harmless.
        var resolver = new PathResolver();
        var executor = new Executor(undo, PendingPlans.Verdict(locations.Values, resolver), PlanStore.DefaultAuditPath);

        var outcome = executor.Apply(plan, policy, confirmed);

        if (json)
        {
            Console.WriteLine(OutcomeJson(outcome, plan.Id, plan));
        }
        else if (!outcome.Applied)
        {
            Console.Error.WriteLine("sparewise: " + CliText.F("not applied. {0}", outcome.Refusal));
        }
        else
        {
            Console.WriteLine("  " + Verification.Describe(outcome, outcome.GoalBytes, HeldOpenBy(outcome)));
            foreach (var s in outcome.Steps)
                Console.WriteLine($"  {s.Status,-8} {s.Step.Path}{(s.Detail is null ? "" : "  (" + s.Detail + ")")}");
            var done = outcome.Steps.Where(s => s.Status == StepStatus.Done).Select(s => s.Step.Action).ToList();
            if (done.Count > 0 && done.All(a => a == ActionKind.Compress))
            {
                Console.WriteLine("\n  " + CliText.F("Shrunk. To put them back to full size:  sparewise undo {0}", outcome.RunId));
            }
            else
            {
                Console.WriteLine("\n  " + CliText.F("Moved {0} out of the way. The space is not free yet (see: sparewise held).", Size(outcome.RemovedBytes)));
                Console.WriteLine("  " + CliText.F("To put it back:  sparewise undo {0}", outcome.RunId));
                if (done.Contains(ActionKind.Recycle))
                    Console.WriteLine("  " + CliText.F("What went to the {0} is put back from the {0}.", CliText.T(Wording.BinName)));
            }
        }

        return outcome.Applied ? 0 : 3;
    }

    private static int Undo(string[] args, bool json, UndoWindow undo)
    {
        if (args.Length < 2) return Fail(CliText.T("undo needs a run id"), 2);

        var executor = new Executor(undo, (_, _) => new CleanupVerdict
        {
            Eligibility = CleanupEligibility.Refused, Reason = "undo never removes"
        }, PlanStore.DefaultAuditPath);

        var results = executor.Undo(args[1]);
        var decompressed = executor.UndoCompression(args[1]);
        foreach (var (path, result) in decompressed)
            if (!json) Console.WriteLine($"  {(result.Succeeded ? CliText.T("Full size again") : CliText.T("Still shrunk")),-17} {path}{(result.Error is null ? "" : "  (" + result.Error + ")")}");

        if (json)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("runId", args[1]);
                w.WriteStartArray("items");
                foreach (var (item, result) in results)
                {
                    w.WriteStartObject();
                    w.WriteString("path", item.OriginalPath);
                    w.WriteBoolean("restored", result.Restored);
                    if (result.Error is not null) w.WriteString("error", result.Error);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteStartArray("decompressed");
                foreach (var (path, result) in decompressed)
                {
                    w.WriteStartObject();
                    w.WriteString("path", path);
                    w.WriteBoolean("succeeded", result.Succeeded);
                    if (result.Error is not null) w.WriteString("error", result.Error);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            Console.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
        }
        else if (results.Count == 0 && decompressed.Count == 0)
        {
            Console.WriteLine(CliText.T("Nothing from that run can be undone: nothing it set aside is still there, and it shrank nothing."));
        }
        else
        {
            foreach (var (item, result) in results)
                Console.WriteLine($"  {(result.Restored ? CliText.T("Put back") : CliText.T("Not put back")),-13} {item.OriginalPath}{(result.Error is null ? "" : "  (" + result.Error + ")")}");
        }

        return results.All(r => r.Result.Restored) && decompressed.All(d => d.Result.Succeeded) ? 0 : 3;
    }

    private static int Held(bool json, UndoWindow undo)
    {
        var items = undo.List();

        if (json)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteNumber("heldBytes", items.Sum(i => i.Bytes));
                w.WriteStartArray("items");
                foreach (var i in items)
                {
                    w.WriteStartObject();
                    w.WriteString("id", i.Id);
                    w.WriteString("name", i.DisplayName);
                    w.WriteString("originalPath", i.OriginalPath);
                    w.WriteNumber("bytes", i.Bytes);
                    w.WriteString("heldAtUtc", i.HeldAtUtc);
                    w.WriteString("expiresAtUtc", i.ExpiresAtUtc);
                    if (i.RunId is not null) w.WriteString("runId", i.RunId);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            Console.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
            return 0;
        }

        if (items.Count == 0)
        {
            Console.WriteLine(CliText.T("Nothing is set aside."));
            return 0;
        }

        Console.WriteLine(CliText.F("Set aside: {0}, still using space until it is deleted for good or moves on to the {1}", Size(items.Sum(i => i.Bytes)), CliText.T(Wording.BinName)) + "\n");
        foreach (var i in items)
            Console.WriteLine($"  {Size(i.Bytes),10}  " + CliText.F("can be put back until {0}", i.ExpiresAtUtc.ToLocalTime().ToString("yyyy-MM-dd")) + CliText.F("  {0}  (undo {1})", i.OriginalPath, i.RunId));
        return 0;
    }

    private static string PlanJson(Plan plan, Policy policy)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("schema", "devstorage.plan/1");
            w.WriteString("planId", plan.Id);
            w.WriteString("expiresUtc", plan.ExpiresUtc);
            w.WriteNumber("targetBytes", plan.TargetBytes);
            w.WriteNumber("totalBytes", plan.TotalBytes);
            w.WriteNumber("plannedBytes", plan.PlannedBytes);
            w.WriteBoolean("fullyReversible", plan.FullyReversible);
            w.WriteNumber("freesNowBytes", plan.FreesNowBytes);
            w.WriteBoolean("modifiesDisk", false);

            var refusal = Executor.UnattendedRefusal(plan, policy);
            w.WriteBoolean("canApplyUnattended", refusal is null);
            if (refusal is not null) w.WriteString("needsPersonBecause", refusal);

            w.WriteStartArray("steps");
            foreach (var s in plan.Steps)
            {
                w.WriteStartObject();
                w.WriteString("itemId", s.ItemId);
                w.WriteString("name", DevStorage.Core.Locations.ChromiumAppCacheProvider.Describe(s.ItemId, s.Name));
                w.WriteString("path", s.Path);
                w.WriteNumber("bytes", s.Bytes);
                w.WriteString("action", s.Action.ToString());
                w.WriteString("evidence", s.Reason);
                if (s.OnlyIfShort) w.WriteBoolean("onlyIfShort", true);
                w.WriteNumber("freesNowBytes", s.FreesNowBytes);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static string OutcomeJson(ApplyOutcome outcome, string? planId = null, Plan? plan = null)
    {
        using var buffer = new MemoryStream();
        using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            w.WriteStartObject();
            w.WriteString("schema", "devstorage.apply/1");
            w.WriteBoolean("applied", outcome.Applied);
            if (planId is not null) w.WriteString("planId", planId);
            if (outcome.RunId is not null) w.WriteString("runId", outcome.RunId);
            if (outcome.Refusal is not null) w.WriteString("refusal", outcome.Refusal);
            w.WriteNumber("removedBytes", outcome.RemovedBytes);
            // Verification: measured free space and what still waits in the Recycle Bin or undo window.
            if (outcome.FreeBytesBefore is { } fb) w.WriteNumber("freeBytesBefore", fb);
            if (outcome.FreeBytesAfter is { } fa) w.WriteNumber("freeBytesAfter", fa);
            if (outcome.FreedNowBytes is { } fn) w.WriteNumber("freedNowBytes", fn);
            w.WriteNumber("expectedFreedNowBytes", outcome.ExpectedFreedNowBytes);
            w.WriteNumber("pendingBytes", outcome.PendingBytes);
            w.WriteNumber("shrunkBytes", outcome.ShrunkBytes);
            var heldOpenBy = HeldOpenBy(outcome);
            w.WriteString("verification", Verification.Describe(outcome, outcome.GoalBytes, heldOpenBy));
            if (heldOpenBy.Count > 0)
            {
                w.WriteStartArray("heldOpenBy");
                foreach (var name in heldOpenBy) w.WriteStringValue(name);
                w.WriteEndArray();
            }
            // What the plan proposes, so an agent can explain it to the person even when nothing ran.
            if (plan is not null)
            {
                if (plan.TargetBytes > 0) w.WriteNumber("goalBytes", plan.TargetBytes);
                w.WriteNumber("plannedBytes", plan.PlannedBytes);
                w.WriteStartArray("planned");
                foreach (var p in plan.Steps)
                {
                    w.WriteStartObject();
                    w.WriteString("name", p.Name);
                    w.WriteString("path", p.Path);
                    w.WriteNumber("bytes", p.Bytes);
                    w.WriteString("action", p.Action.ToString());
                    w.WriteString("why", p.Reason);
                    if (p.OnlyIfShort) w.WriteBoolean("onlyIfShort", true);
                    w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            w.WriteStartArray("steps");
            foreach (var s in outcome.Steps)
            {
                w.WriteStartObject();
                w.WriteString("path", s.Step.Path);
                w.WriteString("status", s.Status.ToString());
                if (s.Detail is not null) w.WriteString("detail", s.Detail);
                if (s.MovedBytes is { } movedBytes) w.WriteNumber("movedBytes", movedBytes);
                if (s.LeftInUse > 0) w.WriteNumber("leftInUse", s.LeftInUse);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>
    /// limits [--json] : what keeps caches from growing back, using each tool's own
    /// setting. limits gradle --days N [--built-days N] sets Gradle's cleanup;
    /// limits gradle --reset goes back to Gradle's defaults. Docker is shown only:
    /// its settings file is Docker Desktop's to change.
    /// </summary>
    private static int Limits(string[] args, bool json)
    {
        var gradleHome = ValueAfter(args, "--gradle-home") ?? DevStorage.Core.Budgets.GradleRetention.DefaultGradleHome();

        if (args.Length > 1 && args[1] == "gradle")
        {
            var reset = args.Contains("--reset", StringComparer.OrdinalIgnoreCase);
            var days = ValueAfter(args, "--days");
            var builtDays = ValueAfter(args, "--built-days");

            if (!reset && days is null)
                return Fail("limits gradle needs --days <n> (for example --days 14) or --reset", 2);

            int downloaded = 0, built = 0;
            if (!reset &&
                (!int.TryParse(days, out downloaded) ||
                 !int.TryParse(builtDays ?? DevStorage.Core.Budgets.GradleRetention.DefaultCreatedDays.ToString(CultureInfo.InvariantCulture), out built)))
                return Fail("--days and --built-days take a whole number of days", 2);

            // A setting that changes every future build: a person confirms it.
            if (Console.IsInputRedirected)
                return Fail("changing Gradle's settings needs a person at the console to confirm.", 3);

            Console.WriteLine(reset
                ? CliText.T("This removes Sparewise's Gradle setting, so Gradle goes back to its defaults (30 and 7 days).")
                : CliText.F("Gradle will remove downloaded files unused for {0} days and files it built unused for {1} days, by itself.\n", downloaded, built) +
                  CliText.F("It writes one file: {0}\n", Path.Combine(gradleHome, "init.d", DevStorage.Core.Budgets.GradleRetention.FileName)) +
                  CliText.T("Undo any time with:  sparewise limits gradle --reset"));
            Console.Write(CliText.T("Type yes to go ahead, anything else to cancel: "));
            if (!string.Equals(Console.ReadLine()?.Trim(), "yes", StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine(CliText.T("Cancelled. Nothing changed."));
                return 1;
            }

            var error = reset
                ? DevStorage.Core.Budgets.GradleRetention.Reset(gradleHome)
                : DevStorage.Core.Budgets.GradleRetention.Apply(gradleHome, downloaded, built);
            if (error is not null) return Fail(error, 3);

            Console.WriteLine(reset ? CliText.T("Done. Gradle's defaults apply again.") : CliText.T("Done. Gradle applies it from the next build."));
            return 0;
        }

        var gradle = DevStorage.Core.Budgets.GradleRetention.Read(gradleHome);
        var docker = DevStorage.Core.Budgets.DockerBuildCacheLimit.Read(DevStorage.Core.Budgets.DockerBuildCacheLimit.DefaultConfigPath());
        var vs = DevStorage.Core.Budgets.VisualStudioPackageCache.Read();

        if (json)
        {
            using var buffer = new MemoryStream();
            using (var w = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.limits/1");
                w.WriteStartObject("gradle");
                w.WriteString("state", gradle.State.ToString());
                w.WriteString("gradleHome", gradle.GradleHome);
                if (gradle.DownloadedDays is { } d) w.WriteNumber("downloadedDays", d);
                if (gradle.CreatedDays is { } c) w.WriteNumber("createdDays", c);
                if (gradle.OtherScript is not null) w.WriteString("setIn", gradle.OtherScript);
                w.WriteEndObject();
                w.WriteStartObject("docker");
                w.WriteBoolean("settingsFileFound", docker.ConfigFound);
                if (docker.GcEnabled is { } enabled) w.WriteBoolean("buildCacheCleanup", enabled);
                if (docker.Limit is not null) w.WriteString("limit", docker.Limit);
                w.WriteString("advice", docker.Advice);
                w.WriteEndObject();
                // Visual Studio's installer package cache: kept after installing (the default) or not, by the HKLM policy.
                w.WriteStartObject("visualStudio");
                w.WriteBoolean("installed", vs.Situation != DevStorage.Core.Budgets.VsPackageCacheSituation.NotInstalled);
                w.WriteString("folder", vs.Folder);
                if (vs.Bytes is { } vb) w.WriteNumber("bytes", vb);
                if (vs.KeepDownloadedPayloads is { } keep) w.WriteBoolean("keepDownloadedPayloads", keep);
                if (vs.CachePath is not null) w.WriteString("cachePath", vs.CachePath);
                w.WriteString("advice", vs.Advice);
                w.WriteEndObject();
                w.WriteEndObject();
            }
            Console.WriteLine(Encoding.UTF8.GetString(buffer.ToArray()));
            return 0;
        }

        Console.WriteLine(CliText.T("Keeping caches from growing back, with each tool's own setting\n"));
        Console.WriteLine(CliText.T("  Gradle"));
        Console.WriteLine(gradle.State switch
        {
            DevStorage.Core.Budgets.GradleRetentionState.NoGradle => CliText.T("    Not used on this computer."),
            DevStorage.Core.Budgets.GradleRetentionState.Defaults =>
                CliText.T("    Gradle's defaults: removes downloads unused for 30 days, built files unused for 7.\n") +
                CliText.T("    Shorter:  sparewise limits gradle --days 14"),
            DevStorage.Core.Budgets.GradleRetentionState.SetHere =>
                CliText.F("    Set here: removes downloads unused for {0} days, built files unused for {1}.\n", gradle.DownloadedDays, gradle.CreatedDays) +
                CliText.T("    Back to Gradle's defaults:  sparewise limits gradle --reset"),
            _ => CliText.F("    Already set by you in {0}; left as it is.", gradle.OtherScript)
        });
        Console.WriteLine(CliText.T("\n  Docker build cache"));
        Console.WriteLine($"    {docker.Advice}");
        if (vs.Situation != DevStorage.Core.Budgets.VsPackageCacheSituation.NotInstalled)
        {
            Console.WriteLine(CliText.T("\n  Visual Studio installer packages"));
            Console.WriteLine($"    {vs.Advice}");
        }
        Console.WriteLine(CliText.T("\n  npm and pip have no size limit to set; clear their caches when they grow."));
        return 0;
    }

    private static string? ValueAfter(string[] args, string flag)
    {
        var i = Array.FindIndex(args, a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>"20GB", "512MB", "1.5TB", or plain bytes, up to 1 PB. Binary units, as the rest of the tool reports.</summary>
    internal static long? ParseSize(string text) => DevStorage.Core.Analysis.FileQuery.ParseSize(text.Trim());

    private static string Size(long bytes)
    {
        string[] u = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        var i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return $"{v:F1} {u[i]}";
    }

    /// <summary>
    /// A progress line for a person at a console, on the error stream so JSON on standard output is untouched.
    /// Null when the error stream is redirected (an agent, a script, MCP): they get exactly what they got before.
    /// </summary>
    private sealed class ConsoleProgress : IProgress<DevStorage.Core.Models.ScanProgress>, IDisposable
    {
        private readonly string _label;
        private long _lastTicks;
        private bool _wrote;
        private ConsoleProgress(string label) => _label = label;

        public static ConsoleProgress? For(string label) => Console.IsErrorRedirected ? null : new ConsoleProgress(label);

        public void Report(DevStorage.Core.Models.ScanProgress p)
        {
            var now = Environment.TickCount64;
            if (now - Interlocked.Read(ref _lastTicks) < 250) return;   // a few updates a second, not one per folder
            Interlocked.Exchange(ref _lastTicks, now);
            lock (this)
            {
                Console.Error.Write("\r  " + _label + " " + (p.Total > 0 ? $"{p.Completed:N0}/{p.Total:N0}" : $"{p.Completed:N0}") + "      ");
                _wrote = true;
            }
        }

        public void Dispose()
        {
            lock (this) if (_wrote) Console.Error.Write("\r" + new string(' ', Math.Min(100, _label.Length + 30)) + "\r");
        }
    }

    private static int Fail(string message, int exitCode)
    {
        Console.Error.WriteLine($"sparewise: {message}");
        return exitCode;
    }
}
