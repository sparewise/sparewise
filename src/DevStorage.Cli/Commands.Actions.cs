using System.Text.Json;
using DevStorage.Core.Engine;



/// <summary>
/// System actions from the command line and, through it, from MCP: what starts at sign-in,
/// Windows junk, npm tools and WSL disks. Plan, then apply under the policy, then undo.
///   actions list                    what could be done now
///   actions plan startup-off:NAME npm-uninstall:NAME clean-junk wsl-sparse:NAME cache-unused:CACHE
///   actions apply ID [--by NAME] [--reason TEXT]
///   actions undo RUN-ID
///   actions runs                    what was done, by whom and why
/// </summary>
internal static partial class Commands
{
    internal static ISystemActionHost ActionHost { get; set; } = new SystemActionHost();
    internal static SystemActionStore ActionStore { get; set; } = new(SystemActionStore.DefaultFolder);

    private static async Task<int> ActionsAsync(string[] args, bool json)
    {
        var rest = args.Skip(2).Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        var sub = args.Length > 1 ? args[1] : "list";
        switch (sub)
        {
            case "list":
                return ListActions(json);

            case "plan":
            {
                var requests = rest.SelectMany(r => r.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)).ToList();
                var (plan, problems) = SystemActions.Plan(requests, ActionHost, reinstallable: ActionStore.Reinstallable());
                if (plan is null)
                {
                    if (json)
                    {
                        Json(w => { w.WriteStartObject(); w.WriteString("schema", "devstorage.actions-plan/1"); WriteProblems(w, problems); w.WriteEndObject(); });
                        return 3;
                    }
                    foreach (var p in problems) Console.Error.WriteLine("sparewise: " + p);
                    return 3;
                }
                ActionStore.SavePlan(plan);
                var policy = PlanStore.LoadPolicy(PlanStore.DefaultPolicyPath);
                if (json) return Json(w => WritePlan(w, plan, policy));
                Console.WriteLine(CliText.F("Plan {0} (expires in {1} minutes):", plan.Id, SystemActions.PlanLifetime.TotalMinutes.ToString("0")));
                foreach (var s in plan.Steps) Console.WriteLine($"  {SystemActions.Code(s.Kind),-14} {s.Effect}");
                Console.WriteLine("\n  " + CliText.F("To apply:  sparewise actions apply {0}", plan.Id));
                return 0;
            }

            case "apply":
            {
                if (rest.Count == 0) return Fail("actions apply needs a plan id", 2);
                var plan = ActionStore.LoadPlan(rest[0]);
                if (plan is null) return Fail($"No action plan with id {rest[0]}", 2);
                var policy = PlanStore.LoadPolicy(PlanStore.DefaultPolicyPath);

                var confirmed = false;
                if (!Console.IsInputRedirected && !json)
                {
                    Console.WriteLine(CliText.T("This will:"));
                    foreach (var s in plan.Steps) Console.WriteLine("  " + s.Effect);
                    Console.Write("\n" + CliText.F("Type {0} to confirm, anything else to cancel: ", plan.ConfirmationCode));
                    confirmed = string.Equals(Console.ReadLine()?.Trim(), plan.ConfirmationCode, StringComparison.OrdinalIgnoreCase);
                    if (!confirmed) { Console.WriteLine(CliText.T("Cancelled. Nothing changed.")); return 1; }
                }

                var by = ValueAfter(args, "--by") is { Length: > 0 } b ? b : confirmed ? "a person at the console" : "an agent";
                var reason = ValueAfter(args, "--reason") ?? "";
                var result = await SystemActions.ApplyAsync(plan, policy, confirmed, ActionHost, ActionStore, by, reason);
                if (result.Applied) ForgetMeasuredStatus();   // junk and npm totals changed: status measures again
                return Report(result, json);
            }

            case "undo":
            {
                if (rest.Count == 0) return Fail("actions undo needs a run id", 2);
                var run = ActionStore.LoadRun(rest[0]);
                if (run is null) return Fail($"No action run with id {rest[0]}", 2);
                var result = await SystemActions.UndoAsync(run, ActionHost, ActionStore, ValueAfter(args, "--by") ?? "undo");
                if (result.Applied) ForgetMeasuredStatus();
                return Report(result, json);
            }

            case "runs":
            {
                var runs = ActionStore.Runs();
                if (json) return Json(w =>
                {
                    w.WriteStartObject();
                    w.WriteString("schema", "devstorage.actions-runs/1");
                    w.WriteStartArray("runs");
                    foreach (var r in runs) WriteRun(w, r);
                    w.WriteEndArray();
                    w.WriteEndObject();
                });
                foreach (var r in runs)
                {
                    Console.WriteLine($"{r.Utc.ToLocalTime():g}  by {r.By}{(r.Reason.Length > 0 ? " — " + r.Reason : "")}  (run {r.RunId})");
                    foreach (var s in r.Steps) Console.WriteLine($"  {s.Status,-8} {SystemActions.Code(s.Step.Kind)} {s.Step.Target}: {s.Detail}");
                }
                if (runs.Count == 0) Console.WriteLine(CliText.T("No system actions have been applied."));
                return 0;
            }

            default:
                return Fail("actions takes list, plan, apply, undo or runs", 2);
        }
    }

    private static int ListActions(bool json)
    {
        var available = SystemActions.Available(ActionHost);
        var policy = PlanStore.LoadPolicy(PlanStore.DefaultPolicyPath);
        if (json) return Json(w =>
        {
            w.WriteStartObject();
            w.WriteString("schema", "devstorage.actions/1");
            w.WriteStartArray("actions");
            foreach (var s in available) WriteStep(w, s, policy);
            w.WriteEndArray();
            w.WriteEndObject();
        });
        foreach (var s in available) Console.WriteLine($"  {SystemActions.Code(s.Kind)}:{s.Target}  {(s.Bytes > 0 ? Size(s.Bytes) + "  " : "")}{s.Effect}");
        if (available.Count == 0) Console.WriteLine(CliText.T("Nothing to do."));
        return 0;
    }

    private static int Report(SystemActionResult result, bool json)
    {
        if (json)
        {
            Json(w =>
            {
                w.WriteStartObject();
                w.WriteString("schema", "devstorage.actions-apply/1");
                w.WriteBoolean("applied", result.Applied);
                if (result.Refusal is not null) w.WriteString("refusal", result.Refusal);
                if (result.Run is not null) WriteRun(w, result.Run, nested: "run");
                w.WriteEndObject();
            });
        }
        else if (!result.Applied)
        {
            Console.Error.WriteLine("sparewise: " + CliText.F("not applied. {0}", result.Refusal));
        }
        else
        {
            foreach (var s in result.Run!.Steps) Console.WriteLine($"  {s.Status,-8} {s.Step.Effect}  ({s.Detail})");
            if (result.Run.UndoSteps.Count > 0) Console.WriteLine("\n  " + CliText.F("To put it back:  sparewise actions undo {0}", result.Run.RunId));
        }
        return result.Applied && result.Run!.Steps.All(s => s.Status != StepStatus.Failed) ? 0 : 3;
    }

    private static void WritePlan(Utf8JsonWriter w, SystemActionPlan plan, Policy policy)
    {
        w.WriteStartObject();
        w.WriteString("schema", "devstorage.actions-plan/1");
        w.WriteString("planId", plan.Id);
        w.WriteString("expiresUtc", plan.ExpiresUtc);
        w.WriteBoolean("unattendedAllowed", plan.Steps.All(s => policy.UnattendedActions.Contains(s.Kind)));
        w.WriteString("personCommand", "sparewise actions apply " + plan.Id);
        w.WriteStartArray("steps");
        foreach (var s in plan.Steps) WriteStep(w, s, policy);
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static void WriteStep(Utf8JsonWriter w, SystemActionStep s, Policy policy)
    {
        w.WriteStartObject();
        w.WriteString("action", SystemActions.Code(s.Kind));
        w.WriteString("target", s.Target);
        w.WriteString("request", SystemActions.Code(s.Kind) + (s.Kind == SystemActionKind.CleanJunk ? "" : ":" + s.Target));
        w.WriteNumber("bytes", s.Bytes);
        w.WriteString("effect", s.Effect);
        w.WriteBoolean("undoable", SystemActions.Inverse(s) is not null);
        w.WriteBoolean("unattendedAllowed", policy.UnattendedActions.Contains(s.Kind));
        w.WriteEndObject();
    }

    private static void WriteRun(Utf8JsonWriter w, SystemActionRun r, string? nested = null)
    {
        if (nested is null) w.WriteStartObject(); else w.WriteStartObject(nested);
        w.WriteString("runId", r.RunId);
        w.WriteString("planId", r.PlanId);
        w.WriteString("utc", r.Utc);
        w.WriteString("by", r.By);
        w.WriteString("reason", r.Reason);
        w.WriteBoolean("canUndo", r.UndoSteps.Count > 0);
        w.WriteStartArray("steps");
        foreach (var s in r.Steps)
        {
            w.WriteStartObject();
            w.WriteString("action", SystemActions.Code(s.Step.Kind));
            w.WriteString("target", s.Step.Target);
            w.WriteString("status", s.Status.ToString());
            w.WriteString("detail", s.Detail);
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static void WriteProblems(Utf8JsonWriter w, IReadOnlyList<string> problems)
    {
        w.WriteStartArray("problems");
        foreach (var p in problems) w.WriteStringValue(p);
        w.WriteEndArray();
    }
}
