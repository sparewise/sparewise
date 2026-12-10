using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DevStorage.Core.Analysis;

/// <summary>
/// One command-line tool installed with <c>npm install -g</c>. These never show in Windows'
/// Installed apps, so an AI gateway or CLI installed this way had no uninstall route at all.
/// </summary>
/// <param name="DataFolder">A folder named after the tool in the user's home (such as
/// <c>.openclaw</c>), which <c>npm uninstall</c> leaves behind. Reported, never removed.</param>
public sealed record NpmGlobal(string Name, string Version, string Folder, long Bytes,
    DateTime? InstalledUtc, string? DataFolder, long DataBytes);

public static partial class NpmGlobals
{
    /// <summary>Where npm puts global packages when it does not say otherwise (Windows default).</summary>
    public static string FallbackRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "npm", "node_modules");

    private static string? _askedRoot;

    /// <summary>
    /// Where global packages really are, as npm itself says (<c>npm root -g</c>): nvm-windows,
    /// Volta, a custom prefix and Linux or macOS all differ from the Windows default. Asked once;
    /// when npm is missing or does not answer in 10 seconds, the Windows default is used.
    /// </summary>
    public static string DefaultRoot => _askedRoot ??= AskNpm() ?? FallbackRoot;

    private static string? AskNpm()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Shell, ShellArgs("npm root -g"))
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(10_000)) { try { p.Kill(); } catch (InvalidOperationException) { } return null; }
            var root = output.Result.Trim().Split('\n')[0].Trim();
            return p.ExitCode == 0 && Path.IsPathFullyQualified(root) ? root : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }

    /// <summary>npm is a script (npm.cmd) on Windows, so it runs through the shell there.</summary>
    public static string Shell => OperatingSystem.IsWindows() ? "cmd.exe" : "/bin/sh";

    public static string ShellArgs(string command) => OperatingSystem.IsWindows() ? "/d /c " + command : "-c \"" + command + "\"";

    /// <summary>
    /// npm itself and corepack come with Node; removing them breaks npm. Sparewise itself is kept too:
    /// an assistant connected through it must never be able to uninstall the tool it is talking through.
    /// </summary>
    private static readonly HashSet<string> PartOfNode = new(StringComparer.OrdinalIgnoreCase) { "npm", "corepack", "sparewise" };

    [GeneratedRegex(@"^(@[a-z0-9][a-z0-9._-]*/)?[a-z0-9][a-z0-9._-]*$")]
    private static partial Regex PackageName();

    /// <summary>Only plain npm package names ever reach a command line.</summary>
    public static bool IsSafeName(string name) => name.Length <= 214 && PackageName().IsMatch(name);

    /// <summary>Global packages under <paramref name="root"/>, largest first. Reads names and sizes only.</summary>
    public static IReadOnlyList<NpmGlobal> List(string? root = null, string? home = null)
    {
        root ??= DefaultRoot;
        home ??= Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!Directory.Exists(root)) return [];

        var folders = new List<string>();
        foreach (var dir in SafeDirs(root))
        {
            var leaf = Path.GetFileName(dir);
            if (leaf.StartsWith('.')) continue;
            if (leaf.StartsWith('@')) folders.AddRange(SafeDirs(dir));
            else folders.Add(dir);
        }

        var found = new List<NpmGlobal>();
        foreach (var folder in folders)
        {
            var (name, version) = ReadPackage(folder);
            if (name is null || !IsSafeName(name) || PartOfNode.Contains(name)) continue;

            var data = Path.Combine(home, "." + name.Split('/')[^1]);
            var hasData = Directory.Exists(data);
            found.Add(new NpmGlobal(name, version ?? "", folder, SizeOf(folder),
                Directory.GetCreationTimeUtc(folder), hasData ? data : null, hasData ? SizeOf(data) : 0));
        }
        return found.OrderByDescending(p => p.Bytes).ToList();
    }

    private static (string? Name, string? Version) ReadPackage(string folder)
    {
        try
        {
            // Read without updating last-access times, which the tool uses as evidence elsewhere.
            using var stream = DevStorage.Core.Scanning.AccessTimePreservingFile.OpenRead(Path.Combine(folder, "package.json"));
            using var doc = JsonDocument.Parse(stream);
            var r = doc.RootElement;
            return (r.TryGetProperty("name", out var n) ? n.GetString() : null,
                    r.TryGetProperty("version", out var v) ? v.GetString() : null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return (null, null);
        }
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Total file size from directory metadata; links are not followed.</summary>
    private static long SizeOf(string dir)
    {
        long total = 0;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        try
        {
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", options)) total += f.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return total;
    }

    /// <summary>Runs a command and returns whether it exited with 0.</summary>
    public delegate Task<bool> Runner(string program, string arguments);

    public static readonly Runner DefaultRunner = async (program, arguments) =>
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(program, arguments) { UseShellExecute = false, CreateNoWindow = true });
            if (p is null) return false;
            await p.WaitForExitAsync();
            return p.ExitCode == 0;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    };

    /// <summary>The command a person can run themselves.</summary>
    public static string UninstallCommand(string name) => "npm uninstall -g " + name;

    /// <summary>
    /// Runs npm's own <c>npm uninstall -g</c>. Refuses anything that is not a plain package name.
    /// Succeeds only when npm says so and the package folder is gone.
    /// </summary>
    public static async Task<bool> UninstallAsync(NpmGlobal package, Runner? run = null)
    {
        if (!IsSafeName(package.Name) || PartOfNode.Contains(package.Name)) return false;
        var ok = await (run ?? DefaultRunner)(Shell, ShellArgs("npm uninstall -g " + package.Name));
        return ok && !Directory.Exists(package.Folder);
    }
}
