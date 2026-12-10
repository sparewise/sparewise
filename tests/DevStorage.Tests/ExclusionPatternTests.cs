using DevStorage.Core.Engine;

namespace DevStorage.Tests;

public sealed class ExclusionPatternTests
{
    [Theory]
    [InlineData(@"C:\work", @"C:\work\app\node_modules", true)]
    [InlineData(@"C:\work", @"C:\workshop", false)]
    [InlineData(@"C:\work\*\cache", @"C:\work\app\cache", true)]
    [InlineData(@"C:\work\*\cache", @"C:\work\app\cache\x\y", true)]
    [InlineData(@"C:\work\*\cache", @"C:\work\a\b\cache", false)]
    [InlineData(@"**\keep-*", @"D:\anything\deep\keep-models", true)]
    [InlineData(@"**\keep-*", @"D:\keep-this\inner", true)]
    [InlineData(@"**\keep-*", @"D:\anything\kept", false)]
    [InlineData(@"C:\Users\*\.cache\huggingface", @"C:\Users\ana\.cache\huggingface\hub", true)]
    [InlineData(@"C:\v?\x", @"C:\v1\x", true)]
    public void Patterns_protect_what_they_match_and_everything_inside(string excluded, string path, bool protectedPath) =>
        Assert.Equal(protectedPath, Planner.ExclusionMatches(excluded, path));

    [Theory]
    [InlineData(@"C:\Users\ana\AppData\Local\pip\cache", @"C:\Users\ana\AppData\Local\pip\cache\wheels\mine", true)]   // holds it
    [InlineData(@"C:\Users\ana\AppData\Local\pip", @"C:\Users\ana\AppData\Local\pip\cache\wheels\mine", true)]
    [InlineData(@"C:\Users\ana\AppData\Local\npm-cache", @"C:\Users\ana\AppData\Local\pip\cache\wheels\mine", false)]
    [InlineData(@"C:\Users\ana\AppData\Local\pip\cache\wheels\mine", @"C:\Users\ana\AppData\Local\pip\cache\wheels\mine", false)]   // the same folder: ExclusionMatches says so
    [InlineData(@"C:\work", @"C:\work\*\cache", true)]   // a pattern's fixed start is inside
    [InlineData(@"C:\work\app", @"C:\work\*\cache", true)]   // C:\work\app\cache matches
    [InlineData(@"C:\other\app", @"C:\work\*\cache", false)]
    [InlineData(@"C:\work\app\cache", @"C:\work\*\cache", false)]   // matched itself: ExclusionMatches' case
    [InlineData(@"C:\work", @"C:\work\**\keep", true)]
    [InlineData(@"D:\anything", @"**\keep-*", false)]   // no fixed start: only what it matches
    public void A_folder_holding_a_never_touch_folder_is_not_touched_either(string path, string excluded, bool holds) =>
        Assert.Equal(holds, Planner.HoldsExcluded(path, excluded));

    [Fact]
    public void The_engine_skips_a_step_that_would_carry_a_never_touch_folder_along()
    {
        using var s = new SandboxDirectory();
        var cache = s.CreateDirectory("pip-cache");
        var mine = s.CreateDirectory(Path.Combine("pip-cache", "mine")); s.CreateFile(Path.Combine("pip-cache", "mine", "keep.bin"), 1000);
        var executor = new Executor(new DevStorage.Core.Cleanup.UndoWindow(Path.Combine(s.Root, "undo")),
            (_, _) => new DevStorage.Core.Cleanup.CleanupVerdict { Eligibility = DevStorage.Core.Cleanup.CleanupEligibility.Eligible, Reason = "ok" },
            Path.Combine(s.Root, "audit.jsonl"));
        var plan = new Plan
        {
            Id = Guid.NewGuid().ToString("N"), CreatedUtc = DateTime.UtcNow, ExpiresUtc = DateTime.UtcNow.AddHours(1), TargetBytes = 1000,
            Steps = [new PlanStep { ItemId = "pip-cache", Name = "pip cache", Path = cache, Bytes = 1000, Action = ActionKind.Hold, Reason = "rebuilds" }]
        };

        var outcome = executor.Apply(plan, Policy.Default with { ExcludedPaths = [mine] }, confirmedByPerson: true);

        Assert.Equal(StepStatus.Skipped, Assert.Single(outcome.Steps).Status);
        Assert.True(File.Exists(Path.Combine(mine, "keep.bin")));
    }

    [Fact]
    public void A_policy_that_fails_closed_still_keeps_the_persons_never_touch_folders()
    {
        using var s = new SandboxDirectory();
        var path = Path.Combine(s.Root, "policy.json");
        File.WriteAllText(path, """{ "excludedPaths": ["C:\\work\\thesis\\.cache"], "unattendedActions": ["some-future-action"] }""");

        var (fileBroken, problem) = PolicyFile.Inspect(path, ManagedPolicy.None);
        Assert.NotNull(problem);
        Assert.Contains(@"C:\work\thesis\.cache", fileBroken.ExcludedPaths);
        Assert.Empty(fileBroken.UnattendedActions);

        File.WriteAllText(path, """{ "excludedPaths": ["C:\\work\\thesis\\.cache"], "allowUnattendedReversible": true }""");
        var (managedBroken, _) = PolicyFile.Inspect(path, new ManagedPolicy { Problem = "unreadable value" });
        Assert.Contains(@"C:\work\thesis\.cache", managedBroken.ExcludedPaths);
        Assert.False(managedBroken.AllowUnattendedReversible);
    }

    [Theory]
    [InlineData(@"C:\work", true)]
    [InlineData(@"**\keep-*", true)]
    [InlineData(@"C:\work\*\cache", true)]
    [InlineData(@"work\*", false)]
    [InlineData(@"keep", false)]
    public void Only_rooted_paths_or_patterns_starting_with_double_star_are_accepted(string excluded, bool valid) =>
        Assert.Equal(valid, Planner.IsValidExclusion(excluded));
}
