using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DevStorage.Core.Analysis;

/// <summary>How much room memory has: plenty, getting tight, or short (Windows is writing memory to disk).</summary>
public enum MemoryPressure { Plenty, Tight, Short }

/// <summary>One program, all its processes together.</summary>
public sealed record MemoryUser(string Name, long Bytes, int Processes, bool StartsWithWindows, bool AiAgent = false);

/// <summary>Physical memory and the commit charge, as Windows counts them.</summary>
public sealed record MemoryState(long TotalBytes, long AvailableBytes, long CommittedBytes, long CommitLimitBytes);

/// <summary>Memory in plain terms, and the programs using the most of it.</summary>
public sealed record MemoryReportResult(MemoryState State, MemoryPressure Pressure, IReadOnlyList<MemoryUser> Top);

/// <summary>
/// What is using memory. Read only: it never ends a program and never "cleans" memory.
/// Windows' standby cache is handed to programs the moment they need it, so emptying it
/// only makes the next start slower; the real fixes are closing programs or fewer startup apps.
/// </summary>
public static class MemoryReport
{
    /// <summary>Browsers by process name, with the settings page of their own memory saving
    /// (Edge: sleeping tabs and efficiency mode; Chrome and Brave: Memory Saver).</summary>
    public static readonly IReadOnlyDictionary<string, (string Name, string Page)> Browsers =
        new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase)
        {
            ["msedge"] = ("Microsoft Edge", "edge://settings/system"),
            ["chrome"] = ("Google Chrome", "chrome://settings/performance"),
            ["brave"] = ("Brave", "brave://settings/performance"),
            ["firefox"] = ("Firefox", "about:preferences"),
        };

    /// <summary>A browser using a lot of memory: 2 GB or more.</summary>
    public const long BigBrowserBytes = 2L << 30;

    /// <summary>Short when under 10% of memory is available or the commit charge is over 90% of its limit;
    /// tight under 20% or over 80%.</summary>
    public static MemoryPressure Assess(MemoryState s)
    {
        if (s.TotalBytes <= 0) return MemoryPressure.Plenty;
        var free = (double)s.AvailableBytes / s.TotalBytes;
        var commit = s.CommitLimitBytes > 0 ? (double)s.CommittedBytes / s.CommitLimitBytes : 0;
        if (free < 0.10 || commit > 0.90) return MemoryPressure.Short;
        if (free < 0.20 || commit > 0.80) return MemoryPressure.Tight;
        return MemoryPressure.Plenty;
    }

    /// <summary>Groups processes by program name, largest first; marks those started by a startup entry.</summary>
    /// <summary>
    /// AI assistants and agents by the start of their process name, so an agent's helper processes
    /// (Codex's sandbox service, Ollama's runner) count as the one agent people know.
    /// </summary>
    public static readonly IReadOnlyList<(string Prefix, string Name)> AiAgents =
    [
        ("claude", "Claude"), ("codex", "Codex"), ("cursor", "Cursor"), ("windsurf", "Windsurf"),
        ("antigravity", "Antigravity"), ("chatgpt", "ChatGPT"), ("copilotapp", "Copilot"), ("microsoft.copilot", "Copilot"),
        ("ollama", "Ollama"), ("lm studio", "LM Studio"), ("lms", "LM Studio"), ("jan", "Jan"), ("gpt4all", "GPT4All"),
    ];

    /// <summary>The AI agent a process belongs to, or null. Pure, for tests.</summary>
    public static string? AgentOf(string processName) =>
        AiAgents.FirstOrDefault(a => processName.StartsWith(a.Prefix, StringComparison.OrdinalIgnoreCase)
            && (processName.Length == a.Prefix.Length || !char.IsLetter(processName[a.Prefix.Length]) || a.Prefix.Length >= 5)).Name;

    public static IReadOnlyList<MemoryUser> Group(IEnumerable<(string Name, long Bytes)> processes, IReadOnlySet<string> startupNames, int top = 15) =>
        processes
            .Where(p => !string.IsNullOrEmpty(p.Name) && p.Name is not ("Idle" or "System" or "Memory Compression" or "Registry"))
            .GroupBy(p => AgentOf(p.Name) ?? p.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => new MemoryUser(g.Key, g.Sum(p => p.Bytes), g.Count(),
                startupNames.Contains(g.Key) || g.Any(p => startupNames.Contains(p.Name)), AgentOf(g.First().Name) is not null))
            .OrderByDescending(u => u.Bytes).ThenBy(u => u.Name, StringComparer.OrdinalIgnoreCase)
            .Take(top)
            .ToList();

    /// <summary>The program file name (without .exe) a startup command runs.</summary>
    public static string? ProgramName(string command)
    {
        var c = command.Trim();
        string path;
        if (c.StartsWith('"')) { var end = c.IndexOf('"', 1); path = end > 0 ? c[1..end] : c.Trim('"'); }
        else { var exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase); path = exe > 0 ? c[..(exe + 4)] : c.Split(' ')[0]; }
        var name = Path.GetFileNameWithoutExtension(path);
        return string.IsNullOrEmpty(name) ? null : name;
    }

    public static async Task<MemoryReportResult> ReadAsync(int top = 15, CancellationToken ct = default)
    {
        var state = ReadState();
        var startup = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var app in await StartupApps.ReadAsync(ct))
                if (app.State == StartupState.On && ProgramName(app.Command) is { } n) startup.Add(n);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or InvalidOperationException) { }

        var processes = new List<(string, long)>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try { processes.Add((p.ProcessName, p.WorkingSet64)); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
        return new MemoryReportResult(state, Assess(state), Group(processes, startup, top));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx status);

    public static MemoryState ReadState()
    {
        if (!OperatingSystem.IsWindows()) return new MemoryState(0, 0, 0, 0);
        var s = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
        if (!GlobalMemoryStatusEx(ref s)) return new MemoryState(0, 0, 0, 0);
        // TotalPageFile is the commit limit; AvailPageFile what is left of it.
        return new MemoryState((long)s.TotalPhys, (long)s.AvailPhys, (long)(s.TotalPageFile - s.AvailPageFile), (long)s.TotalPageFile);
    }
}
