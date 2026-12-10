using DevStorage.Core.Locations;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

public sealed class FolderGuideTests
{
    private static readonly ArtifactLocation[] Locations =
    [
        new("npm-cache", "npm cache", ArtifactCategory.PackageCache, @"%LOCALAPPDATA%\npm-cache", "npm cache clean --force", RegeneratesAutomatically: true),
        new("ollama-models", "Ollama models", ArtifactCategory.AiModels, @"%USERPROFILE%\.ollama\models")
    ];

    private static readonly PathResolver Resolver = new(v => v switch
    {
        "LOCALAPPDATA" => @"C:\Users\pat\AppData\Local",
        "USERPROFILE" => @"C:\Users\pat",
        _ => null
    });

    private static FolderExplanation? Explain(string path) => FolderGuide.Explain(path, Locations, Resolver);

    [Theory]
    [InlineData(@"C:\Users\pat\AppData\Local\npm-cache", "npm cache", FolderVerdict.SafeToClear)]
    [InlineData(@"C:\Users\pat\.ollama\models", "Ollama models", FolderVerdict.UseItsTool)]
    [InlineData(@"C:\Windows", "Windows", FolderVerdict.LeaveAlone)]
    [InlineData(@"C:\Windows\WinSxS", "WinSxS", FolderVerdict.LeaveAlone)]
    [InlineData(@"C:\Windows\Installer", "Installer", FolderVerdict.LeaveAlone)]
    [InlineData(@"C:\Windows\SoftwareDistribution", "SoftwareDistribution", FolderVerdict.UseItsTool)]
    [InlineData(@"C:\Users\pat\AppData\Local\Temp", "Temp", FolderVerdict.UseItsTool)]
    [InlineData(@"C:\$Recycle.Bin", "$Recycle.Bin", FolderVerdict.UseItsTool)]
    [InlineData(@"C:\System Volume Information", "System Volume Information", FolderVerdict.LeaveAlone)]
    [InlineData(@"C:\Program Files (x86)", "Program Files (x86)", FolderVerdict.UseItsTool)]
    [InlineData(@"C:\ProgramData", "ProgramData", FolderVerdict.UseItsTool)]
    [InlineData(@"C:\Users", "Users", FolderVerdict.Yours)]
    [InlineData(@"C:\Users\pat\AppData", "AppData", FolderVerdict.UseItsTool)]
    [InlineData(@"C:\Users\pat\AppData\Roaming", "Roaming", FolderVerdict.UseItsTool)]
    [InlineData(@"C:\Users\pat\AppData\Local\Packages", "Packages", FolderVerdict.UseItsTool)]
    [InlineData(@"C:\Users\pat\Downloads", "Downloads", FolderVerdict.Yours)]
    [InlineData(@"C:\Users\pat\OneDrive - School", "OneDrive - School", FolderVerdict.Yours)]
    [InlineData(@"D:\code\shop\node_modules", "node_modules", FolderVerdict.SafeToClear)]
    [InlineData(@"D:\code\shop\.git", ".git", FolderVerdict.LeaveAlone)]
    [InlineData(@"D:\code\api\__pycache__", "__pycache__", FolderVerdict.SafeToClear)]
    [InlineData(@"D:\code\api\.venv", ".venv", FolderVerdict.UseItsTool)]
    public void Known_folders_are_explained_with_the_right_verdict(string path, string title, FolderVerdict verdict)
    {
        var e = Explain(path);
        Assert.NotNull(e);
        Assert.Equal((title, verdict), (e!.Title, e.Verdict));
        Assert.False(string.IsNullOrWhiteSpace(e.What));
    }

    [Theory]
    [InlineData(@"C:\Users\pat\Documents\Windows")]          // only C:\Windows is Windows itself
    [InlineData(@"D:\Program Files")]                       // a top folder, but on a second drive...
    [InlineData(@"C:\Users\pat\Projects\holiday")]          // unknown: no answer, not a guess
    [InlineData(@"C:\Users\pat\AppData\Local\npm-cache\_cacache")]
    public void Lookalikes_and_unknown_folders_get_no_wrong_answer(string path)
    {
        var e = Explain(path);
        if (path.StartsWith(@"D:\Program Files", StringComparison.Ordinal))
            Assert.Equal(FolderVerdict.UseItsTool, e!.Verdict);   // ...still installed programs on any drive
        else
            Assert.Null(e);
    }

    [Fact]
    public void A_tool_folder_names_the_tool_in_the_words_given()
    {
        var e = FolderGuide.Explain(@"C:\Users\pat\.ollama\models", Locations, Resolver, (f, a) => "T:" + string.Format(f, a));
        Assert.StartsWith("T:Ollama models is removed by the program that made it", e!.What);
    }
}
