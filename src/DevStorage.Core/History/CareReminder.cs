using System.Text.Json;

namespace DevStorage.Core.History;

/// <summary>
/// A gentle nudge from the tray: "You can free 31.7 GB; Smart Care does it in one go." It speaks only
/// when there is something worth it, never within two weeks of the window being opened or of the last
/// nudge, so a person who already looks after their drive never sees it.
/// </summary>
public static class CareReminder
{
    public static readonly TimeSpan Quiet = TimeSpan.FromDays(14);
    public const long MinimumSafeBytes = 1L * 1024 * 1024 * 1024;

    public static bool ShouldRemind(long safeBytes, DateTime? lastOpenedUtc, DateTime? lastRemindedUtc, DateTime nowUtc) =>
        safeBytes >= MinimumSafeBytes &&
        (lastOpenedUtc is null || nowUtc - lastOpenedUtc.Value >= Quiet) &&
        (lastRemindedUtc is null || nowUtc - lastRemindedUtc.Value >= Quiet);

    /// <summary>When the window was last opened and the tray last reminded, kept in the app's own data folder.</summary>
    public sealed record State(DateTime? LastOpenedUtc, DateTime? LastRemindedUtc);

    public static string DefaultPath => Path.Combine(AppPaths.DataDirectory, "care-reminder.json");

    public static State Read(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<State>(OwnDataFile.ReadText(path)) ?? new(null, null) : new(null, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new(null, null);
        }
    }

    public static void Write(State state, string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(state));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public static void MarkOpened(DateTime nowUtc, string? path = null) => Write(Read(path) with { LastOpenedUtc = nowUtc }, path);
    public static void MarkReminded(DateTime nowUtc, string? path = null) => Write(Read(path) with { LastRemindedUtc = nowUtc }, path);
}
