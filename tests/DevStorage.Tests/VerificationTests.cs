using DevStorage.Core.Engine;
using Xunit;

namespace DevStorage.Tests;

public sealed class VerificationTests
{
    private static PlanStep Step(ActionKind action, long bytes, long freesNow = 0) => new()
    {
        ItemId = "x", Name = "x", Path = @"C:\x", Bytes = bytes, Action = action, Reason = "test", FreesNowBytes = freesNow
    };

    private static ApplyOutcome Outcome(long? before, long? after, long? goal, params StepOutcome[] steps) => new()
    {
        Applied = true, RunId = "r", Refusal = null, Steps = steps, FreeBytesBefore = before, FreeBytesAfter = after, GoalBytes = goal
    };

    private const long GB = 1L << 30;

    [Fact]
    public void Recycled_space_is_reported_as_pending_never_as_freed()
    {
        var o = Outcome(10 * GB, 10 * GB, null, new StepOutcome(Step(ActionKind.Recycle, 3 * GB), StepStatus.Done, null, null));

        Assert.Equal(0, o.FreedNowBytes);
        Assert.Equal(3 * GB, o.PendingBytes);
        Assert.Contains("in the Recycle Bin; it still uses the drive until the bin is emptied", Verification.Describe(o));
    }

    [Fact]
    public void Compression_that_saves_less_than_estimated_says_so()
    {
        var o = Outcome(10 * GB, 10 * GB + GB / 2, null, new StepOutcome(Step(ActionKind.Compress, 5 * GB, freesNow: 2 * GB), StepStatus.Done, null, null));

        Assert.Equal(GB / 2, o.FreedNowBytes);
        Assert.Equal(2 * GB, o.ExpectedFreedNowBytes);
        Assert.Contains("Less than expected", Verification.Describe(o));
    }

    [Fact]
    public void A_goal_is_reached_or_the_shortfall_is_given()
    {
        var reached = Outcome(10 * GB, 10 * GB, 20 * GB, new StepOutcome(Step(ActionKind.Recycle, 20 * GB), StepStatus.Done, null, null));
        Assert.Contains("reached once that space is released", Verification.Describe(reached, reached.GoalBytes));

        var shortBy = Outcome(10 * GB, 12 * GB, 20 * GB, new StepOutcome(Step(ActionKind.Compress, 4 * GB, freesNow: 2 * GB), StepStatus.Done, null, null));
        var text = Verification.Describe(shortBy, shortBy.GoalBytes);
        Assert.Contains("not reached", text);
        Assert.Contains("18.0 GB short", text);
    }

    [Fact]
    public void A_small_goal_with_nothing_moved_is_not_reached()
    {
        // Found in the VM: "free 5MB" picked the Edge cache while Edge was open; nothing moved, yet the
        // measuring slack (64 MB) made the summary say "Goal of 5.0 MB reached".
        const long MB = 1L << 20;
        var o = Outcome(10 * GB, 10 * GB, 5 * MB,
            new StepOutcome(Step(ActionKind.Hold, 17 * MB), StepStatus.Failed, "Access to the path is denied.", null));
        var text = Verification.Describe(o, o.GoalBytes);

        Assert.DoesNotContain("Goal of 5.0 MB reached", text);
        Assert.Contains("not reached: 5.0 MB short", text);
        Assert.Contains("close the program using it", text);
    }

    [Fact]
    public void Files_left_in_use_and_failures_are_named()
    {
        var o = Outcome(GB, GB, null,
            new StepOutcome(Step(ActionKind.Recycle, GB), StepStatus.Done, null, null) { MovedBytes = GB / 2, LeftInUse = 3 },
            new StepOutcome(Step(ActionKind.Recycle, GB), StepStatus.Failed, "x", null));

        var text = Verification.Describe(o);
        Assert.Contains("3 item(s) in use were left", text);
        Assert.Contains("1 step(s) failed", text);
        Assert.Equal(GB / 2, o.PendingBytes);

        // When Windows can say which program holds them, an agent is told whom to ask to close.
        var named = Verification.Describe(o, heldOpenBy: ["Microsoft Edge"]);
        Assert.Contains("3 item(s) were left because Microsoft Edge had them open", named);
    }
}
