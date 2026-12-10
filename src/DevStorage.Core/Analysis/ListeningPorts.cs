using System.Runtime.InteropServices;

namespace DevStorage.Core.Analysis;

/// <summary>
/// Which process listens on which TCP port, from Windows' own connection table (GetExtendedTcpTable,
/// no administrator needed). A dev server shows as "node on port 3000", which says what it is.
/// </summary>
public static class ListeningPorts
{
    public static IReadOnlyDictionary<int, IReadOnlyList<int>> Read()
    {
        var map = new Dictionary<int, SortedSet<int>>();
        if (OperatingSystem.IsWindows())
        {
            Add(map, AfInet, rowSize: 24, portOffset: 8, pidOffset: 20);
            Add(map, AfInet6, rowSize: 56, portOffset: 20, pidOffset: 52);
        }
        return map.ToDictionary(p => p.Key, p => (IReadOnlyList<int>)p.Value.ToList());
    }

    private const int AfInet = 2, AfInet6 = 23, TcpTableOwnerPidListener = 3;

    /// <summary>MIB_TCPROW_OWNER_PID (IPv4, 24 bytes) or MIB_TCP6ROW_OWNER_PID (IPv6, 56 bytes); local port in network byte order.</summary>
    private static void Add(Dictionary<int, SortedSet<int>> map, int family, int rowSize, int portOffset, int pidOffset)
    {
        var size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, TcpTableOwnerPidListener, 0);
        if (size <= 0) return;
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buffer, ref size, false, family, TcpTableOwnerPidListener, 0) != 0) return;
            var rows = Marshal.ReadInt32(buffer);
            for (var i = 0; i < rows; i++)
            {
                var row = buffer + 4 + i * rowSize;
                var raw = (uint)Marshal.ReadInt32(row, portOffset);
                var port = (int)(((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF));
                var pid = Marshal.ReadInt32(row, pidOffset);
                if (pid <= 4 || port == 0) continue;
                (map.TryGetValue(pid, out var set) ? set : map[pid] = []).Add(port);
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int family, int tableClass, uint reserved);
}
