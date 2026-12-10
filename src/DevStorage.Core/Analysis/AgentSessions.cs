using System.Runtime.InteropServices;

namespace DevStorage.Core.Analysis;

/// <summary>One running process: its id, its parent's id, its name and memory.</summary>
public sealed record ProcessEntry(int Id, int ParentId, string Name, long Bytes);

/// <summary>An AI agent with everything it started (dev servers, Node, Python, test runners), as one memory total.</summary>
public sealed record AgentSession(string Agent, long Bytes, int Processes, IReadOnlyList<string> Started);

/// <summary>A developer process whose parent has exited, so nothing will close it when the work is done.</summary>
public sealed record LeftRunning(int Id, string Name, long Bytes);

/// <summary>
/// AI agents start other programs: Claude Code, Codex or Cursor run dev servers, Node, Python and test
/// runners, which keep running and holding memory. This follows Windows' own parent links so an agent's
/// memory includes what it started, and names developer processes left running after whatever started
/// them exited. Read only: nothing is closed here; Task Manager or the agent closes them.
/// </summary>
public static class AgentSessions
{
    /// <summary>
    /// Developer runtimes that are commonly started and then forgotten (dev servers, scripts). Not dotnet or
    /// java: their build servers (MSBuild, the C# compiler server, the Gradle daemon) keep running on purpose
    /// after a build and stop by themselves when idle, so calling them forgotten would be a false alarm.
    /// </summary>
    public static readonly HashSet<string> DevRuntimes = new(StringComparer.OrdinalIgnoreCase)
        { "node", "python", "pythonw", "python3", "deno", "bun", "ruby", "php", "go", "cargo", "uvicorn", "esbuild" };

    /// <summary>Each agent with its descendants. Pure, for tests.</summary>
    public static IReadOnlyList<AgentSession> Sessions(IReadOnlyList<ProcessEntry> all, IReadOnlyDictionary<int, IReadOnlyList<int>>? ports = null)
    {
        var byId = all.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First());
        var children = all.Where(p => p.ParentId != p.Id).ToLookup(p => p.ParentId);
        var sessions = new Dictionary<string, (long Bytes, int Count, List<string> Started)>(StringComparer.OrdinalIgnoreCase);
        var counted = new HashSet<int>();

        // Roots: agent processes whose parent is not the same agent (the agent's own helpers are its descendants).
        foreach (var p in all)
        {
            if (MemoryReport.AgentOf(p.Name) is not { } agent) continue;
            if (byId.TryGetValue(p.ParentId, out var parent) && MemoryReport.AgentOf(parent.Name) == agent) continue;
            var (bytes, count, started) = sessions.TryGetValue(agent, out var s) ? s : (0, 0, new List<string>());
            var stack = new Stack<ProcessEntry>([p]);
            while (stack.Count > 0)
            {
                var q = stack.Pop();
                if (!counted.Add(q.Id)) continue;          // a loop or a process already counted
                bytes += q.Bytes;
                count++;
                // A started program that listens on a port is named with it: "node :3000" says it is a dev server.
                var label = ports is not null && ports.TryGetValue(q.Id, out var open) && open.Count > 0
                    ? q.Name + " :" + string.Join(",", open) : q.Name;
                if (MemoryReport.AgentOf(q.Name) is null && !started.Contains(label, StringComparer.OrdinalIgnoreCase)) started.Add(label);
                foreach (var c in children[q.Id]) stack.Push(c);
            }
            sessions[agent] = (bytes, count, started);
        }
        return sessions.Select(s => new AgentSession(s.Key, s.Value.Bytes, s.Value.Count, s.Value.Started))
            .OrderByDescending(s => s.Bytes).ToList();
    }

    /// <summary>
    /// Developer runtimes whose parent process no longer exists. Windows reuses process ids, so a
    /// parent id that now belongs to a process started later is treated as gone too. Pure, for tests.
    /// </summary>
    public static IReadOnlyList<LeftRunning> Orphans(IReadOnlyList<ProcessEntry> all, Func<int, int, bool>? parentStartedAfterChild = null)
    {
        var ids = all.Select(p => p.Id).ToHashSet();
        return all
            .Where(p => DevRuntimes.Contains(p.Name) && p.ParentId > 4
                && (!ids.Contains(p.ParentId) || (parentStartedAfterChild?.Invoke(p.ParentId, p.Id) ?? false)))
            .Select(p => new LeftRunning(p.Id, p.Name, p.Bytes))
            .OrderByDescending(p => p.Bytes).ToList();
    }

    /// <summary>
    /// Ends one left-over process the person chose, only if it still is one right now: the same id and name, a
    /// developer runtime, and its parent gone. Null when it was ended; otherwise why it was left running.
    /// </summary>
    public static string? EndLeftOver(LeftRunning chosen, Func<IReadOnlyList<ProcessEntry>>? snapshot = null, Action<int>? kill = null)
    {
        var now = (snapshot ?? Snapshot)();
        if (!Orphans(now, StartedAfter).Any(o => o.Id == chosen.Id && o.Name.Equals(chosen.Name, StringComparison.OrdinalIgnoreCase)))
            return "it is no longer a process left running on its own";
        try
        {
            (kill ?? (id => { using var p = System.Diagnostics.Process.GetProcessById(id); p.Kill(entireProcessTree: true); }))(chosen.Id);
            return null;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return ex.Message;
        }
    }

    /// <summary>Every process with its parent, from Windows' process snapshot (no administrator needed).</summary>
    public static IReadOnlyList<ProcessEntry> Snapshot()
    {
        var list = new List<ProcessEntry>();
        if (!OperatingSystem.IsWindows()) return list;
        var memory = new Dictionary<int, long>();
        foreach (var p in System.Diagnostics.Process.GetProcesses())
            using (p) { try { memory[p.Id] = p.WorkingSet64; } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { } }

        var snap = CreateToolhelp32Snapshot(0x2, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return list;
        try
        {
            var e = new ProcessEntry32 { Size = (uint)Marshal.SizeOf<ProcessEntry32>() };
            for (var ok = Process32FirstW(snap, ref e); ok; ok = Process32NextW(snap, ref e))
            {
                var name = Path.GetFileNameWithoutExtension(e.ExeFile);
                list.Add(new ProcessEntry((int)e.ProcessId, (int)e.ParentProcessId, name, memory.GetValueOrDefault((int)e.ProcessId)));
            }
        }
        finally { CloseHandle(snap); }
        return list;
    }

    /// <summary>Whether a process id now belongs to a process that started after the given child (so the real parent is gone).</summary>
    public static bool StartedAfter(int parentId, int childId)
    {
        try
        {
            using var parent = System.Diagnostics.Process.GetProcessById(parentId);
            using var child = System.Diagnostics.Process.GetProcessById(childId);
            return parent.StartTime > child.StartTime;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry32
    {
        public uint Size, Usage, ProcessId;
        public IntPtr DefaultHeapId;
        public uint ModuleId, Threads, ParentProcessId;
        public int PriClassBase;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string ExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(IntPtr snapshot, ref ProcessEntry32 entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(IntPtr snapshot, ref ProcessEntry32 entry);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
}
