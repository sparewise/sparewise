using DevStorage.Core.Cleanup;
using DevStorage.Core.Engine;

namespace DevStorage.Tests;

/// <summary>Remove on an AI model: only one model's own folder, exactly where its tool keeps it.</summary>
public sealed class ModelRemovalRuleTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "modelrule-" + Guid.NewGuid().ToString("N"));
    private readonly RemovalRules _rules;

    public ModelRemovalRuleTests()
    {
        Directory.CreateDirectory(_root);
        _rules = new RemovalRules { HuggingFaceHub = Path.Combine(_root, "hub"), LmStudioRoots = [Path.Combine(_root, "lms")] };
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string Folder(string relative, params string[] files)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(path);
        foreach (var f in files) File.WriteAllText(Path.Combine(path, f), "x");
        return path;
    }

    private CleanupEligibility Verdict(string path) =>
        _rules.Check(Removals.ModelFolderAt(path, 1, "m"), DateTime.UtcNow)!.Eligibility;

    [Fact]
    public void One_Hugging_Face_model_folder_may_go()
        => Assert.Equal(CleanupEligibility.Eligible, Verdict(Folder(@"hub\models--org--name", "a.bin")));

    [Fact]
    public void One_LM_Studio_model_folder_may_go()
        => Assert.Equal(CleanupEligibility.Eligible, Verdict(Folder(@"lms\publisher\model", "w.gguf")));

    [Fact]
    public void The_hub_itself_a_publisher_or_another_folder_never_goes()
    {
        Folder(@"hub\models--org--name", "a.bin");
        Folder(@"lms\publisher\model", "w.gguf");
        Assert.Equal(CleanupEligibility.Refused, Verdict(Path.Combine(_root, "hub")));
        Assert.Equal(CleanupEligibility.Refused, Verdict(Path.Combine(_root, @"lms\publisher")));
        Assert.Equal(CleanupEligibility.Refused, Verdict(Folder(@"hub\datasets--x", "d.bin")));
        Assert.Equal(CleanupEligibility.Refused, Verdict(Folder(@"Documents\models--looks-like", "a.bin")));
        Assert.Equal(CleanupEligibility.Refused, Verdict(Folder(@"lms\publisher\notes", "readme.txt")));
    }
}
