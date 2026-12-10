using DevStorage.Core.Models;

namespace DevStorage.Core.Scanning;

/// <summary>A command offered to the user for copying. NEVER executed by the app.</summary>
public sealed record CleanupSuggestion(string Command, string Explanation);

/// <summary>
/// Builds the copy-only cleanup command for a location (MILESTONE-1.md §7.1).
///
/// The app never runs these. There is no Process.Start on a command string
/// anywhere in this codebase, by design.
/// </summary>
public static class CleanupCommandBuilder
{
    public static CleanupSuggestion? For(ArtifactLocation location, string resolvedPath)
    {
        // Prefer the tool's own cleanup command: it handles the tool's internal
        // bookkeeping and it is what the user would have typed themselves.
        if (!string.IsNullOrWhiteSpace(location.CleanupCommand))
        {
            return new CleanupSuggestion(
                location.CleanupCommand,
                $"{location.DisplayName}: the tool's own cleanup command.");
        }

        // A raw delete is only ever offered for directories that provably rebuild.
        if (location.RegeneratesAutomatically && !string.IsNullOrWhiteSpace(resolvedPath))
        {
            return new CleanupSuggestion(
                OperatingSystem.IsWindows()
                    ? $"rmdir /s /q {Quote(resolvedPath)}"
                    : $"rm -rf {QuotePosix(resolvedPath)}",
                $"{location.DisplayName} is a cache and is rebuilt automatically on next use.");
        }

        // No safe command exists. A missing button is a correct answer.
        return null;
    }

    /// <summary>
    /// Always quote, always the resolved absolute path, never a template.
    /// Rejects the embedded quote outright rather than trying to escape it —
    /// cmd.exe quoting is not worth being clever about.
    /// </summary>
    private static string Quote(string path)
    {
        if (path.Contains('"'))
            throw new ArgumentException("Path contains a quote character.", nameof(path));

        return $"\"{path.TrimEnd(Path.DirectorySeparatorChar)}\"";
    }

    /// <summary>
    /// Single quotes in a POSIX shell make every character literal: no
    /// expansion, no globbing, no command substitution. The only character that
    /// needs handling is the single quote itself, closed, escaped and reopened.
    /// Control characters are refused: a newline in a pasted command runs the
    /// rest as a second command.
    /// </summary>
    private static string QuotePosix(string path)
    {
        if (path.Any(char.IsControl))
            throw new ArgumentException("Path contains a control character.", nameof(path));

        var trimmed = path.Length > 1 ? path.TrimEnd('/') : path;
        return "'" + trimmed.Replace("'", "'\\''") + "'";
    }
}
