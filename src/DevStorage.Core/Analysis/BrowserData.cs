namespace DevStorage.Core.Analysis;

/// <summary>An installed browser, how much its data takes, and how to open its own clearing screen.</summary>
public sealed record BrowserDataItem(
    string Id,
    string Name,
    long? DataBytes,
    string Program,
    string Arguments,
    string DataFolder);

/// <summary>
/// Browser history, cookies and site data, like CCleaner's browser cleaning,
/// but through each browser's own "Clear browsing data" screen. That screen
/// lets the person choose what to clear and keeps saved passwords unless they
/// tick them, which a tool deleting files could not promise; clearing cookies
/// also signs people out of websites, so it must be their choice.
///
/// Read only here: data sizes come from folder listings (no file is opened).
/// </summary>
public static class BrowserData
{
    private sealed record Known(string Id, string Name, string[] Programs, string DataFolder, string Arguments);

    public static Task<IReadOnlyList<BrowserDataItem>> ReadAsync(CancellationToken ct = default) =>
        Task.Run(() => OperatingSystem.IsWindows()
            ? Read(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                   Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                   Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                   Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ct)
            : (IReadOnlyList<BrowserDataItem>)[], ct);

    /// <summary>Separate from the machine so tests can point it at generated folders.</summary>
    public static IReadOnlyList<BrowserDataItem> Read(
        string programFiles, string programFilesX86, string localAppData, string appData, CancellationToken ct = default)
    {
        Known[] browsers =
        [
            new("chrome", "Google Chrome",
                [Path.Combine(programFiles, @"Google\Chrome\Application\chrome.exe"),
                 Path.Combine(programFilesX86, @"Google\Chrome\Application\chrome.exe"),
                 Path.Combine(localAppData, @"Google\Chrome\Application\chrome.exe")],
                Path.Combine(localAppData, @"Google\Chrome\User Data"), "chrome://settings/clearBrowserData"),
            new("edge", "Microsoft Edge",
                [Path.Combine(programFilesX86, @"Microsoft\Edge\Application\msedge.exe"),
                 Path.Combine(programFiles, @"Microsoft\Edge\Application\msedge.exe")],
                Path.Combine(localAppData, @"Microsoft\Edge\User Data"), "edge://settings/clearBrowserData"),
            new("brave", "Brave",
                [Path.Combine(programFiles, @"BraveSoftware\Brave-Browser\Application\brave.exe"),
                 Path.Combine(localAppData, @"BraveSoftware\Brave-Browser\Application\brave.exe")],
                Path.Combine(localAppData, @"BraveSoftware\Brave-Browser\User Data"), "brave://settings/clearBrowserData"),
            new("firefox", "Mozilla Firefox",
                [Path.Combine(programFiles, @"Mozilla Firefox\firefox.exe"),
                 Path.Combine(programFilesX86, @"Mozilla Firefox\firefox.exe")],
                Path.Combine(appData, @"Mozilla\Firefox\Profiles"), "about:preferences#privacy"),
            new("opera", "Opera",
                [Path.Combine(localAppData, @"Programs\Opera\opera.exe")],
                Path.Combine(appData, @"Opera Software\Opera Stable"), "opera://settings/clearBrowserData")
        ];

        var found = new List<BrowserDataItem>();
        foreach (var b in browsers)
        {
            ct.ThrowIfCancellationRequested();
            var program = b.Programs.FirstOrDefault(File.Exists);
            if (program is null) continue;

            long? bytes = null;
            if (Directory.Exists(b.DataFolder))
            {
                var tree = Scanning.FolderTreeBuilder.Build(b.DataFolder, null, ct);
                bytes = tree.Root.Denied ? null : tree.Root.Bytes;
            }

            found.Add(new BrowserDataItem(b.Id, b.Name, bytes, program, b.Arguments, b.DataFolder));
        }

        return found.OrderByDescending(f => f.DataBytes ?? 0).ToList();
    }
}
