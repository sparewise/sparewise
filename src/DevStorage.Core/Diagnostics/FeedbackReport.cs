using System.Text;
using System.Text.RegularExpressions;

namespace DevStorage.Core.Diagnostics;

/// <summary>
/// The recent problems from the log, made safe to share: only the person sends it, and they read it first
/// (it is put into the issue form they submit themselves). Nothing is sent by the app. Paths, user names and
/// web addresses are replaced, and only the first line of each problem is kept, so no file or folder name leaves.
/// </summary>
public static partial class FeedbackReport
{
    public const int MaxProblems = 8;
    private const int MaxLineLength = 200;

    /// <summary>The last few warnings and errors in the log text, oldest first, each on one redacted line.</summary>
    public static IReadOnlyList<string> RecentProblems(string logText)
    {
        var problems = new List<string>();
        foreach (var raw in logText.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            // Log lines are "yyyy-MM-dd HH:mm:ss LEVEL message"; stack trace lines that follow are skipped.
            if (line.Length < 26 || !char.IsDigit(line[0])) continue;
            var level = line.Substring(20, 5);
            if (level is not ("ERROR" or "WARN ")) continue;
            problems.Add(Redact(line));
        }
        return problems.Skip(Math.Max(0, problems.Count - MaxProblems)).ToList();
    }

    /// <summary>Removes anything that could name the person or their files.</summary>
    public static string Redact(string line)
    {
        var s = UrlPattern().Replace(line, "<link>");
        s = UncPattern().Replace(s, "<path>");
        s = DrivePathPattern().Replace(s, "<path>");
        var user = Environment.UserName;
        if (user.Length > 1) s = s.Replace(user, "<user>", StringComparison.OrdinalIgnoreCase);
        var machine = Environment.MachineName;
        if (machine.Length > 1) s = s.Replace(machine, "<pc>", StringComparison.OrdinalIgnoreCase);
        return s.Length > MaxLineLength ? s[..MaxLineLength] + "…" : s;
    }

    /// <summary>The text for the problem report: versions, then the recent problems, or a line saying there were none.</summary>
    public static string Build(string appVersion, string osVersion, string? logText)
    {
        var sb = new StringBuilder();
        sb.Append("App version: ").Append(appVersion).Append('\n');
        sb.Append("Windows: ").Append(osVersion).Append('\n');
        var problems = logText is null ? [] : RecentProblems(logText);
        if (problems.Count > 0)
        {
            sb.Append("\nRecent problems (paths and names removed; delete anything you prefer not to share):\n");
            foreach (var p in problems) sb.Append("    ").Append(p).Append('\n');
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"https?://\S+", RegexOptions.IgnoreCase)]
    private static partial Regex UrlPattern();

    [GeneratedRegex(@"\\\\[^\s'""<>|]+")]
    private static partial Regex UncPattern();

    // A drive path up to the next quote or the end of its run of path characters (names may contain spaces,
    // so it runs to a quote, a colon that is not a drive, or line end when nothing closes it).
    [GeneratedRegex(@"[A-Za-z]:[\\/][^'""<>|\r\n]*?(?=['""<>|]|: |\s\(|$)")]
    private static partial Regex DrivePathPattern();
}
