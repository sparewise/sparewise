using DevStorage.Core.Cleanup;
using DevStorage.Core.Models;
using DevStorage.Core.Scanning;

namespace DevStorage.Tests;

/// <summary>Unity's Library and Unreal's Intermediate and DerivedDataCache: offered only beside their engine's project file.</summary>
public sealed class GameEngineArtifactTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "engine-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private string Folder(params string[] parts)
    {
        var path = Path.Combine([_root, .. parts]);
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path, "x.bin"), "x");
        return path;
    }

    private static CleanupVerdict Verdict(string path) =>
        CleanupSafety.Evaluate(new ProjectArtifact { ProjectPath = Path.GetDirectoryName(path)!, ArtifactPath = path, ArtifactKind = Path.GetFileName(path) });

    [Fact]
    public void Unity_Library_is_offered_beside_the_project_version_file()
    {
        var library = Folder("game", "Library");
        File.WriteAllText(Path.Combine(Folder("game", "ProjectSettings"), "ProjectVersion.txt"), "m_EditorVersion: 6000.0.1f1");
        Assert.True(ProjectScanner.IsArtifact(library, Path.Combine(_root, "game")));
        Assert.True(Verdict(library).CanDelete);
    }

    [Fact]
    public void A_folder_someone_called_Library_is_never_offered()
    {
        var library = Folder("books", "Library");
        Assert.False(ProjectScanner.IsArtifact(library, Path.Combine(_root, "books")));
        Assert.False(Verdict(library).CanDelete);
    }

    [Fact]
    public void Unity_open_in_the_editor_is_refused()
    {
        var library = Folder("game", "Library");
        File.WriteAllText(Path.Combine(Folder("game", "ProjectSettings"), "ProjectVersion.txt"), "v");
        File.WriteAllText(Path.Combine(Folder("game", "Temp"), "UnityLockfile"), "");
        Assert.Equal(CleanupEligibility.Refused, Verdict(library).Eligibility);
    }

    [Fact]
    public void Unreal_build_folders_need_the_uproject_file()
    {
        var intermediate = Folder("shooter", "Intermediate");
        var ddc = Folder("shooter", "DerivedDataCache");
        Assert.False(Verdict(intermediate).CanDelete);
        File.WriteAllText(Path.Combine(_root, "shooter", "Shooter.uproject"), "{}");
        Assert.True(Verdict(intermediate).CanDelete);
        Assert.True(Verdict(ddc).CanDelete);
        Assert.False(Verdict(Folder("shooter", "Saved")).CanDelete);   // autosaves and settings stay
    }
}
