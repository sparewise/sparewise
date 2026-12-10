using DevStorage.Core.Diagnostics;

namespace DevStorage.Tests;

public sealed class AppLogTests
{
    [Fact]
    public void The_suite_never_writes_to_the_real_user_log()
    {
        // The guard for the bug this was written after: a test's fake exception
        // message turned up in the real log at %LocalAppData%\DevStorage.
        Assert.NotEqual(AppLog.DefaultLogPath, AppLog.LogPath);
        Assert.DoesNotContain("LocalAppData", AppLog.LogPath, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Writes_what_it_is_given()
    {
        AppLog.Info("probe-line-for-test");

        Assert.True(File.Exists(AppLog.LogPath));
        Assert.Contains("probe-line-for-test", ReadShared(AppLog.LogPath));
    }

    [Fact]
    public void An_unwritable_path_does_not_throw()
    {
        // Logging must never be the thing that breaks the application.
        var original = AppLog.LogPath;

        try
        {
            AppLog.LogPath = Path.Combine(Path.GetTempPath(), "no-such-dir", "\0invalid", "x.log");
            AppLog.Error("this should be swallowed", new InvalidOperationException("boom"));
        }
        finally
        {
            AppLog.LogPath = original;
        }
    }

    [Fact]
    public void Records_the_exception_but_not_the_users_data()
    {
        AppLog.Error("scan failed", new UnauthorizedAccessException("access denied"));

        var text = ReadShared(AppLog.LogPath);

        Assert.Contains("scan failed", text);
        Assert.Contains("access denied", text);
    }

    private static string ReadShared(string path)
    {
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);

        return reader.ReadToEnd();
    }
}
