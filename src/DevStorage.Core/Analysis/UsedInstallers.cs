using System.Text.RegularExpressions;

namespace DevStorage.Core.Analysis;

/// <summary>An installer in Downloads for a program that is already installed.</summary>
public sealed record UsedInstaller(string Path, long Bytes, DateTime LastWriteUtc, string AppName);

/// <summary>
/// Installers left in Downloads after the program was installed: "Zoom's
/// installer, 1.2 GB, is still in Downloads; Zoom is installed."
///
/// The match is by name and deliberately strict, because a wrong match tells
/// someone a file is not needed when it may be. The installer's own leading
/// word (after dropping "setup", versions and the like) must be a word of the
/// installed program's name, and vendor words never count alone, so
/// "GoogleDriveSetup.exe" is not taken for Google Chrome. A few well-known
/// installers whose file names do not contain the program's name are listed.
///
/// Reading only: names and sizes, no file contents. Nothing is removed; the
/// window shows the file so the person decides.
/// </summary>
public static class UsedInstallers
{
    public const long DefaultMinimumBytes = 5L * 1024 * 1024;

    private static readonly string[] Extensions = [".exe", ".msi", ".msix", ".msixbundle", ".appx", ".appxbundle"];

    /// <summary>Words that say nothing about which program it is.</summary>
    private static readonly HashSet<string> Filler = new(StringComparer.OrdinalIgnoreCase)
    {
        "setup", "installer", "install", "full", "offline", "online", "web", "user", "system", "x64", "x86", "amd64",
        "arm64", "win", "win32", "win64", "windows", "64bit", "32bit", "bit", "release", "stable", "latest", "update",
        "client", "desktop", "app", "the", "for", "and", "msi", "exe", "en", "us", "lite", "portable"
    };

    /// <summary>Vendor words: never enough alone, since one vendor makes many programs.</summary>
    private static readonly HashSet<string> Vendors = new(StringComparer.OrdinalIgnoreCase)
    {
        "google", "microsoft", "ms", "adobe", "apple", "mozilla", "oracle", "intel", "nvidia", "amd", "hp", "dell",
        "lenovo", "asus", "acer", "msi", "jetbrains", "autodesk", "corel", "logitech", "realtek", "epic", "valve"
    };

    /// <summary>Installers whose file name does not hold the program's name: leading word to a word of the name.</summary>
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["vscode"] = "visual studio code",
        ["vscodeusersetup"] = "visual studio code",
        ["vscodesetup"] = "visual studio code",
        ["node"] = "node.js",
        ["teams"] = "teams",
        ["msteams"] = "teams",
        ["steamsetup"] = "steam",
        ["firefox"] = "firefox",
        ["vlc"] = "vlc",
        ["npp"] = "notepad++",
        ["7z"] = "7-zip",
        ["dockerdesktop"] = "docker desktop",
        ["onedrivesetup"] = "onedrive"
    };

    public static IReadOnlyList<UsedInstaller> Find(string downloadsFolder, IReadOnlyList<InstalledApp> installed,
        long minimumBytes = DefaultMinimumBytes)
    {
        var found = new List<UsedInstaller>();
        if (!Directory.Exists(downloadsFolder) || installed.Count == 0) return found;

        IEnumerable<FileInfo> files;
        try
        {
            // Top level only, as browsers save there; sub-folders are the person's own.
            files = new DirectoryInfo(downloadsFolder).EnumerateFiles("*", new EnumerationOptions
            {
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline
            }).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return found;
        }

        foreach (var file in files)
        {
            if (file.Length < minimumBytes) continue;
            if (!Extensions.Any(e => file.Name.EndsWith(e, StringComparison.OrdinalIgnoreCase))) continue;
            if (Match(file.Name, installed) is { } app)
                found.Add(new UsedInstaller(file.FullName, file.Length, file.LastWriteTimeUtc, app.Name));
        }

        return found.OrderByDescending(f => f.Bytes).ToList();
    }

    /// <summary>The installed program an installer file name is for, or null when not certain.</summary>
    public static InstalledApp? Match(string fileName, IReadOnlyList<InstalledApp> installed)
    {
        var words = InstallerWords(Path.GetFileNameWithoutExtension(fileName));
        var lead = words.FirstOrDefault(w => !Vendors.Contains(w));
        if (lead is null) return null;

        // "7z2301": the version stuck to the name.
        var bare = Regex.Replace(lead, @"\d+$", "");
        var wanted = Aliases.TryGetValue(lead, out var alias) ? alias
            : bare.Length >= 2 && Aliases.TryGetValue(bare, out var bareAlias) ? bareAlias
            : lead;
        var candidates = installed.Where(a => NameHas(a.Name, wanted)).ToList();

        // Two programs that both fit (Python 3.11 and 3.12) is still "installed";
        // name the one installed most recently.
        return candidates.OrderByDescending(a => a.InstalledOn ?? DateTime.MinValue).FirstOrDefault();
    }

    /// <summary>The installed name holds this word (or phrase) as whole words.</summary>
    private static bool NameHas(string appName, string wanted)
    {
        var name = " " + Regex.Replace(appName.ToLowerInvariant(), @"[^a-z0-9.+\-]+", " ") + " ";
        return name.Contains(" " + wanted.ToLowerInvariant() + " ", StringComparison.Ordinal);
    }

    /// <summary>"ZoomInstallerFull-6.1.0_x64" to ["zoom"]; versions, filler and single letters dropped.</summary>
    internal static List<string> InstallerWords(string name)
    {
        // Split camel case (ChromeSetup), then on anything that is not a letter or digit.
        var spaced = Regex.Replace(name, @"(?<=[a-z])(?=[A-Z])", " ");
        return Regex.Split(spaced, @"[^A-Za-z0-9+]+")
            .Select(w => w.ToLowerInvariant())
            .Where(w => w.Length >= 2 && !Filler.Contains(w) && !Regex.IsMatch(w, @"^v?\d+$"))
            .ToList();
    }
}
