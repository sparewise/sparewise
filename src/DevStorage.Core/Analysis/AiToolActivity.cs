using DevStorage.Core.History;

namespace DevStorage.Core.Analysis;

/// <summary>An AI tool, the locations that are its own, and how to tell it is running.</summary>
/// <param name="LocationPrefixes">Location ids that belong to it, by the start of the id.</param>
/// <param name="Agent">Its name in <see cref="MemoryReport.AiAgents"/> when it runs as its own program; null when it never does.</param>
/// <param name="HostedBy">The editor it runs inside (VS Code), when it is an extension: shown as running only "inside" that editor.</param>
public sealed record AiTool(string Key, string Name, string[] LocationPrefixes, string? Agent, string? HostedBy = null);

/// <summary>One AI tool now: running or not, what its folders hold, and how that changed over the history window.</summary>
public sealed record AiToolUsage(AiTool Tool, bool Running, bool HostRunning, long Bytes, long? GrowthBytes, double? GrowthDays, IReadOnlyList<string> LocationIds);

/// <summary>
/// "Which AI tools are on this PC, which are running, and what are they keeping?" in one place. Built only from the
/// scan history Sparewise already records and the names of running programs: no new scan, nothing read inside
/// folders, and nothing is ever ended or removed here.
/// </summary>
public static class AiToolActivity
{
    public static readonly IReadOnlyList<AiTool> Tools =
    [
        new("claude", "Claude", ["claude-"], "Claude"),
        new("codex", "Codex", ["codex-"], "Codex"),
        new("cursor", "Cursor", ["cursor-"], "Cursor"),
        new("windsurf", "Windsurf", ["windsurf-"], "Windsurf"),
        new("antigravity", "Antigravity", ["antigravity-"], "Antigravity"),
        new("kiro", "Kiro", ["kiro-"], null),
        new("trae", "Trae", ["trae-"], null),
        new("copilot", "GitHub Copilot", ["copilot-"], null, HostedBy: "VS Code"),
        new("cline", "Cline", ["cline-", "roo-code-"], null, HostedBy: "VS Code"),
        new("continue", "Continue", ["continue-"], null, HostedBy: "VS Code"),
        new("ollama", "Ollama", ["ollama-"], "Ollama"),
        new("lmstudio", "LM Studio", ["lmstudio-"], "LM Studio"),
        new("jan", "Jan", ["jan-"], "Jan"),
        new("gpt4all", "GPT4All", ["gpt4all-"], "GPT4All"),
        new("huggingface", "Hugging Face", ["huggingface-"], null),
        new("comfyui", "ComfyUI", ["comfyui-"], null),
    ];

    /// <summary>The AI tool a location belongs to, or null for any other location.</summary>
    public static AiTool? ToolOf(string locationId) =>
        Tools.FirstOrDefault(t => t.LocationPrefixes.Any(p => locationId.StartsWith(p, StringComparison.OrdinalIgnoreCase)));

    /// <summary>
    /// Every AI tool with something on disk or running now, largest first. Growth is the change between
    /// <paramref name="baseline"/> and <paramref name="latest"/>, null when there is no earlier scan to compare with.
    /// </summary>
    /// <param name="processNames">Names of the programs running now (as Windows reports them, without .exe).</param>
    public static IReadOnlyList<AiToolUsage> Report(Snapshot? latest, Snapshot? baseline, IEnumerable<string> processNames)
    {
        var names = processNames.ToList();
        var agentsRunning = names.Select(MemoryReport.AgentOf).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var vsCodeRunning = names.Any(n => n.Equals("Code", StringComparison.OrdinalIgnoreCase));

        Dictionary<AiTool, List<SnapshotEntry>> ByTool(Snapshot? s) =>
            (s?.Present ?? []).Select(e => (Tool: ToolOf(e.LocationId), Entry: e)).Where(x => x.Tool is not null)
                .GroupBy(x => x.Tool!).ToDictionary(g => g.Key, g => g.Select(x => x.Entry).ToList());

        var now = ByTool(latest);
        var before = baseline is null ? null : ByTool(baseline);
        var days = baseline is not null && latest is not null ? (latest.TakenAtUtc - baseline.TakenAtUtc).TotalDays : (double?)null;

        return Tools
            .Select(t =>
            {
                var entries = now.GetValueOrDefault(t) ?? [];
                var bytes = entries.Sum(e => e.SizeBytes);
                var running = t.Agent is not null && agentsRunning.Contains(t.Agent);
                var hostRunning = t.HostedBy is not null && vsCodeRunning;
                long? growth = before is null ? null : bytes - (before.GetValueOrDefault(t)?.Sum(e => e.SizeBytes) ?? 0);
                return new AiToolUsage(t, running, hostRunning, bytes, growth, before is null ? null : days,
                    entries.Select(e => e.LocationId).ToList());
            })
            .Where(u => u.Bytes > 0 || u.Running)
            .OrderByDescending(u => u.Bytes).ThenBy(u => u.Tool.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
