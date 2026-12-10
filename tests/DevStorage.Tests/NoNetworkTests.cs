using System.Text.RegularExpressions;

namespace DevStorage.Tests;

/// <summary>
/// The privacy promise, enforced: nothing leaves the machine except the two
/// things a person clicks (checking for updates, reporting a problem). Any new
/// network code anywhere else fails this test, so the promise cannot erode
/// quietly as features are added.
/// </summary>
public sealed class NoNetworkTests
{
    private static readonly Regex NetworkApi = new(
        @"\b(HttpClient|HttpRequestMessage|WebRequest|WebClient|TcpClient|UdpClient|Socket|ClientWebSocket|Dns\.)\b|\bUpdateManager\b|GithubSource",
        RegexOptions.Compiled);

    // The only files allowed to reach the network, each behind a click.
    // LocalModelGuess.cs reaches only Ollama on this PC (127.0.0.1), behind a click; LocalModelGuessTests checks the address.
    // SystemProxy.cs configures the proxy those files use (credentials, a local-only client) and opens no connection itself.
    private static readonly string[] Allowed = ["AppUpdates.cs", "MainViewModel.Updates.cs", "LocalModelGuess.cs", "SystemProxy.cs"];

    [Fact]
    public void Only_the_click_driven_update_and_report_code_touches_the_network()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "DevStorage.Core")))
            root = root.Parent;
        if (root is null) return; // sources not alongside the binaries

        var offenders = Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .Where(f => !Allowed.Contains(Path.GetFileName(f)))
            .Where(f => NetworkApi.IsMatch(File.ReadAllText(f)))
            .Select(Path.GetFileName)
            .ToList();

        Assert.True(offenders.Count == 0,
            "These files use network APIs, breaking the promise that nothing leaves the machine: " +
            string.Join(", ", offenders));
    }
}
