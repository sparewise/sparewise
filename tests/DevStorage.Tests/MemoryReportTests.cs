using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class MemoryReportTests
{
    private const long G = 1L << 30;

    [Theory]
    [InlineData(16, 8, 10, 20, MemoryPressure.Plenty)]
    [InlineData(16, 2, 10, 20, MemoryPressure.Tight)]     // 12.5% free
    [InlineData(16, 1, 10, 20, MemoryPressure.Short)]     // 6% free
    [InlineData(16, 8, 17, 20, MemoryPressure.Tight)]     // commit 85%
    [InlineData(16, 8, 19, 20, MemoryPressure.Short)]     // commit 95%
    public void Pressure_follows_free_memory_and_the_commit_charge(long total, long free, long committed, long limit, MemoryPressure expected) =>
        Assert.Equal(expected, MemoryReport.Assess(new MemoryState(total * G, free * G, committed * G, limit * G)));

    [Fact]
    public void Unknown_memory_is_never_called_short() =>
        Assert.Equal(MemoryPressure.Plenty, MemoryReport.Assess(new MemoryState(0, 0, 0, 0)));

    [Fact]
    public void Processes_are_grouped_per_program_largest_first_with_startup_marked()
    {
        var users = MemoryReport.Group(
            [("msedge", 100), ("MSEDGE", 200), ("Discord", 250), ("Idle", 999), ("notepad", 10)],
            new HashSet<string>(["discord"], StringComparer.OrdinalIgnoreCase), top: 2);

        Assert.Equal(2, users.Count);
        Assert.Equal(new MemoryUser("msedge", 300, 2, false), users[0]);
        Assert.Equal(new MemoryUser("Discord", 250, 1, true), users[1]);
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\Discord\\Update.exe\" --processStart Discord.exe", "Update")]
    [InlineData("C:\\Program Files\\Zoom\\bin\\Zoom.exe --autostart", "Zoom")]
    [InlineData("C:\\Tools\\tray.exe", "tray")]
    public void Startup_commands_name_their_program(string command, string expected) =>
        Assert.Equal(expected, MemoryReport.ProgramName(command));

    [Theory]
    [InlineData("claude", "Claude")]
    [InlineData("Codex", "Codex")]
    [InlineData("codex-windows-sandbox-service", "Codex")]
    [InlineData("Cursor", "Cursor")]
    [InlineData("ollama_llama_server", "Ollama")]
    [InlineData("LM Studio", "LM Studio")]
    [InlineData("msedge", null)]
    [InlineData("javaw", null)]
    [InlineData("janitor", null)]           // "jan" only as a whole word
    [InlineData("lmsvc", null)]
    public void AI_agents_are_recognised_by_their_process_names(string process, string? agent) =>
        Assert.Equal(agent, MemoryReport.AgentOf(process));

    [Fact]
    public void An_agents_helper_processes_count_as_the_agent()
    {
        var users = MemoryReport.Group([("codex", 300), ("codex-windows-sandbox-service", 30), ("msedge", 100)], new HashSet<string>());
        var codex = users.Single(u => u.Name == "Codex");
        Assert.Equal(330, codex.Bytes);
        Assert.Equal(2, codex.Processes);
        Assert.True(codex.AiAgent);
        Assert.False(users.Single(u => u.Name == "msedge").AiAgent);
    }

    [Fact]
    public void A_memory_warning_comes_once_until_memory_has_recovered()
    {
        var gate = new MemoryAlertGate();
        var t = new DateTime(2026, 10, 7, 9, 0, 0, DateTimeKind.Utc);
        Assert.True(gate.ShouldWarn(MemoryPressure.Short, t));
        Assert.False(gate.ShouldWarn(MemoryPressure.Short, t.AddMinutes(1)));     // still short: no repeat
        Assert.False(gate.ShouldWarn(MemoryPressure.Tight, t.AddMinutes(2)));     // tight is not a recovery
        Assert.False(gate.ShouldWarn(MemoryPressure.Short, t.AddHours(3)));       // never recovered
        Assert.False(gate.ShouldWarn(MemoryPressure.Plenty, t.AddHours(3)));      // recovered: armed again
        Assert.True(gate.ShouldWarn(MemoryPressure.Short, t.AddHours(4)));
        Assert.False(gate.ShouldWarn(MemoryPressure.Plenty, t.AddHours(4).AddMinutes(1)));
        Assert.False(gate.ShouldWarn(MemoryPressure.Short, t.AddHours(4).AddMinutes(30)));  // within the hour
    }
}
