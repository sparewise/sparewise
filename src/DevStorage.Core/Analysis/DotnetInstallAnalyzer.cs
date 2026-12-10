using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

/// <summary>One installed .NET SDK or runtime band.</summary>
public sealed record DotnetInstall
{
    public required string Component { get; init; }
    public required string Version { get; init; }
    public required string Path { get; init; }
    public required long SizeBytes { get; init; }

    /// <summary>True when a higher patch of the same major.minor is also installed.</summary>
    public required bool Superseded { get; init; }
}

public sealed record DotnetInstallReport
{
    public required IReadOnlyList<DotnetInstall> Installs { get; init; }

    public long TotalBytes => Installs.Sum(i => i.SizeBytes);

    /// <summary>
    /// What older patches occupy. Not a recommendation to remove them: a project
    /// pinned by global.json can require an exact patch.
    /// </summary>
    public long SupersededBytes => Installs.Where(i => i.Superseded).Sum(i => i.SizeBytes);

    /// <summary>
    /// Never a raw delete. On Windows and macOS the SDKs are tracked by an
    /// installer, and removing a folder by hand leaves the machine believing it
    /// is still there, which breaks later installs and repairs; the official
    /// uninstall tool exists for exactly those two. Linux has no such tool:
    /// there the package manager that installed a version removes it.
    /// </summary>
    public static string UninstallGuidance => OperatingSystem.IsLinux()
        ? "Remove old versions with the package manager that installed them, " +
          "for example: apt list --installed 'dotnet*', then: sudo apt remove <package>"
        : "dotnet-core-uninstall list   (from https://github.com/dotnet/cli-lab/releases)";
}

/// <summary>
/// Finds .NET SDKs and runtimes that accumulate but never leave.
///
/// Every Visual Studio update brings another SDK, and nothing removes the old
/// one. Each is a few hundred megabytes, so a machine that has been through a
/// couple of years of updates is carrying several gigabytes of versions nothing
/// builds against any more.
///
/// It reports and never recommends. An older patch can be required by a
/// project's global.json, and this tool cannot see every repository on the
/// machine, so "superseded" here means only that a higher patch of the same
/// band exists, not that anything is safe to remove.
/// </summary>
public sealed class DotnetInstallAnalyzer
{
    private static readonly string[] Components =
    [
        "sdk",
        @"shared\Microsoft.NETCore.App",
        @"shared\Microsoft.AspNetCore.App",
        @"shared\Microsoft.WindowsDesktop.App"
    ];

    private readonly IDirectorySizer _sizer;

    public DotnetInstallAnalyzer(IDirectorySizer? sizer = null) =>
        _sizer = sizer ?? new DirectorySizer();

    /// <summary>Machine-wide and per-user install roots for this system.</summary>
    public static IReadOnlyList<string> DefaultRoots
    {
        get
        {
            if (OperatingSystem.IsWindows())
            {
                return
                [
                    System.IO.Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet"),
                    System.IO.Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "Microsoft", "dotnet")
                ];
            }

            // "Program Files" has no meaning here and resolves to an empty
            // string, which made the old root a relative "dotnet" folder in
            // whatever directory the tool was started from.
            var perUser = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet");

            return OperatingSystem.IsMacOS()
                ? ["/usr/local/share/dotnet", perUser]
                // Distribution packages use /usr/lib/dotnet, Microsoft's own
                // packages /usr/share/dotnet, and dotnet-install.sh ~/.dotnet.
                : ["/usr/lib/dotnet", "/usr/share/dotnet", perUser];
        }
    }

    public async Task<DotnetInstallReport> AnalyseAsync(
        IReadOnlyList<string>? roots = null, CancellationToken ct = default)
    {
        var found = new List<DotnetInstall>();

        foreach (var root in (roots ?? DefaultRoots).Where(Directory.Exists))
        {
            foreach (var component in Components)
            {
                ct.ThrowIfCancellationRequested();

                // The names are written with backslashes for display.
                var componentPath = System.IO.Path.Combine(
                    root, component.Replace('\\', System.IO.Path.DirectorySeparatorChar));
                if (!Directory.Exists(componentPath)) continue;

                List<string> versions;

                try
                {
                    versions = Directory.EnumerateDirectories(componentPath).ToList();
                }
                catch (Exception ex) when (IsExpected(ex))
                {
                    continue;
                }

                foreach (var versionPath in versions)
                {
                    ct.ThrowIfCancellationRequested();

                    var size = await _sizer.MeasureAsync(versionPath, ct).ConfigureAwait(false);
                    if (size.SizeBytes == 0) continue;

                    found.Add(new DotnetInstall
                    {
                        Component = component,
                        Version = System.IO.Path.GetFileName(versionPath),
                        Path = versionPath,
                        SizeBytes = size.SizeBytes,
                        Superseded = false
                    });
                }
            }
        }

        return new DotnetInstallReport { Installs = MarkSuperseded(found) };
    }

    /// <summary>
    /// An install is superseded when the same component holds a higher patch of
    /// the same major.minor. Comparison is numeric per part, because 9.0.10
    /// sorts below 9.0.9 as text.
    /// </summary>
    public static IReadOnlyList<DotnetInstall> MarkSuperseded(IReadOnlyList<DotnetInstall> installs) =>
        installs
            .GroupBy(i => (i.Component, Band(i.Version)))
            .SelectMany(group =>
            {
                var highest = group.Max(i => Order(i.Version));

                return group.Select(i => i with { Superseded = Order(i.Version) < highest });
            })
            .OrderByDescending(i => i.SizeBytes)
            .ToList();

    /// <summary>"9.0.300" becomes "9.0". Previews keep their suffix out of it.</summary>
    private static string Band(string version)
    {
        var parts = version.Split('.');
        return parts.Length >= 2 ? $"{parts[0]}.{parts[1]}" : version;
    }

    /// <summary>Sortable numeric key, so 9.0.10 ranks above 9.0.9.</summary>
    private static long Order(string version)
    {
        var numeric = version.Split('-')[0].Split('.');
        long order = 0;

        foreach (var part in numeric.Take(4))
        {
            order *= 100_000;
            order += long.TryParse(part, out var value) ? value : 0;
        }

        // A preview always ranks below the release of the same numbers.
        return version.Contains('-', StringComparison.Ordinal) ? order - 1 : order;
    }

    private static bool IsExpected(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException;
}
