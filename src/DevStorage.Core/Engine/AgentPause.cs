using System.Globalization;

namespace DevStorage.Core.Engine;

/// <summary>
/// "Pause agents" from the window: while paused, nothing runs unattended (agent plans, system
/// actions, autopilot) whatever the settings say; agents can still read and plan, and a person can
/// still apply. Kept as a small file next to policy.json holding the time the pause ends, so every
/// process (the window, the CLI, the MCP server, the tray monitor) sees it at the next check, and
/// the settings themselves are left exactly as the person chose them.
/// </summary>
public static class AgentPause
{
    public const string FileName = "agents-paused";

    public static string PathFor(string policyPath) =>
        Path.Combine(Path.GetDirectoryName(policyPath) ?? ".", FileName);

    /// <summary>When the pause ends, or null when agents are not paused. An unreadable file counts as paused for a day from when it was written: a pause that fails must fail closed.</summary>
    public static DateTime? Until(string policyPath, DateTime nowUtc)
    {
        var file = PathFor(policyPath);
        if (!File.Exists(file)) return null;
        DateTime until;
        try
        {
            var text = OwnDataFile.ReadText(file).Trim();
            until = DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t)
                ? t
                : File.GetLastWriteTimeUtc(file).AddDays(1);
        }
        catch (IOException) { until = nowUtc.AddDays(1); }
        catch (UnauthorizedAccessException) { until = nowUtc.AddDays(1); }
        return until > nowUtc ? until : null;
    }

    public static void Pause(string policyPath, DateTime untilUtc)
    {
        var file = PathFor(policyPath);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, untilUtc.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture));
    }

    public static void Resume(string policyPath)
    {
        try { File.Delete(PathFor(policyPath)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>The policy with every unattended permission off while paused; unchanged otherwise.</summary>
    public static Policy ApplyTo(Policy policy, string policyPath, DateTime nowUtc) =>
        Until(policyPath, nowUtc) is null
            ? policy
            : policy with { AllowUnattendedReversible = false, AutopilotFloorBytes = 0, UnattendedActions = new HashSet<SystemActionKind>() };
}
