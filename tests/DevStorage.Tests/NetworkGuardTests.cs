using System.Text.RegularExpressions;
using Xunit;

namespace DevStorage.Tests;

/// <summary>
/// "Local only" as a checked property, not a claim. Sparewise goes online in exactly these places,
/// each started by the person (or a permitted agent): the Updates button (GitHub releases), app
/// updates (winget), and putting back an npm tool (npm's registry). Report a problem only opens the
/// browser. Any other network code fails this test; SECURITY.md lists the same places.
/// </summary>
public sealed class NetworkGuardTests
{
    private static string Src()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "src", "DevStorage.Core"))) return Path.Combine(dir.FullName, "src");
        throw new DirectoryNotFoundException("src");
    }

    private static List<string> FilesMatching(string pattern) =>
        Directory.EnumerateFiles(Src(), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(f => Regex.IsMatch(File.ReadAllText(f), pattern))
            .Select(f => Path.GetRelativePath(Src(), f).Replace('\\', '/'))
            .Order().ToList();

    [Fact]
    public void Network_code_exists_only_in_the_update_check()
    {
        var files = FilesMatching(@"\b(HttpClient|HttpWebRequest|WebRequest\.Create|WebClient|TcpClient|UdpClient|new\s+Socket\b|Dns\.|ClientWebSocket|GithubSource|UpdateManager)\b");
        // The local AI guess talks only to Ollama on this PC (127.0.0.1); LocalModelGuessTests holds it to that.
        // SystemProxy.cs only configures the process-wide proxy (credentials, a local-only client); it opens no connection.
        Assert.Equal(["DevStorage.App/AppUpdates.cs", "DevStorage.Core/Analysis/LocalModelGuess.cs", "DevStorage.Core/SystemProxy.cs"], files);
    }

    [Fact]
    public void Winget_is_started_only_by_app_updates_and_npm_install_only_for_npm_tools()
    {
        Assert.Equal(["DevStorage.Core/Analysis/AppUpdates.cs"], FilesMatching("\"winget\""));
        // Advice text may mention npm install; only code that runs it (through npm's shell arguments) counts.
        var runners = FilesMatching(@"ShellArgs\(\s*""npm install");
        Assert.NotEmpty(runners);   // the pattern still finds the real one
        Assert.All(runners, f =>
            Assert.Contains(f, new[] { "DevStorage.Core/Analysis/NpmGlobals.cs", "DevStorage.Core/Engine/SystemActions.cs", "DevStorage.App/ViewModels/MainViewModel.Npm.cs" }));
    }
}
