using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DevStorage.Core.Analysis;

/// <summary>
/// What an NVMe drive says about its own health (its SMART / Health Information log, page 2),
/// as CrystalDiskInfo shows it. Read through Windows' storage query, which needs no
/// administrator rights and opens the drive with no read or write access.
/// </summary>
public sealed record NvmeHealthLog(
    byte CriticalWarning, int TemperatureC, int AvailableSparePercent, int SpareThresholdPercent,
    int PercentageUsed, ulong MediaErrors, ulong PowerOnHours, ulong UnsafeShutdowns)
{
    /// <summary>
    /// When to tell the person to back up: the drive raised a warning itself, its spare blocks
    /// fell below its own threshold, it has used 90 % or more of its rated life, or it has
    /// recorded data it could not recover.
    /// </summary>
    public bool NeedsAttention => CriticalWarning != 0 || AvailableSparePercent < SpareThresholdPercent
                                  || PercentageUsed >= 90 || MediaErrors > 0;

    /// <summary>Parses the 512-byte log page as the NVMe specification lays it out.</summary>
    public static NvmeHealthLog? Parse(ReadOnlySpan<byte> page)
    {
        if (page.Length < 192) return null;
        int kelvin = BinaryPrimitives.ReadUInt16LittleEndian(page[1..]);
        if (kelvin == 0) return null;   // no answer
        return new NvmeHealthLog(
            page[0], kelvin - 273, page[3], page[4], page[5],
            BinaryPrimitives.ReadUInt64LittleEndian(page[160..]),   // low 64 bits of 128-bit counters
            BinaryPrimitives.ReadUInt64LittleEndian(page[128..]),
            BinaryPrimitives.ReadUInt64LittleEndian(page[144..]));
    }

    /// <summary>The health log of physical disk number <paramref name="disk"/>; null when it is not NVMe or does not answer.</summary>
    public static NvmeHealthLog? Read(int disk)
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var handle = CreateFileW(@"\\.\PhysicalDrive" + disk, 0, 3 /* share read+write */, IntPtr.Zero, 3 /* open existing */, 0, IntPtr.Zero);
        if (handle.IsInvalid) return null;

        // STORAGE_PROPERTY_QUERY for StorageDeviceProtocolSpecificProperty, followed by
        // STORAGE_PROTOCOL_SPECIFIC_DATA asking for NVMe log page 2, followed by room for the page.
        const int query = 8, specific = 40, data = 512;
        var buffer = new byte[query + specific + data];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, 50);                    // PropertyId
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(4), 0);           // PropertyStandardQuery
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(query), 3);       // ProtocolTypeNvme
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(query + 4), 2);   // NVMeDataTypeLogPage
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(query + 8), 2);   // log page 2: SMART / health
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(query + 16), specific);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(query + 20), data);

        return DeviceIoControl(handle, 0x2D1400 /* IOCTL_STORAGE_QUERY_PROPERTY */, buffer, buffer.Length, buffer, buffer.Length, out _, IntPtr.Zero)
            ? Parse(buffer.AsSpan(query + specific, data))
            : null;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, byte[] input, int inputLength, byte[] output, int outputLength, out int returned, IntPtr overlapped);
}
