using System.Runtime.InteropServices;

namespace DevStorage.Core.Analysis;

/// <summary>The power settings that can slow a PC on purpose.</summary>
public sealed record PowerState(bool PluggedIn, bool PowerSaverPlan, bool BatterySaverOn);

/// <summary>
/// Reads the active power plan and whether battery saver is on. Saving power on battery is right;
/// a power saver plan while plugged in slows the PC for nothing. Read only: the person changes it
/// in Windows' own Power settings.
/// </summary>
public static class PowerPlan
{
    public const string SettingsPage = "ms-settings:powersleep";
    public static readonly Guid PowerSaver = new("a1841308-3541-4fab-bc81-f71556f20b4a");

    /// <summary>Slowed on purpose while plugged in.</summary>
    public static bool SlowsPluggedIn(PowerState s) => s.PluggedIn && (s.PowerSaverPlan || s.BatterySaverOn);

    public static PowerState? Read()
    {
        if (!OperatingSystem.IsWindows()) return null;
        if (!GetSystemPowerStatus(out var status)) return null;
        var saverPlan = false;
        if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) == 0 && ptr != IntPtr.Zero)
        {
            try { saverPlan = Marshal.PtrToStructure<Guid>(ptr) == PowerSaver; }
            finally { LocalFree(ptr); }
        }
        // ACLineStatus 1 = plugged in; SystemStatusFlag 1 = battery saver on.
        return new PowerState(status.ACLineStatus == 1, saverPlan, status.SystemStatusFlag == 1);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
    [DllImport("powrprof.dll")] private static extern uint PowerGetActiveScheme(IntPtr rootKey, out IntPtr scheme);
    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);
}
