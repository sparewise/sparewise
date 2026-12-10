using DevStorage.Core.Cleanup;
using DevStorage.Core.Diagnostics;
using DevStorage.Core.Engine;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

/// <summary>
/// Every applied change is also written to the Windows Application log under source Sparewise:
/// which event id, what the text says (who, what, how much, how to undo) and what it never says.
/// The sink is captured here, so nothing is written to the real log; the registration check runs
/// against the real registry read-only and is allowed to say "needs administrator".
/// </summary>
[Collection("EventLogSink")]
public sealed class EventLogAuditTests
{
    private sealed class FakeRecycler : IRecycler
    {
        public bool TryRecycle(string path) { Directory.Delete(path, true); return true; }
    }

    private static readonly CleanupVerdict Allowed = new() { Eligibility = CleanupEligibility.Eligible, Reason = "ok" };

    private static Plan OnePlan(string path, long bytes, ActionKind action) => new()
    {
        Id = "plan0001abcd", CreatedUtc = DateTime.UtcNow, ExpiresUtc = DateTime.UtcNow.AddHours(1), TargetBytes = bytes,
        Steps = [new PlanStep { ItemId = "npm", Name = "npm cache", Path = path, Bytes = bytes, Action = action, Reason = "rebuilds" }]
    };

    private static List<(int Id, bool Warning, string Text)> Capture(Action act)
    {
        var seen = new List<(int, bool, string)>();
        var before = EventLogAudit.Sink;
        EventLogAudit.Sink = (id, warning, text) => { lock (seen) seen.Add((id, warning, text)); };
        try { act(); }
        finally { EventLogAudit.Sink = before; }
        return seen;
    }

    [Fact]
    public void A_plan_applied_by_a_person_and_its_undo_are_two_events_with_run_id_steps_and_undo_command()
    {
        using var s = new SandboxDirectory();
        var cache = s.CreateDirectory("npm"); s.CreateFile("npm/data.bin", 1000);
        var executor = new Executor(new UndoWindow(Path.Combine(s.Root, "undo"), new FakeRecycler()), (_, _) => Allowed, Path.Combine(s.Root, "audit.jsonl"), new FakeRecycler());
        var plan = OnePlan(cache, 1000, ActionKind.Hold);
        ApplyOutcome? outcome = null;

        var events = Capture(() =>
        {
            outcome = executor.Apply(plan, Policy.Default, confirmedByPerson: true);
            executor.Undo(outcome.RunId!);
        });

        Assert.True(outcome!.Applied);
        var applied = Assert.Single(events, e => e.Id == EventLogAudit.PlanAppliedByPerson);
        Assert.False(applied.Warning);
        Assert.Contains("confirmed by a person", applied.Text);
        Assert.Contains(outcome.RunId!, applied.Text);
        Assert.Contains("plan0001abcd", applied.Text);
        Assert.Contains("Done Hold " + cache, applied.Text);
        Assert.Contains("sparewise undo " + outcome.RunId, applied.Text);
        Assert.DoesNotContain("data.bin", applied.Text);   // paths of what moved, never file listings or contents

        var undone = Assert.Single(events, e => e.Id == EventLogAudit.RunUndone);
        Assert.Contains("1 set-aside item(s) restored", undone.Text);
        Assert.True(Directory.Exists(cache));
    }

    [Fact]
    public void A_plan_applied_under_policy_without_a_person_uses_the_unattended_id()
    {
        using var s = new SandboxDirectory();
        var cache = s.CreateDirectory("npm"); s.CreateFile("npm/data.bin", 1000);
        var executor = new Executor(new UndoWindow(Path.Combine(s.Root, "undo"), new FakeRecycler()), (_, _) => Allowed, Path.Combine(s.Root, "audit.jsonl"), new FakeRecycler());
        var policy = new Policy { AllowUnattendedReversible = true, MaxUnattendedBytes = 10_000 };

        var events = Capture(() => Assert.True(executor.Apply(OnePlan(cache, 1000, ActionKind.Hold), policy, confirmedByPerson: false).Applied));

        var e = Assert.Single(events, e => e.Id == EventLogAudit.PlanAppliedUnattended);
        Assert.Contains("without a person", e.Text);
        Assert.Contains("as the policy allows", e.Text);
    }

