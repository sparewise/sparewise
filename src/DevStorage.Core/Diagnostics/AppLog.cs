using System.Text;

namespace DevStorage.Core.Diagnostics;

/// <summary>
/// A small rolling log file.
///
/// Exists so that "it crashed" from a stranger is diagnosable. Deliberately not
/// a logging framework: one file, no dependencies, no configuration to get wrong.
///
/// What it must never contain (original spec §25): file contents, credentials,
/// tokens, or anything about the user's data beyond the paths the app already
/// shows on screen.
/// </summary>
public static class AppLog
{
    private static readonly object Gate = new();
    private const long MaxBytes = 512 * 1024;

    /// <summary>
    /// Where the log is written. Settable so tests can redirect it: with a fixed
    /// path, a test that exercised an error path wrote "disk on fire" into the
    /// real user's log, which also quietly falsified the claim that tests only
    /// ever write inside their sandbox.
    /// </summary>
    public static string LogPath { get; set; } = DefaultLogPath;

    /// <summary>Named after the app, so a person who opens the folder knows what it is.</summary>
    public static string DefaultLogPath => Path.Combine(
        AppPaths.DataDirectory, "sparewise.log");

    public static void Info(string message) => Write("INFO ", message);
    public static void Warn(string message) => Write("WARN ", message);

    public static void Error(string message, Exception? exception = null) =>
        Write("ERROR", exception is null ? message : $"{message}: {exception}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                var directory = Path.GetDirectoryName(LogPath);
                if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

                // Rolling by truncation: a diagnostic log that fills a disk would
                // be a particularly poor joke in this application.
                if (File.Exists(LogPath) && new FileInfo(LogPath).Length > MaxBytes)
                    File.WriteAllText(LogPath, string.Empty);

                File.AppendAllText(
                    LogPath,
                    $"{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} {level} {message}{Environment.NewLine}",
                    Encoding.UTF8);
            }
        }
        catch (Exception)
        {
            // Logging must never be the thing that breaks the application.
        }
    }
}
