using System.Diagnostics;
using System.Text;

namespace DevStorage.Core.Analysis;

/// <summary>One cache inside a WSL distribution's Linux file system.</summary>
public sealed record WslCache(string Distro, string Name, string LinuxPath, long Bytes, string Command);

/// <summary>
/// The caches inside WSL. From Windows a distribution is one big virtual disk; what fills it (npm, pip,
/// apt, Cargo, Go and Hugging Face downloads inside Linux) cannot be seen without looking inside. Only
/// distributions that are already running are asked, so nothing is started; the question is one du
/// over a fixed list of cache folders, which reads sizes only. Nothing is removed: each cache has the
/// Linux command that clears it, run by the person inside WSL. Space freed inside returns to Windows
/// once the disk is sparse (see WslDisks).
/// </summary>
public static class WslCaches
{
    /// <summary>Runs wsl.exe and returns its standard output, or null. Replaceable for tests.</summary>
    public delegate Task<string?> Runner(IReadOnlyList<string> arguments, Encoding output, CancellationToken ct);

    public static readonly Runner DefaultRunner = RunAsync;

    /// <summary>Linux path (relative to $HOME unless absolute), name, and the command that clears it.</summary>
    public static readonly (string Path, string Name, string Command)[] Known =
    [
        (".npm/_cacache", "npm cache", "npm cache clean --force"),
        (".cache/pip", "pip cache", "pip cache purge"),
        (".cache/uv", "uv cache", "uv cache clean"),
        (".cache/pnpm", "pnpm store", "pnpm store prune"),
        (".local/share/pnpm/store", "pnpm store", "pnpm store prune"),
        (".cache/yarn", "Yarn cache", "yarn cache clean"),
        (".cache/huggingface", "Hugging Face cache", "hf cache prune"),
        (".cache/go-build", "Go build cache", "go clean -cache"),
        ("go/pkg/mod", "Go module cache", "go clean -modcache"),
        (".cargo/registry", "Cargo registry", "cargo install cargo-cache && cargo cache -a"),
        (".gradle/caches", "Gradle caches", "rm -rf ~/.gradle/caches (Gradle downloads again)"),
        (".m2/repository", "Maven repository", "rm -rf ~/.m2/repository (Maven downloads again)"),
        (".cache/ms-playwright", "Playwright browsers", "npx playwright uninstall --all"),
        (".cache/puppeteer", "Puppeteer browsers", "npx @puppeteer/browsers clear"),
        (".nuget/packages", "NuGet packages", "dotnet nuget locals all --clear"),
        (".bun/install/cache", "Bun cache", "bun pm cache rm"),
        ("/var/cache/apt/archives", "apt downloaded packages", "sudo apt clean"),
        (".cache/JetBrains", "JetBrains caches", "rm -rf ~/.cache/JetBrains (rebuilt when the IDE runs)"),
        (".vscode-server/data/CachedExtensionVSIXs", "VS Code server extension downloads", "rm -rf ~/.vscode-server/data/CachedExtensionVSIXs")
    ];

    /// <summary>The shell line run inside the distribution: du in KiB for each known folder that exists.</summary>
    public static string Script() =>
        "cd \"$HOME\" 2>/dev/null; for p in " + string.Join(' ', Known.Select(k => "'" + k.Path + "'").Distinct()) +
        "; do [ -d \"$p\" ] && du -sxk \"$p\" 2>/dev/null; done; true";

    /// <summary>Lines of "KiB&lt;tab&gt;path" from du into caches. Pure, for tests.</summary>
    public static IReadOnlyList<WslCache> Parse(string distro, string output)
    {
        var found = new List<WslCache>();
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var tab = line.IndexOfAny(['\t', ' ']);
            if (tab <= 0 || !long.TryParse(line[..tab], out var kib)) continue;
            var path = line[(tab + 1)..].Trim();
            var known = Known.FirstOrDefault(k => k.Path == path);
            if (known.Path is null || kib < 1024) continue; // under 1 MB is not worth a row
            found.Add(new WslCache(distro, known.Name, path.StartsWith('/') ? path : "~/" + path, kib * 1024, known.Command));
        }
        return found.OrderByDescending(c => c.Bytes).ToList();
    }

    /// <summary>The distributions running now (wsl -l --running -q prints UTF-16), Docker's own left out.</summary>
    public static IReadOnlyList<string> ParseRunning(string? output) =>
        (output ?? "").Replace("\0", "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(n => WslDisks.IsSafeName(n) && !n.StartsWith("docker-desktop", StringComparison.OrdinalIgnoreCase))
            .ToList();

    public static async Task<IReadOnlyList<WslCache>> FindAsync(Runner? run = null, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows() && run is null) return [];
        run ??= DefaultRunner;
        var found = new List<WslCache>();
        foreach (var distro in ParseRunning(await run(["-l", "--running", "-q"], Encoding.Unicode, ct)))
        {
            var output = await run(["-d", distro, "--exec", "sh", "-c", Script()], Encoding.UTF8, ct);
            if (output is not null) found.AddRange(Parse(distro, output));
        }
        return found.OrderByDescending(c => c.Bytes).ToList();
    }

    private static async Task<string?> RunAsync(IReadOnlyList<string> arguments, Encoding output, CancellationToken ct)
    {
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "wsl.exe");
        if (!File.Exists(exe)) return null;
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = output
        };
        foreach (var a in arguments) start.ArgumentList.Add(a);
        try
        {
            using var process = Process.Start(start);
            if (process is null) return null;
            var text = process.StandardOutput.ReadToEndAsync(ct);
            _ = process.StandardError.ReadToEndAsync(ct);
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timer.CancelAfter(TimeSpan.FromMinutes(2));
            await process.WaitForExitAsync(timer.Token);
            return process.ExitCode == 0 ? await text : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or OperationCanceledException)
        {
            return null;
        }
    }
}
