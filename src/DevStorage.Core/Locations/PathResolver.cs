using System.Text.RegularExpressions;

namespace DevStorage.Core.Locations;

/// <summary>
/// Expands %ENVVAR% tokens in a path template. Kept separate from the scanner so
/// tests can resolve against a sandbox instead of the real user profile.
/// </summary>
public interface IPathResolver
{
    /// <summary>Returns null when a referenced variable is not defined.</summary>
    string? Resolve(string template);
}

public sealed partial class PathResolver : IPathResolver
{
    private readonly Func<string, string?> _lookup;

    public PathResolver() : this(Environment.GetEnvironmentVariable) { }

    /// <summary>Test seam: supply a fake environment.</summary>
    public PathResolver(Func<string, string?> lookup) => _lookup = lookup;

    public string? Resolve(string template)
    {
        if (string.IsNullOrWhiteSpace(template)) return null;

        var unresolved = false;

        var expanded = TokenPattern().Replace(template, match =>
        {
            var value = _lookup(match.Groups[1].Value);
            if (string.IsNullOrEmpty(value))
            {
                unresolved = true;
                return string.Empty;
            }
            return value;
        });

        if (unresolved) return null;

        // Templates are written with backslashes. On macOS and Linux a backslash
        // is an ordinary file name character, so it is translated rather than
        // left to become part of a single, nonexistent name.
        if (!OperatingSystem.IsWindows())
            expanded = expanded.Replace('\\', '/');

        try
        {
            return Path.GetFullPath(expanded);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Treat all paths as untrusted input; a malformed template is not a crash.
            return null;
        }
    }

    [GeneratedRegex(@"%([^%]+)%")]
    private static partial Regex TokenPattern();
}
