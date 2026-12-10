using DevStorage.Core.Diagnostics;

namespace DevStorage.App;

/// <summary>
/// Work the window starts and does not wait for (a card that loads itself, a check when a page opens). A failure
/// there is written to the log with what was being done, never left as an unobserved task or shown as an error box:
/// a card that could not load stays as it was, and the rest of the window carries on. Cancelling is not a failure.
/// </summary>
public static class Background
{
    public static async void Forget(this Task task, string what)
    {
        // Slow loads are logged, so a page that feels slow can be found in the log rather than guessed at.
        var timer = System.Diagnostics.Stopwatch.StartNew();
        try { await task; if (timer.ElapsedMilliseconds > 2000) AppLog.Info($"{what} took {timer.ElapsedMilliseconds} ms"); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { AppLog.Error($"{what} stopped", ex); }
    }
}
