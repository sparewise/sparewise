using DevStorage.Core.Analysis;
using DevStorage.Core.History;
using DevStorage.Core.Locations;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

/// <summary>The AI tools view: each tool's folders, whether it runs, and how much it grew, from recorded scans only.</summary>
public sealed class AiToolActivityTests
{
    private static Snapshot At(DateTime utc, params (string Id, long Bytes)[] entries) => new()
    {
        TakenAtUtc = utc,
        Entries = entries.Select(e => new SnapshotEntry { LocationId = e.Id, DisplayName = e.Id, Category = ArtifactCategory.IdeCache, SizeBytes = e.Bytes }).ToList()
    };

    [Fact]
    public void Every_known_ai_tool_location_belongs_to_a_tool()
    {
        string[] aiPrefixes = ["claude-", "codex-", "cursor-", "windsurf-", "antigravity-", "copilot-", "cline-", "roo-code-", "continue-", "ollama-", "lmstudio-", "huggingface-", "comfyui-", "jan-", "gpt4all-", "kiro-", "trae-"];
        foreach (var location in KnownLocations.All.Where(l => aiPrefixes.Any(p => l.Id.StartsWith(p, StringComparison.Ordinal))))
            Assert.NotNull(AiToolActivity.ToolOf(location.Id));
        Assert.Null(AiToolActivity.ToolOf("npm-cache"));
    }

    [Fact]
    public void Each_tool_sums_its_folders_and_its_growth_since_the_earlier_scan()
    {
        var now = DateTime.UtcNow;
        var before = At(now.AddDays(-7), ("claude-code-history", 1000), ("claude-desktop-cache", 500), ("npm-cache", 9000));
        var latest = At(now, ("claude-code-history", 4000), ("claude-desktop-cache", 500), ("ollama-models", 70000), ("npm-cache", 9000));

        var tools = AiToolActivity.Report(latest, before, ["explorer", "claude"]);

        Assert.Equal(["ollama", "claude"], tools.Select(t => t.Tool.Key));   // largest first; npm is not an AI tool
        var claude = tools.Single(t => t.Tool.Key == "claude");
        Assert.Equal(4500, claude.Bytes);
        Assert.Equal(3000, claude.GrowthBytes);
        Assert.Equal(7, claude.GrowthDays!.Value, 1);
        Assert.True(claude.Running);
        Assert.False(tools.Single(t => t.Tool.Key == "ollama").Running);
        Assert.Equal(70000, tools.Single(t => t.Tool.Key == "ollama").GrowthBytes);   // new since the earlier scan
    }

    [Fact]
    public void Without_an_earlier_scan_there_is_no_growth_figure()
    {
        var tools = AiToolActivity.Report(At(DateTime.UtcNow, ("codex-sessions", 200)), null, []);
        Assert.Null(Assert.Single(tools).GrowthBytes);
    }

    [Fact]
    public void An_editor_extension_is_only_ever_inside_VS_Code_never_running_on_its_own()
    {
        var latest = At(DateTime.UtcNow, ("copilot-chat-storage", 100), ("huggingface-hub", 100));
        var copilot = AiToolActivity.Report(latest, null, ["Code"]).Single(t => t.Tool.Key == "copilot");
        Assert.False(copilot.Running);
        Assert.True(copilot.HostRunning);
        Assert.False(AiToolActivity.Report(latest, null, ["Code", "python"]).Single(t => t.Tool.Key == "huggingface").Running);
    }

    [Fact]
    public void A_tool_with_nothing_on_disk_shows_only_while_it_runs()
    {
        Assert.Empty(AiToolActivity.Report(At(DateTime.UtcNow), null, []));
        Assert.Equal("codex", Assert.Single(AiToolActivity.Report(At(DateTime.UtcNow), null, ["codex"])).Tool.Key);
    }
}
