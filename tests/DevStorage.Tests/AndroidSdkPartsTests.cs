using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class AndroidSdkPartsTests : IDisposable
{
    private readonly string _sdk = Path.Combine(Path.GetTempPath(), "sdk-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(_sdk, recursive: true);

    private void Make(string relative) => Directory.CreateDirectory(Path.Combine(_sdk, relative));

    [Fact]
    public void Finds_each_package_with_its_sdkmanager_id()
    {
        Make(@"system-images\android-34\google_apis\x86_64");
        Make(@"ndk\26.1.10909125");
        Make(@"platforms\android-34");
        Make(@"build-tools\34.0.0");

        var found = AndroidSdkParts.Find(_sdk).Select(p => p.Package).ToList();

        Assert.Contains("system-images;android-34;google_apis;x86_64", found);
        Assert.Contains("ndk;26.1.10909125", found);
        Assert.Contains("platforms;android-34", found);
        Assert.Contains("build-tools;34.0.0", found);
    }

    [Fact]
    public void The_newest_of_each_kind_is_marked_and_the_command_removes_the_exact_package()
    {
        Make("x");
        var ranked = AndroidSdkParts.Rank(
        [
            ("NDK", "25.2.9519653", "ndk;25.2.9519653", "a", 2L),
            ("NDK", "26.1.10909125", "ndk;26.1.10909125", "b", 2L),
            ("Emulator system image", "android-33 google_apis x86_64", "system-images;android-33;google_apis;x86_64", "c", 5L),
            ("Emulator system image", "android-35 google_apis x86_64", "system-images;android-35;google_apis;x86_64", "d", 5L),
        ]);

        Assert.True(ranked.Single(p => p.Name == "26.1.10909125").Newest);
        Assert.False(ranked.Single(p => p.Name == "25.2.9519653").Newest);
        Assert.True(ranked.Single(p => p.Name.StartsWith("android-35")).Newest);
        Assert.Equal("sdkmanager --uninstall \"ndk;25.2.9519653\"", ranked.Single(p => p.Name == "25.2.9519653").RemoveCommand);
    }
}
