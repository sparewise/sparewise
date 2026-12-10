using DevStorage.App;
using DevStorage.Core.Diagnostics;

namespace DevStorage.Tests;

/// <summary>Work the window does not wait for: a failure is logged with what was being done, and never escapes.</summary>
public sealed class BackgroundTests
{
    [Fact]
    public async Task A_failing_background_job_is_logged_and_does_not_escape()
    {
        var unobserved = false;
        void Watch(object? s, UnobservedTaskExceptionEventArgs e) => unobserved = true;
        TaskScheduler.UnobservedTaskException += Watch;
        try
        {
            Task.FromException(new IOException("history file locked")).Forget("This week card");
            Task.FromCanceled(new CancellationToken(true)).Forget("Cancelled card");
            await Task.Delay(100);
            GC.Collect();
            GC.WaitForPendingFinalizers();

            var log = File.Exists(AppLog.LogPath) ? File.ReadAllText(AppLog.LogPath) : "";
            Assert.Contains("This week card stopped", log);
            Assert.Contains("history file locked", log);
            Assert.DoesNotContain("Cancelled card", log);
            Assert.False(unobserved);
        }
        finally { TaskScheduler.UnobservedTaskException -= Watch; }
    }
}
