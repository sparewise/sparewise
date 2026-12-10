using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class AgentSessionsTests
{
    private static readonly ProcessEntry[] Tree =
    [
        new(1, 0, "explorer", 100),
        new(10, 1, "claude", 500),
        new(11, 10, "claude", 200),        // its own helper
        new(12, 10, "node", 300),          // a dev server it started
        new(13, 12, "esbuild", 50),        // started by the dev server
        new(20, 1, "Codex", 400),
        new(21, 20, "codex-windows-sandbox-service", 30),
        new(22, 20, "python", 250),
        new(30, 1, "msedge", 900),
        new(40, 999, "node", 600),         // its parent exited
        new(41, 999, "notepad", 10),       // not a developer runtime
    ];

    [Fact]
    public void An_agent_counts_everything_it_started()
    {
        var s = AgentSessions.Sessions(Tree);
        var claude = s.Single(x => x.Agent == "Claude");
        Assert.Equal(500 + 200 + 300 + 50, claude.Bytes);
        Assert.Equal(4, claude.Processes);
        Assert.Equal(["node", "esbuild"], claude.Started.Order().Reverse());
        var codex = s.Single(x => x.Agent == "Codex");
        Assert.Equal(400 + 30 + 250, codex.Bytes);
        Assert.Equal(["python"], codex.Started);
        Assert.Equal("Claude", s[0].Agent);   // largest first
    }

    [Fact]
    public void Developer_processes_whose_parent_is_gone_are_named()
    {
        var o = Assert.Single(AgentSessions.Orphans(Tree));
        Assert.Equal(40, o.Id);
        Assert.Equal(600, o.Bytes);
    }

    [Fact]
    public void A_reused_parent_id_counts_as_gone()
    {
        ProcessEntry[] t = [new(5, 1, "explorer", 1), new(50, 5, "node", 100)];
        Assert.Empty(AgentSessions.Orphans(t));
        Assert.Single(AgentSessions.Orphans(t, (parent, child) => parent == 5));   // pid 5 started after the node process
    }

    [Fact]
    public void A_started_program_listening_on_a_port_is_named_with_it()
    {
        var s = AgentSessions.Sessions(Tree, new Dictionary<int, IReadOnlyList<int>> { [12] = [3000, 3001] });
        Assert.Contains("node :3000,3001", s.Single(x => x.Agent == "Claude").Started);
    }

    [Fact]
    public void Build_servers_that_stay_on_purpose_are_not_called_forgotten()
    {
        ProcessEntry[] t = [new(70, 999, "dotnet", 150), new(71, 999, "java", 400), new(72, 999, "node", 90)];
        Assert.Equal([72], AgentSessions.Orphans(t).Select(o => o.Id));
    }

    [Fact]
    public void A_left_over_process_is_ended_only_if_it_still_is_one()
    {
        var killed = new List<int>();
        var chosen = new DevStorage.Core.Analysis.LeftRunning(500, "node", 100);

        // Still running with its parent gone: ended.
        IReadOnlyList<DevStorage.Core.Analysis.ProcessEntry> orphaned = [new(500, 400, "node", 100)];
        Assert.Null(DevStorage.Core.Analysis.AgentSessions.EndLeftOver(chosen, () => orphaned, killed.Add));
        Assert.Equal([500], killed);

        // Its parent is back (or the id now belongs to something else): left running.
        killed.Clear();
        IReadOnlyList<DevStorage.Core.Analysis.ProcessEntry> parented = [new(500, 400, "node", 100), new(400, 1, "Code", 10)];
        Assert.NotNull(DevStorage.Core.Analysis.AgentSessions.EndLeftOver(chosen, () => parented, killed.Add));
        IReadOnlyList<DevStorage.Core.Analysis.ProcessEntry> renamed = [new(500, 400, "notepad", 100)];
        Assert.NotNull(DevStorage.Core.Analysis.AgentSessions.EndLeftOver(chosen, () => renamed, killed.Add));
        Assert.Empty(killed);
    }
}
