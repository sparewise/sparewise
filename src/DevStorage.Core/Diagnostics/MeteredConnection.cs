using System.Runtime.InteropServices;

namespace DevStorage.Core.Diagnostics;

/// <summary>
/// Whether Windows says the current internet connection is metered (a phone hotspot, a capped plan, roaming).
/// Clearing a cache that comes back by download then costs the person data, so the confirmation says so.
/// Asks Windows' own network cost (Network List Manager); answers false whenever Windows cannot say.
/// </summary>
public static class MeteredConnection
{
    private const uint Unrestricted = 0x1;

    /// <summary>Replaceable for tests.</summary>
    public static Func<uint?> ReadCost { get; set; } = ReadWindowsCost;

    public static bool IsMetered() => ReadCost() is { } cost && cost != 0 && (cost & Unrestricted) == 0;

    private static uint? ReadWindowsCost()
    {
        if (!OperatingSystem.IsWindows()) return null;
        object? manager = null;
        try
        {
            manager = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"))!);
            if (manager is not INetworkCostManager costs) return null;
            costs.GetCost(out var cost, IntPtr.Zero);
            return cost;
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        finally
        {
            if (manager is not null && Marshal.IsComObject(manager)) Marshal.ReleaseComObject(manager);
        }
    }

    [ComImport, Guid("DCB00008-570F-4A9B-8D69-199FDBA5723B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface INetworkCostManager
    {
        void GetCost(out uint cost, IntPtr destinationAddress);
        void GetDataPlanStatus(IntPtr dataPlanStatus, IntPtr destinationAddress);
        void SetDestinationAddresses(uint length, IntPtr addresses, [MarshalAs(UnmanagedType.VariantBool)] bool append);
    }
}
