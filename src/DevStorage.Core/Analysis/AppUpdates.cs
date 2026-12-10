using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace DevStorage.Core.Analysis;

/// <summary>An installed app with a newer version in winget's community source.</summary>
public sealed record AppUpdate(string Name, string Id, string Version, string Available);

/// <summary>What running winget gave back: the exit code and everything it printed.</summary>
public sealed record WingetResult(int ExitCode, string Output);

/// <summary>
/// App updates through winget, the package manager built into Windows. Only winget's own
/// community source is used ("--source winget"): the Microsoft Store source asks for its terms
/// to be accepted, and this tool never accepts terms on anyone's behalf. Listing changes nothing.
/// An update runs one app's own installer, by exact id, only after the person asked for it.
/// </summary>
public static partial class AppUpdates
{
    /// <summary>Runs winget with the given arguments. Replaceable for tests.</summary>
    public delegate Task<WingetResult?> Runner(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct);

    public static readonly Runner DefaultRunner = RunWingetAsync;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.+_-]*$")]
    private static partial Regex SafeId();

    /// <summary>winget ids are letters, digits and . + _ - only; anything else is never passed on.</summary>
    public static bool IsSafeId(string id) => id.Length <= 128 && SafeId().IsMatch(id);

    public static async Task<IReadOnlyList<AppUpdate>?> ListAsync(Runner? run = null, CancellationToken ct = default)
    {
        var result = await (run ?? DefaultRunner)(["upgrade", "--source", "winget", "--disable-interactivity"], TimeSpan.FromMinutes(2), ct);
        return result is { ExitCode: 0 } ? Parse(result.Output) : null;
    }

    /// <summary>
    /// Updates one app with its own installer, quietly, by exact id. <paramref name="acceptLicense"/>
    /// passes --accept-package-agreements: set only when the person confirmed after being told so.
    /// </summary>
    public static async Task<WingetResult?> UpdateAsync(string id, bool acceptLicense, Runner? run = null, CancellationToken ct = default)
    {
        if (!IsSafeId(id)) return null;
        List<string> args = ["upgrade", "--id", id, "--exact", "--source", "winget", "--silent", "--disable-interactivity"];
        if (acceptLicense) args.Add("--accept-package-agreements");
        return await (run ?? DefaultRunner)(args, TimeSpan.FromMinutes(20), ct);
    }

    /// <summary>
    /// Reads winget's table by its layout, not its words: winget writes the column titles in the
    /// Windows display language ("Verfügbar", "Disponible"...), so they are never matched. The
    /// title line is the one above the dashed line; a column starts where a title word starts and
    /// nearly every row has a space just before it, which keeps a two-word title in one column.
    /// Only rows that fit those columns are read, so the "N upgrades available" line and the
    /// "explicit targeting" section after the first blank line are left out in any language.
    /// </summary>
    public static IReadOnlyList<AppUpdate> Parse(string output)
    {
        // winget draws a spinner with carriage returns; what a line finally shows is after the last one.
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r')).Select(l => l[(l.LastIndexOf('\r') + 1)..]).ToArray();
        var dashes = Array.FindIndex(lines, l => l.Length >= 10 && l.Trim().All(c => c == '-'));
        if (dashes < 1) return [];

        var title = lines[dashes - 1];
        var rows = lines.Skip(dashes + 1).TakeWhile(l => l.Trim().Length > 0).ToList();
        if (rows.Count == 0) return [];

        // A word start in the title line is a column start when (nearly) every row has a space before it.
        var starts = Enumerable.Range(1, Math.Max(0, title.Length - 1))
            .Where(i => title[i] != ' ' && title[i - 1] == ' ')
            // One line that does not fit (the "N upgrades available" line), or a fifth of them, is allowed.
            .Where(i => rows.Count(r => r.Length > i && r[i - 1] != ' ') <= Math.Max(1, rows.Count / 5))
            .ToList();
        if (starts.Count < 3) return [];
        int id = starts[0], version = starts[1], available = starts[2], source = starts.Count > 3 ? starts[3] : -1;

        var found = new List<AppUpdate>();
        foreach (var line in rows)
        {
            if (line.Length <= available || starts.Any(s => s < line.Length && line[s - 1] != ' ')) continue;   // not a table row
            string Cut(int from, int to) => line[from..Math.Min(to < 0 ? line.Length : to, line.Length)].Trim();
            var row = new AppUpdate(Cut(0, id), Cut(id, version), Cut(version, available), Cut(available, source));
            if (row.Name.Length > 0 && IsSafeId(row.Id) && row.Version.Length > 0 && row.Available.Length > 0) found.Add(row);
        }
        return found;
    }

    private static async Task<WingetResult?> RunWingetAsync(IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken ct)
    {
        // winget lives in WindowsApps as an app execution alias, which is not always on PATH for other programs.
        var alias = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        var start = new ProcessStartInfo(File.Exists(alias) ? alias : "winget")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var a in arguments) start.ArgumentList.Add(a);

        try
        {
            using var process = Process.Start(start);
            if (process is null) return null;
            var errors = process.StandardError.ReadToEndAsync(ct);
            var output = await process.StandardOutput.ReadToEndAsync(ct);
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timer.CancelAfter(timeout);
            try { await process.WaitForExitAsync(timer.Token); }
            catch (OperationCanceledException) { try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } return null; }
            return new WingetResult(process.ExitCode, output + await errors);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return null;   // winget is not installed
        }
    }
}
