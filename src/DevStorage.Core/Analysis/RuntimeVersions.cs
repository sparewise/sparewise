using System.Text.RegularExpressions;
using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

public enum RuntimeKind { Node, Java, Python, Rust }

/// <summary>
/// One installed Node, Java or Python version. <see cref="Superseded"/> means only that a newer patch
/// of the same major version is also installed; a project may still need this one.
/// </summary>
public sealed record RuntimeVersion(
    RuntimeKind Kind, string Version, string Manager, string Path, long Bytes,
    bool InUse, bool Superseded, string RemoveWith);

/// <summary>
/// Node versions kept by nvm, fnm and Volta, and Java JDKs in the usual places (Program Files
/// vendors, IntelliJ's ~/.jdks, Gradle's ~/.gradle/jdks). Like the .NET report, it reports and
/// never removes: each version is removed with the tool that installed it, which is named.
/// Reads folder listings only.
/// </summary>
public static partial class RuntimeVersions
{
    public sealed record Roots(
        IReadOnlyList<(string Path, string Manager)> Node,
        IReadOnlyList<(string Path, string Manager)> Java,
        string? JavaHome,
        string? ActiveNodeFolder,
        IReadOnlyList<(string Path, string Manager)>? Python = null,
        string? ActivePython = null,
        string? RustToolchains = null,
        string? DefaultRustToolchain = null);

