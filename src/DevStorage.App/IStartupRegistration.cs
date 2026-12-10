using Microsoft.Win32;

namespace DevStorage.App;

/// <summary>
/// Seam over "start when I sign in", so the settings view model is tested without
/// touching the real registry.
/// </summary>
public interface IStartupRegistration
{
    bool IsEnabled { get; }

    /// <summary>Turns it on or off. Returns null on success, or why it failed.</summary>
    string? Set(bool enabled);
}

/// <summary>
/// The Microsoft Store copy: a packaged app cannot write the Run key (Windows keeps such writes
/// private to the package), so the package declares a startup task and the person switches it in
/// Windows' own Startup apps page, which this opens. Windows records the switch per user under
/// AppModel\SystemAppData\{package family}\{task id}, State 2 or 4 meaning on.
/// </summary>
public sealed class StoreStartupRegistration : IStartupRegistration
{
    public const string TaskId = "SparewiseStartup";

    public bool IsEnabled
    {
        get
        {
            try
            {
                using var root = Registry.CurrentUser.OpenSubKey(
                    @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData");
                if (root is null) return false;
                foreach (var family in root.GetSubKeyNames().Where(n => n.StartsWith("Sparewise", StringComparison.OrdinalIgnoreCase) || n.Contains(".Sparewise", StringComparison.OrdinalIgnoreCase)))
                {
                    using var task = root.OpenSubKey($@"{family}\{TaskId}");
                    if (task?.GetValue("State") is int state && state is 2 or 4) return true;
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException) { }
            return false;
        }
    }

    public string? Set(bool enabled)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true }); }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        return Localizer.T("Switch Sparewise on or off in Windows' Startup apps page, which has just opened.");
    }
}

/// <summary>
/// The current user's Run key: the standard per-user way to start a program at
/// sign-in, with no admin rights, and listed in Task Manager's Startup apps where
/// the person can also turn it off. Only ever written when the person turns the
/// switch on in Settings.
/// </summary>
public sealed class RunKeyStartupRegistration : IStartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Sparewise";

    /// <summary>What the Run value holds: this program, in the notification area.</summary>
    public static string Command => $"\"{Environment.ProcessPath}\" --background";

    public bool IsEnabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string value && value.Length > 0;
        }
    }

    public string? Set(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (enabled) key.SetValue(ValueName, Command, RegistryValueKind.String);
            else key.DeleteValue(ValueName, throwOnMissingValue: false);
            return null;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            return $"Windows did not allow it: {ex.Message}";
        }
    }
}
