using DevStorage.Core.Cleanup;

namespace DevStorage.Tests;

/// <summary>
/// Sign-ins and browser profiles are never a cache, whatever rule points at them (checked after a rival's
/// Windows port deleted user data it mistook for caches).
/// </summary>
public sealed class ProfileGuardTests : IDisposable
{
    private readonly string _profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private readonly string _dir;

    public ProfileGuardTests() =>
        _dir = Path.Combine(_profile, "AppData", "Local", "ds-guard-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Theory]
    [InlineData(".ssh")]
    [InlineData(".gnupg")]
    [InlineData(".aws")]
    [InlineData(".azure")]
    public void Key_and_sign_in_folders_are_refused(string name) =>
        Assert.NotNull(CleanupSafety.StructuralRefusal(Path.Combine(_profile, name, "cache")));

    [Fact]
    public void The_kubectl_cache_is_still_a_cache() =>
        Assert.Null(CleanupSafety.StructuralRefusal(Path.Combine(_profile, ".kube", "cache")));

    [Fact]
    public void A_folder_that_is_a_browser_profile_is_refused()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "Login Data"), "");
        var refusal = CleanupSafety.StructuralRefusal(_dir);
        Assert.NotNull(refusal);
        Assert.Contains("browser profile", refusal!.Reason);
    }

    [Fact]
    public void A_browser_engine_cache_with_Local_State_and_Cookies_is_still_a_cache()
    {
        // Teams' EBWebView: Local State and Cookies at the top, passwords (if any) one level down.
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "Local State"), "");
        File.WriteAllText(Path.Combine(_dir, "Cookies"), "");
        Assert.Null(CleanupSafety.StructuralRefusal(_dir));
    }

    [Fact]
    public void A_plain_cache_folder_is_not_refused()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "data_0"), "");
        Assert.Null(CleanupSafety.StructuralRefusal(_dir));
    }
}
