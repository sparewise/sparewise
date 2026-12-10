using System.Runtime.CompilerServices;

namespace DevStorage.Tests;

/// <summary>
/// The whole test run keeps the tool's own files (audit log, undo window, plans, history) in a
/// throwaway folder, so a test can never write into the real data folder of the person running it.
/// </summary>
internal static class TestDataFolder
{
    [ModuleInitializer]
    internal static void Redirect()
    {
        var folder = Path.Combine(Path.GetTempPath(), "DevStorage.Tests.Data", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        Environment.SetEnvironmentVariable("DEVSTORAGE_DATA_DIR", folder);
    }
}
