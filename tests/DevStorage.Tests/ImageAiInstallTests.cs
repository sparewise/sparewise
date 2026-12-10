using DevStorage.Core.Cleanup;
using DevStorage.Core.Locations;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

public sealed class ImageAiInstallTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "imgai-" + Guid.NewGuid().ToString("N"));

    public ImageAiInstallTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string Make(string relative, string[] dirs, string[] files)
    {
        var folder = Path.Combine(_root, relative);
        foreach (var d in dirs) Directory.CreateDirectory(Path.Combine(folder, d));
        foreach (var f in files) File.WriteAllText(Path.Combine(folder, f), "");
        return folder;
    }

    private IReadOnlyList<ArtifactLocation> Find() => new ImageAiInstallProvider([_root]).GetLocations();

    [Fact]
    public void Finds_a_portable_ComfyUI_two_levels_down()
    {
        var comfy = Make(@"ComfyUI_windows_portable\ComfyUI", ["comfy", "models"], ["main.py"]);
        var hit = Assert.Single(Find());
        Assert.Equal(Path.Combine(comfy, "models"), hit.PathTemplate);
        Assert.StartsWith("ComfyUI models", hit.DisplayName);
        Assert.Equal(ArtifactCategory.AiModels, hit.Category);
        Assert.False(hit.RegeneratesAutomatically);
    }

    [Fact]
    public void Finds_text_generation_webui_models_in_user_data()
    {
        var tg = Make("text-generation-webui", ["modules", @"user_data\models"], ["server.py"]);
        var hit = Assert.Single(Find());
        Assert.Equal(Path.Combine(tg, "user_data", "models"), hit.PathTemplate);
        Assert.StartsWith("text-generation-webui models", hit.DisplayName);
    }

    [Fact]
    public void Tells_Forge_from_the_original_WebUI()
    {
        Make("forge", ["modules", "modules_forge", "models"], ["webui.py"]);
        Make("a1111", ["modules", "models"], ["webui.py"]);
        var names = Find().Select(l => l.DisplayName).OrderBy(n => n).ToList();
        Assert.Contains(names, n => n.StartsWith("Forge models"));
        Assert.Contains(names, n => n.StartsWith("Stable Diffusion WebUI models"));
    }

    [Fact]
    public void A_folder_named_like_a_tool_without_its_files_is_not_reported()
    {
        Make("ComfyUI", ["models"], []);
        Make("stable-diffusion-webui", ["models"], []);
        Assert.Empty(Find());
    }

    [Fact]
    public void Models_are_explained_routed_and_never_offered()
    {
        Make("tools", ["models"], ["invokeai.yaml"]);
        var hit = Assert.Single(Find());
        Assert.Contains("InvokeAI", PlainLanguage.For(hit.Id));
        Assert.Contains("InvokeAI", UninstallRoutes.For(hit.Id));
        Assert.NotEqual(CleanupEligibility.Eligible, CleanupSafety.Evaluate(hit, hit.PathTemplate).Eligibility);
    }
}
