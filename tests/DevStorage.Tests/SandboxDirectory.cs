namespace DevStorage.Tests;

/// <summary>
/// A throwaway directory created under the OS temp path, deleted on Dispose.
///
/// SAFETY: every test in this suite writes only inside an instance of this type
/// and deletes only what it created. No test ever touches a real user directory,
/// and nothing outside the sandbox root is ever removed.
/// </summary>
public sealed class SandboxDirectory : IDisposable
{
    public string Root { get; }

    public SandboxDirectory()
    {
        Root = Path.Combine(Path.GetTempPath(), "DevStorage.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    /// <summary>Makes every file in the sandbox look written this long ago (for rules that skip recently used folders).</summary>
    public void AgeAll(TimeSpan age)
    {
        foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow - age);
    }

    public string CreateFile(string relativePath, int sizeBytes)
    {
        var full = Path.Combine(Root, relativePath);
        Guard(full);

        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, new byte[sizeBytes]);
        return full;
    }

    public string CreateDirectory(string relativePath)
    {
        var full = Path.Combine(Root, relativePath);
        Guard(full);

        Directory.CreateDirectory(full);
        return full;
    }

    /// <summary>Refuses to operate on anything that escaped the sandbox root.</summary>
    private void Guard(string fullPath)
    {
        var resolved = Path.GetFullPath(fullPath);
        var root = Path.GetFullPath(Root) + Path.DirectorySeparatorChar;

        if (!resolved.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Refusing to touch path outside sandbox: {resolved}");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root)) DevStorage.Core.Cleanup.SafeTreeDelete.Delete(Root);
        }
        catch (IOException)
        {
            // A locked file in a temp dir is not worth failing a test run over.
        }
    }
}
