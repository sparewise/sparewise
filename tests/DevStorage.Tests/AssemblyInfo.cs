using System.Runtime.CompilerServices;
using DevStorage.Core.Diagnostics;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>
/// Redirects the application log before any test runs.
///
/// Without this, a test exercising an error path wrote its fake exception
/// message ("disk on fire") into the real user's log at %LocalAppData%\DevStorage.
/// Harmless in itself, but it meant the suite wrote outside its sandbox while
/// the README claimed it never did, and a log polluted with test data is a log
/// nobody can trust when diagnosing a real report.
///
/// A module initializer rather than a collection fixture: a fixture only covers
/// the classes that opt into it, and the next test class written would quietly
/// not be covered.
/// </summary>
internal static class TestLogRedirect
{
    [ModuleInitializer]
    internal static void Redirect()
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "DevStorage.Tests.Logs", Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(directory);
            AppLog.LogPath = Path.Combine(directory, "test.log");
            LastAccessTracking.ProbeDirectory = directory;
        }
        catch (Exception)
        {
            // If the redirect cannot be set up, fall back to logging nowhere
            // useful rather than to the user's real log.
            AppLog.LogPath = Path.Combine(Path.GetTempPath(), "devstorage-tests.log");
            LastAccessTracking.ProbeDirectory = Path.GetTempPath();
        }
    }
}
