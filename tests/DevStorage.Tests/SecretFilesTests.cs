using DevStorage.Core.Engine;

namespace DevStorage.Tests;

/// <summary>Keys and credential files are never removed, whatever rule found them (gap check 2026-10-16).</summary>
public class SecretFilesTests
{
    [Theory]
    [InlineData(@"C:\Users\me\.ssh\id_ed25519", true)]
    [InlineData(@"C:\Users\me\.aws", true)]
    [InlineData(@"C:\work\app\.env", true)]
    [InlineData(@"C:\work\app\.env.local", true)]
    [InlineData(@"C:\work\certs\server.pem", true)]
    [InlineData(@"C:\Users\me\vault.kdbx", true)]
    [InlineData(@"C:\Users\me\AppData\Local\Temp\old.tmp", false)]
    [InlineData(@"C:\Users\me\environment.txt", false)]
    public void Secret_paths_are_recognised(string path, bool secret) =>
        Assert.Equal(secret, SecretFiles.IsSecretPath(path));

    [Fact]
    public void A_leftover_folder_holding_a_key_stays()
    {
        var root = Directory.CreateTempSubdirectory("sw-secret").FullName;
        try
        {
            var appData = Path.Combine(root, "AppData");
            var leftover = Path.Combine(appData, "OldVendorTool");
            Directory.CreateDirectory(Path.Combine(leftover, "config"));
            File.WriteAllText(Path.Combine(leftover, "config", "deploy.pem"), "-----BEGIN-----");
            File.SetLastWriteTimeUtc(Path.Combine(leftover, "config", "deploy.pem"), DateTime.UtcNow.AddYears(-1));
            var rules = new RemovalRules { LeftoverRoots = [appData] };
            var step = Removals.AppLeftoverAt(leftover, 1, "OldVendorTool");

            var verdict = rules.Check(step, DateTime.UtcNow)!;

            Assert.False(verdict.CanDelete);
            Assert.Contains("deploy.pem", verdict.Reason);
        }
        finally { Directory.Delete(root, true); }
    }
}
