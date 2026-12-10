using System.Threading;

namespace DevStorage.App;

/// <summary>
/// One Sparewise per signed-in session. A second start (the Start menu while the notification-area copy runs, a double
/// double-click, "Map with Sparewise" from File Explorer) asks the running copy to show its window, and to map the folder
/// when one was given, then leaves. Two copies would mean two scans and two writers to the history database.
/// Tests and previews that set DEVSTORAGE_DB_PATH or DEVSTORAGE_ALLOW_SECOND run side by side as before.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\Sparewise-one-copy";
    private const string ShowName = @"Local\Sparewise-show-window";

    private readonly Mutex? _mutex;
    private readonly EventWaitHandle? _show;
    private RegisteredWaitHandle? _wait;

    /// <summary>The folder a second start asked to map, handed over through a small file in the app's data folder.</summary>
    private static string RequestPath => System.IO.Path.Combine(DevStorage.Core.AppPaths.DataDirectory, "show-request.txt");

    public bool IsFirst { get; }

    private SingleInstance(Mutex? mutex, EventWaitHandle? show, bool first) { _mutex = mutex; _show = show; IsFirst = first; }

    public static bool Exempt =>
        Environment.GetEnvironmentVariable("DEVSTORAGE_DB_PATH") is { Length: > 0 } ||
        Environment.GetEnvironmentVariable("DEVSTORAGE_ALLOW_SECOND") is { Length: > 0 };

    public static SingleInstance Claim()
    {
        if (Exempt) return new SingleInstance(null, null, first: true);
        var mutex = new Mutex(initiallyOwned: true, MutexName, out var created);
        var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName);
        return new SingleInstance(mutex, show, created);
    }

    /// <summary>For a second copy: asks the first to show its window (and map <paramref name="folder"/>, when given).</summary>
    public void AskFirstToShow(string? folder)
    {
        try
        {
            if (folder is not null)
            {
                System.IO.Directory.CreateDirectory(DevStorage.Core.AppPaths.DataDirectory);
                System.IO.File.WriteAllText(RequestPath, folder);
            }
            _show?.Set();
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { _show?.Set(); }
    }

    /// <summary>For the first copy: runs <paramref name="onShow"/> with the requested folder (or null) whenever a second start asks.</summary>
    public void ListenForShow(Action<string?> onShow)
    {
        if (_show is null) return;
        _wait = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) =>
        {
            string? folder = null;
            try
            {
                if (System.IO.File.Exists(RequestPath))
                {
                    folder = DevStorage.Core.OwnDataFile.ReadText(RequestPath).Trim();
                    System.IO.File.Delete(RequestPath);
                }
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { }
            onShow(folder is { Length: > 0 } && System.IO.Directory.Exists(folder) ? folder : null);
        }, null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose()
    {
        _wait?.Unregister(null);
        if (IsFirst && _mutex is not null) { try { _mutex.ReleaseMutex(); } catch (ApplicationException) { } }
        _mutex?.Dispose();
        _show?.Dispose();
    }
}
