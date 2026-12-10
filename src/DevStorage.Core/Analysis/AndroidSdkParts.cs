using DevStorage.Core.Scanning;

namespace DevStorage.Core.Analysis;

/// <summary>One installed Android SDK package: an emulator system image, an NDK, a platform or build tools.</summary>
public sealed record AndroidSdkPart(string Kind, string Name, string Package, string Path, long Bytes, bool Newest)
{
    /// <summary>The SDK's own command for removing it (Android Studio's SDK Manager does the same).</summary>
    public string RemoveCommand => $"sdkmanager --uninstall \"{Package}\"";
}

/// <summary>
/// The Android SDK grows by whole packages: every emulator system image (2-8 GB), NDK (about 2 GB),
/// platform and build-tools version stays until removed. The whole SDK is one row elsewhere; this
/// lists its parts so the old ones can be removed with sdkmanager, the newest of each kind marked.
/// Report only: nothing is removed here, and a project can download any of them again.
/// </summary>
public static class AndroidSdkParts
{
    public static string DefaultRoot =>
        Environment.GetEnvironmentVariable("ANDROID_HOME") is { Length: > 0 } home ? home
        : Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT") is { Length: > 0 } root ? root
        : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk");

    /// <summary>The packages found under an SDK folder, from folder names only.</summary>
    public static IReadOnlyList<(string Kind, string Name, string Package, string Path)> Find(string sdk)
    {
        var found = new List<(string, string, string, string)>();
        foreach (var api in Dirs(System.IO.Path.Combine(sdk, "system-images")))
            foreach (var tag in Dirs(api))
                foreach (var abi in Dirs(tag))
                {
                    string a = Name(api), t = Name(tag), b = Name(abi);
                    found.Add(("Emulator system image", $"{a} {t} {b}", $"system-images;{a};{t};{b}", abi));
                }
        foreach (var ndk in Dirs(System.IO.Path.Combine(sdk, "ndk")))
            found.Add(("NDK", Name(ndk), $"ndk;{Name(ndk)}", ndk));
        foreach (var platform in Dirs(System.IO.Path.Combine(sdk, "platforms")))
            found.Add(("Platform", Name(platform), $"platforms;{Name(platform)}", platform));
        foreach (var tools in Dirs(System.IO.Path.Combine(sdk, "build-tools")))
            found.Add(("Build tools", Name(tools), $"build-tools;{Name(tools)}", tools));
        return found;
    }

    /// <summary>Marks the newest of each kind (for system images, the highest API level). Pure, for tests.</summary>
    public static IReadOnlyList<AndroidSdkPart> Rank(IEnumerable<(string Kind, string Name, string Package, string Path, long Bytes)> parts) =>
        parts.GroupBy(p => p.Kind).SelectMany(g =>
        {
            var newest = g.Max(p => Key(p.Name));
            return g.Select(p => new AndroidSdkPart(p.Kind, p.Name, p.Package, p.Path, p.Bytes, Key(p.Name).Equals(newest)));
        }).OrderByDescending(p => p.Bytes).ToList();

    public static async Task<IReadOnlyList<AndroidSdkPart>> ListAsync(string? sdk = null, CancellationToken ct = default)
    {
        sdk ??= DefaultRoot;
        if (!Directory.Exists(sdk)) return [];
        var sizer = new DirectorySizer();
        var measured = new List<(string, string, string, string, long)>();
        foreach (var (kind, name, package, path) in Find(sdk))
            measured.Add((kind, name, package, path, (await sizer.MeasureAsync(path, ct)).SizeBytes));
        return Rank(measured);
    }

    /// <summary>"android-34 google_apis x86_64" → 34; "26.1.10909125" → 26.1.10909125.</summary>
    private static Version Key(string name)
    {
        var digits = new string(name.SkipWhile(c => !char.IsDigit(c)).TakeWhile(c => char.IsDigit(c) || c == '.').ToArray()).Trim('.');
        return Version.TryParse(digits.Contains('.') ? digits : digits + ".0", out var v) ? v : new Version(0, 0);
    }

    private static string Name(string path) => System.IO.Path.GetFileName(path);

    private static IEnumerable<string> Dirs(string path)
    {
        try
        {
            return Directory.Exists(path)
                ? new DirectoryInfo(path).EnumerateDirectories().Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0).Select(d => d.FullName).ToList()
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
