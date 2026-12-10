using DevStorage.Core.Engine;

namespace DevStorage.Tests;

/// <summary>"Pause agents" turns every unattended permission off for its time, and leaves the person's settings alone.</summary>
public sealed class AgentPauseTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("agent-pause-").FullName;
    private string PolicyPath => Path.Combine(_dir, "policy.json");
    private static readonly DateTime Now = new(2026, 10, 12, 12, 0, 0, DateTimeKind.Utc);

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static Policy Generous => new()
    {
        AllowUnattendedReversible = true,
        MaxUnattendedBytes = 20 * PolicySettings.Gigabyte,
        AutopilotFloorBytes = 50 * PolicySettings.Gigabyte,
        UnattendedActions = new HashSet<SystemActionKind> { SystemActionKind.StartupOff }
    };

    [Fact]
    public void Not_paused_changes_nothing()
    {
        Assert.Null(AgentPause.Until(PolicyPath, Now));
        Assert.Equal(Generous.AllowUnattendedReversible, AgentPause.ApplyTo(Generous, PolicyPath, Now).AllowUnattendedReversible);
    }

    [Fact]
    public void While_paused_nothing_runs_unattended_and_it_ends_by_itself()
    {
        AgentPause.Pause(PolicyPath, Now.AddDays(1));

        var p = AgentPause.ApplyTo(Generous, PolicyPath, Now);
        Assert.False(p.AllowUnattendedReversible);
        Assert.Equal(0, p.AutopilotFloorBytes);
        Assert.Empty(p.UnattendedActions);
        Assert.False(File.Exists(PolicyPath));   // the person's settings file is never written

        Assert.True(AgentPause.ApplyTo(Generous, PolicyPath, Now.AddDays(2)).AllowUnattendedReversible);
    }

    [Fact]
    public void Resume_ends_the_pause()
    {
        AgentPause.Pause(PolicyPath, Now.AddDays(1));
        AgentPause.Resume(PolicyPath);
        Assert.Null(AgentPause.Until(PolicyPath, Now));
    }

    [Fact]
    public void An_unreadable_pause_file_still_pauses()
    {
        File.WriteAllText(AgentPause.PathFor(PolicyPath), "not a date");
        Assert.NotNull(AgentPause.Until(PolicyPath, DateTime.UtcNow));
    }
}