    [Fact]
    public void A_refused_plan_writes_no_event()
    {
        using var s = new SandboxDirectory();
        var cache = s.CreateDirectory("npm"); s.CreateFile("npm/data.bin", 1000);
        var executor = new Executor(new UndoWindow(Path.Combine(s.Root, "undo"), new FakeRecycler()), (_, _) => Allowed, Path.Combine(s.Root, "audit.jsonl"), new FakeRecycler());

        var events = Capture(() => Assert.False(executor.Apply(OnePlan(cache, 1000, ActionKind.Hold), Policy.Default, confirmedByPerson: false).Applied));

        Assert.Empty(events);
    }

    [Fact]
    public void System_actions_name_the_agent_and_its_reason_and_an_undo_has_its_own_id()
    {
        var step = new SystemActionStep(SystemActionKind.StartupOff, "Discord", 0, "Discord no longer starts with Windows");
        var run = new SystemActionRun("run1234", "planabcd", new DateTime(2026, 10, 12, 9, 30, 0, DateTimeKind.Utc), "Claude Code", "Startup is slow", [new(step, StepStatus.Done, "")]);

        var text = EventLogAudit.FormatSystemActions(run, confirmedByPerson: false, isUndo: false);
        Assert.Contains("by Claude Code (an AI agent, under the policy)", text);
        Assert.Contains("Reason: Startup is slow.", text);
        Assert.Contains("Done startup-off Discord", text);
        Assert.Contains("sparewise actions undo run1234", text);
        Assert.Contains("2026-10-12 09:30:00Z", text);

        var undo = EventLogAudit.FormatSystemActions(run with { Reason = SystemActions.UndoReasonPrefix + "run1234" }, confirmedByPerson: true, isUndo: true);
        Assert.StartsWith("Sparewise put back system actions.", undo);
        Assert.DoesNotContain("actions undo", undo);

        var events = Capture(() => EventLogAudit.SystemActionsRun(run, confirmedByPerson: true, isUndo: true));
        Assert.Equal(EventLogAudit.SystemActionsUndone, Assert.Single(events).Id);
    }

    [Fact]
    public void A_broken_managed_policy_is_a_warning_and_a_failing_sink_never_throws()
    {
        var events = Capture(() => EventLogAudit.PolicyProblem("MaxUnattendedGB must be a number from 1 to 1000000."));
        var e = Assert.Single(events);
        Assert.Equal(EventLogAudit.ManagedPolicyProblem, e.Id);
        Assert.True(e.Warning);
        Assert.Contains("nothing runs without a person", e.Text);

        var before = EventLogAudit.Sink;
        EventLogAudit.Sink = (_, _, _) => throw new InvalidOperationException("log unavailable");
        try { EventLogAudit.PolicyProblem("x"); }
        finally { EventLogAudit.Sink = before; }
    }

    [Fact]
    public void Registering_the_source_either_succeeds_or_says_it_needs_an_administrator()
    {
        if (!OperatingSystem.IsWindows()) return;
        var registered = EventLogAudit.TryRegisterSource();
        if (registered) Assert.Null(EventLogAudit.RegistrationProblem);
        else Assert.Contains("administrator", EventLogAudit.RegistrationProblem);
    }

    [Fact]
    public void A_long_plan_is_cut_after_fifty_steps_and_points_at_the_file()
    {
        var steps = Enumerable.Range(0, 60).Select(i => new PlanStep { ItemId = "c" + i, Name = "c" + i, Path = @"C:\c\" + i, Bytes = 10, Action = ActionKind.Hold, Reason = "r" }).ToList();
        var plan = new Plan { Id = "p", CreatedUtc = DateTime.UtcNow, ExpiresUtc = DateTime.UtcNow, TargetBytes = 600, Steps = steps };
        var outcomes = steps.Select(st => new StepOutcome(st, StepStatus.Done, null, null)).ToList();

        var text = EventLogAudit.FormatPlanApplied(plan, "run", outcomes, true, DateTime.UtcNow);

        Assert.Contains("60 done", text);
        Assert.Contains("and 10 more (see audit.jsonl)", text);
        Assert.DoesNotContain(@"C:\c\59", text);
    }
}

[CollectionDefinition("EventLogSink", DisableParallelization = true)]
public sealed class EventLogSinkCollection { }
