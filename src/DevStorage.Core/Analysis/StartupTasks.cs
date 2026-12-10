using System.Runtime.Versioning;

namespace DevStorage.Core.Analysis;

/// <summary>A scheduled task that runs when someone signs in or when Windows starts.</summary>
public sealed record StartupTask(string Name, string Path, string Command, bool Enabled, bool AtBoot);

/// <summary>Reads and switches scheduled tasks. Replaceable for tests, so a test never changes a real task.</summary>
public interface ITaskScheduler
{
    IReadOnlyList<StartupTask> ListStartupTasks();

    /// <summary>False when the task could not be changed (usually: it belongs to the system or another user).</summary>
    bool SetEnabled(string path, bool enabled);
}

/// <summary>
/// Startup programs that hide in Task Scheduler rather than the Run list (updaters, helpers),
/// read through Windows' own Task Scheduler interface, which gives the same answer in every
/// display language. Windows' own tasks (under \Microsoft\) are left out. Switching one off is
/// what Task Scheduler's Disable does: the task stays, and switching it on undoes it.
/// </summary>
public static class StartupTasks
{
    public static ITaskScheduler Default { get; } = OperatingSystem.IsWindows() ? new WindowsTaskScheduler() : new NoTasks();

    private sealed class NoTasks : ITaskScheduler
    {
        public IReadOnlyList<StartupTask> ListStartupTasks() => [];
        public bool SetEnabled(string path, bool enabled) => false;
    }

    [SupportedOSPlatform("windows")]
    private sealed class WindowsTaskScheduler : ITaskScheduler
    {
        private const int LogonTrigger = 9, BootTrigger = 8, ExecAction = 0, IncludeHidden = 1;

        private static dynamic? Connect()
        {
            var type = Type.GetTypeFromProgID("Schedule.Service");
            if (type is null) return null;
            dynamic service = Activator.CreateInstance(type)!;
            service.Connect();
            return service;
        }

        public IReadOnlyList<StartupTask> ListStartupTasks()
        {
            var found = new List<StartupTask>();
            try
            {
                if (Connect() is not { } service) return found;
                Walk(service.GetFolder("\\"), found);
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException or InvalidCastException
                                       or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException
                                       or NotSupportedException) { }   // COM switched off, as in the trimmed command-line build
            return found.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static void Walk(dynamic folder, List<StartupTask> found)
        {
            string folderPath = folder.Path;
            if (folderPath.StartsWith("\\Microsoft", StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                foreach (dynamic task in folder.GetTasks(IncludeHidden))
                {
                    try
                    {
                        dynamic definition = task.Definition;
                        bool logon = false, boot = false;
                        foreach (dynamic trigger in definition.Triggers)
                        {
                            int kind = trigger.Type;
                            if (kind == LogonTrigger) logon = true;
                            if (kind == BootTrigger) boot = true;
                        }
                        if (!logon && !boot) continue;

                        var command = "";
                        foreach (dynamic action in definition.Actions)
                        {
                            int kind = action.Type;
                            if (kind == ExecAction) { command = ((string)action.Path + " " + (string)(action.Arguments ?? "")).Trim(); break; }
                        }
                        found.Add(new StartupTask((string)task.Name, (string)task.Path, command, (bool)task.Enabled, boot && !logon));
                    }
                    catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { }
                }
                foreach (dynamic sub in folder.GetFolders(0)) Walk(sub, found);
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { }
        }

        public bool SetEnabled(string path, bool enabled)
        {
            try
            {
                if (Connect() is not { } service) return false;
                var slash = path.LastIndexOf('\\');
                dynamic folder = service.GetFolder(slash <= 0 ? "\\" : path[..slash]);
                dynamic task = folder.GetTask(path[(slash + 1)..]);
                task.Enabled = enabled;
                return (bool)task.Enabled == enabled;
            }
            catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or UnauthorizedAccessException
                                       or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException
                                       or NotSupportedException)   // COM switched off, as in the trimmed command-line build
            {
                return false;
            }
        }
    }
}