    public static Roots DefaultRoots()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
               local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
               home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
               programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);

        // nvm-windows points %ProgramFiles%\nodejs (or NVM_SYMLINK) at the version in use.
        var link = Environment.GetEnvironmentVariable("NVM_SYMLINK") is { Length: > 0 } s ? s : Path.Combine(programs, "nodejs");
        string? active = null;
        try { active = new DirectoryInfo(link).ResolveLinkTarget(returnFinalTarget: true)?.FullName; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        return new Roots(
            [
                (Environment.GetEnvironmentVariable("NVM_HOME") is { Length: > 0 } nvm ? nvm : Path.Combine(appData, "nvm"), "nvm"),
                (Path.Combine(appData, "fnm", "node-versions"), "fnm"),
                (Path.Combine(local, "Volta", "tools", "image", "node"), "Volta")
            ],
            [
                (Path.Combine(programs, "Java"), "installer"),
                (Path.Combine(programs, "Eclipse Adoptium"), "installer"),
                (Path.Combine(programs, "Microsoft"), "installer"),
                (Path.Combine(programs, "Zulu"), "installer"),
                (Path.Combine(programs, "Amazon Corretto"), "installer"),
                (Path.Combine(home, ".jdks"), "IntelliJ"),
                (Path.Combine(home, ".gradle", "jdks"), "Gradle")
            ],
            Environment.GetEnvironmentVariable("JAVA_HOME"),
            active,
            [
                (Path.Combine(home, ".pyenv", "pyenv-win", "versions"), "pyenv"),
                (Path.Combine(appData, "uv", "python"), "uv"),
                (Path.Combine(local, "Programs", "Python"), "installer")
            ],
            PyenvGlobal(Path.Combine(home, ".pyenv", "pyenv-win", "version")),
            // rustup keeps each toolchain in its own folder; RUSTUP_HOME moves the lot.
            Path.Combine(Environment.GetEnvironmentVariable("RUSTUP_HOME") is { Length: > 0 } rh ? rh : Path.Combine(home, ".rustup"), "toolchains"),
            RustupDefault(Path.Combine(Environment.GetEnvironmentVariable("RUSTUP_HOME") is { Length: > 0 } rh2 ? rh2 : Path.Combine(home, ".rustup"), "settings.toml")));
    }

    /// <summary>The default toolchain named in rustup's settings.toml ("default_toolchain = \"stable-x86_64-pc-windows-msvc\""), or null.</summary>
    internal static string? RustupDefault(string settingsPath)
    {
        if (!File.Exists(settingsPath)) return null;
        try
        {
            using var stream = AccessTimePreservingFile.OpenRead(settingsPath);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                var t = line.Trim();
                if (!t.StartsWith("default_toolchain", StringComparison.Ordinal)) continue;
                var eq = t.IndexOf('=');
                return eq < 0 ? null : t[(eq + 1)..].Trim().Trim('"');
            }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    [GeneratedRegex(@"^v?(\d+\.\d+\.\d+)$")]
    private static partial Regex NodeVersion();

    // The version as JDK folders spell it: jdk-21.0.2, jdk-17.0.10.7-hotspot, temurin-21.0.1,
    // corretto-17.0.9, zulu17.44.53-ca-jdk17.0.8.1 (the jdk part wins), and the old jdk1.8.0_401.
    [GeneratedRegex(@"(?:jdk|temurin|corretto|openjdk)-?(\d+(?:[._]\d+)*)", RegexOptions.IgnoreCase)]
    private static partial Regex JavaVersion();

    /// <summary>"21.0.2" from a JDK folder name, or null. jdk1.8.0_401 becomes 1.8.0.401.</summary>
    public static string? JavaVersionOf(string folderName)
    {
        var matches = JavaVersion().Matches(folderName);
        return matches.Count == 0 ? null : matches[^1].Groups[1].Value.Replace('_', '.');
    }

    public static async Task<IReadOnlyList<RuntimeVersion>> FindAsync(Roots? roots = null, IDirectorySizer? sizer = null, CancellationToken ct = default)
    {
        roots ??= DefaultRoots();
        sizer ??= new DirectorySizer();
        var found = new List<RuntimeVersion>();

        foreach (var (root, manager) in roots.Node)
        {
            // nvm marks the version in use with a link; fnm and Volta each keep a default of their own.
            var managerDefault = manager switch
            {
                "fnm" => FnmDefault(root),
                "Volta" => VoltaDefault(root),
                _ => null
            };

            foreach (var dir in Folders(root))
            {
                var m = NodeVersion().Match(Path.GetFileName(dir));
                if (!m.Success) continue;
                var version = m.Groups[1].Value;
                var inUse = (roots.ActiveNodeFolder is { } a && SamePath(a, dir)) || managerDefault == version;
                found.Add(new RuntimeVersion(RuntimeKind.Node, version, manager, dir, await Size(sizer, dir, ct), inUse, false,
                    manager switch
                    {
                        "nvm" => $"nvm uninstall {version}",
                        "fnm" => $"fnm uninstall {version}",
                        // Volta has no command that removes a Node version; it downloads one again when a project pins it.
                        _ => $"Volta cannot uninstall Node; delete the folder {dir} while no Node program is running"
                    }));
            }
        }

        foreach (var (root, manager) in roots.Java)
        {
            foreach (var dir in Folders(root))
            {
                // A JDK has bin\java; anything else in these folders (other Microsoft products) is skipped.
                if (JavaVersionOf(Path.GetFileName(dir)) is not { } version ||
                    !File.Exists(Path.Combine(dir, "bin", OperatingSystem.IsWindows() ? "java.exe" : "java"))) continue;
                var inUse = roots.JavaHome is { Length: > 0 } jh && SamePath(jh, dir);
                found.Add(new RuntimeVersion(RuntimeKind.Java, version, manager, dir, await Size(sizer, dir, ct), inUse, false,
                    manager switch
                    {
                        "IntelliJ" => "IntelliJ IDEA: File > Project Structure > SDKs",
                        "Gradle" => "Gradle downloads it again when a build needs it; remove the folder while Gradle is stopped",
                        _ => "Settings > Apps > Installed apps"
                    }));
            }
        }

        foreach (var (root, manager) in roots.Python ?? [])
        {
            foreach (var dir in Folders(root))
            {
                if (PythonVersionOf(Path.GetFileName(dir), manager) is not { } version ||
                    !File.Exists(Path.Combine(dir, OperatingSystem.IsWindows() ? "python.exe" : Path.Combine("bin", "python3")))) continue;
                var inUse = manager == "pyenv" && roots.ActivePython == version;
                found.Add(new RuntimeVersion(RuntimeKind.Python, version, manager, dir, await Size(sizer, dir, ct), inUse, false,
                    manager switch
                    {
                        "pyenv" => $"pyenv uninstall {version}",
                        "uv" => $"uv python uninstall {version}",
                        _ => "Settings > Apps > Installed apps"
                    }));
            }
        }

        // Rust toolchains: stable, beta, nightly and pinned versions (1.78.0-x86_64-pc-windows-msvc), each 1-3 GB.
        // A dated nightly is "superseded" by a newer dated nightly; the one rustup calls default is in use.
        if (roots.RustToolchains is { } rust)
            foreach (var dir in Folders(rust))
            {
                var name = Path.GetFileName(dir);
                if (!File.Exists(Path.Combine(dir, "bin", OperatingSystem.IsWindows() ? "rustc.exe" : "rustc"))) continue;
                var inUse = roots.DefaultRustToolchain is { } d && string.Equals(d, name, StringComparison.OrdinalIgnoreCase);
                found.Add(new RuntimeVersion(RuntimeKind.Rust, name, "rustup", dir, await Size(sizer, dir, ct), inUse, false,
                    $"rustup toolchain uninstall {name}"));
            }

        // Superseded: a newer patch of the same major version, of the same kind, is installed too.
        return found.Select(v => v with
        {
            Superseded = !v.InUse && found.Any(o => o.Kind == v.Kind && !ReferenceEquals(o, v) && Major(o) == Major(v) && Compare(o.Version, v.Version) > 0)
        }).OrderBy(v => v.Kind).ThenByDescending(v => v.Bytes).ToList();
    }

    /// <summary>
    /// fnm's default version: <c>aliases\default</c> beside <c>node-versions</c> links to the
    /// version's folder (or its <c>installation</c> folder inside). Null if there is none.
    /// </summary>
    internal static string? FnmDefault(string nodeVersionsRoot)
    {
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(nodeVersionsRoot));
        if (parent is null) return null;
        try
        {
            var target = new DirectoryInfo(Path.Combine(parent, "aliases", "default")).ResolveLinkTarget(returnFinalTarget: true)?.FullName;
            if (target is null) return null;
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(target));
            if (name.Equals("installation", StringComparison.OrdinalIgnoreCase))
                name = Path.GetFileName(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(target)) ?? "");
            return NodeVersion().Match(name) is { Success: true } m ? m.Groups[1].Value : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Volta's default Node: <c>tools\user\platform.json</c> under the Volta folder, whose
    /// node.runtime is the version. The node versions live in <c>tools\image\node</c>.
    /// </summary>
    internal static string? VoltaDefault(string nodeImageRoot)
    {
        var volta = Path.GetFullPath(Path.Combine(nodeImageRoot, "..", "..", ".."));
        var platform = Path.Combine(volta, "tools", "user", "platform.json");
        if (!File.Exists(platform)) return null;
        try
        {
            using var stream = AccessTimePreservingFile.OpenRead(platform);
            using var json = System.Text.Json.JsonDocument.Parse(stream);
            return json.RootElement.TryGetProperty("node", out var node) &&
                   node.TryGetProperty("runtime", out var runtime) &&
                   runtime.ValueKind == System.Text.Json.JsonValueKind.String
                ? runtime.GetString()
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }
    }

    [GeneratedRegex(@"^(?:cpython-)?(\d+\.\d+(?:\.\d+)?)(?:$|-)", RegexOptions.IgnoreCase)]
    private static partial Regex PythonVersion();

    /// <summary>"3.12.1" from pyenv's "3.12.1", uv's "cpython-3.12.1-windows-x86_64-none", or the installer's "Python312" (3.12).</summary>
    public static string? PythonVersionOf(string folderName, string manager)
    {
        if (manager == "installer")
            return folderName.StartsWith("Python", StringComparison.OrdinalIgnoreCase) && folderName.Length >= 8 && folderName[6..].TakeWhile(char.IsDigit).Count() >= 2
                ? $"{folderName[6]}.{new string(folderName[7..].TakeWhile(char.IsDigit).ToArray())}"
                : null;
        if (manager == "uv" && !folderName.StartsWith("cpython-", StringComparison.OrdinalIgnoreCase)) return null;
        return PythonVersion().Match(folderName) is { Success: true } m ? m.Groups[1].Value : null;
    }

    /// <summary>pyenv-win's global version, from its version file; null when none is set.</summary>
    internal static string? PyenvGlobal(string versionFile)
    {
        if (!File.Exists(versionFile)) return null;
        try
        {
            using var stream = AccessTimePreservingFile.OpenRead(versionFile);
            using var reader = new StreamReader(stream);
            return reader.ReadLine()?.Trim() is { Length: > 0 } line ? line : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The major version; Java's old 1.x numbering counts by its second part (1.8 is 8).</summary>
    private static string RustOrder(string name)
    {
        var parts = name.Split('-');
        if (parts[0].Contains('.')) return parts[0];
        return parts.Length >= 4 && parts[1].Length == 4 && int.TryParse(parts[1], out _) ? parts[1] + "." + parts[2] + "." + parts[3] : "0";
    }

    private static string Major(RuntimeVersion v)
    {
        var parts = v.Version.Split('.');
        // Python counts minor versions as separate lines (3.11 and 3.12 are not patches of each other).
        if (v.Kind == RuntimeKind.Python) return parts.Length > 1 ? parts[0] + "." + parts[1] : parts[0];
        // Rust: stable, beta and nightly are separate lines; a dated nightly (nightly-2026-09-01-...) is superseded by
        // a newer dated nightly, and pinned versions (1.78.0-...) by a newer pinned minor. The target triple is left out.
        if (v.Kind == RuntimeKind.Rust)
        {
            var channel = v.Version.Split('-')[0];
            var dots = channel.Split('.');
            return dots.Length > 1 ? dots[0] + "." + dots[1] : channel;
        }
        return v.Kind == RuntimeKind.Java && parts[0] == "1" && parts.Length > 1 ? parts[1] : parts[0];
    }

    private static int Compare(string a, string b)
    {
        // Rust toolchain names: "nightly-2026-09-01-x86_64-..." compares by date, "1.78.0-x86_64-..." by number;
        // an undated channel (plain "nightly") is never newer than anything.
        if (a.Contains('-') || b.Contains('-')) { a = RustOrder(a); b = RustOrder(b); }
        var x = a.Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
        var y = b.Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var c = (i < x.Length ? x[i] : 0).CompareTo(i < y.Length ? y[i] : 0);
            if (c != 0) return c;
        }
        return 0;
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);

    private static async Task<long> Size(IDirectorySizer sizer, string dir, CancellationToken ct)
    {
        try { return (await sizer.MeasureAsync(dir, ct)).SizeBytes; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static IEnumerable<string> Folders(string root)
    {
        if (!Directory.Exists(root)) return [];
        try { return Directory.GetDirectories(root); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
