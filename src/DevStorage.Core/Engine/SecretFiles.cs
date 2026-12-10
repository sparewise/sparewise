namespace DevStorage.Core.Engine;

/// <summary>
/// Keys, certificates, password vaults and credential files: never a cleanup target, whatever the rule that
/// found them. None of today's rules aims at one; this makes sure a future rule cannot by accident. A step is
/// refused when its path is such a file, sits inside such a folder, or (for a folder) holds one near the top.
/// </summary>
public static class SecretFiles
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pem", ".key", ".pfx", ".p12", ".ppk", ".kdbx", ".keystore", ".jks", ".gpg", ".asc", ".ovpn"
    };

    private static readonly HashSet<string> Names = new(StringComparer.OrdinalIgnoreCase)
    {
        ".env", ".netrc", "_netrc", ".npmrc", ".pypirc", ".git-credentials", ".htpasswd", ".dockercfg",
        "id_rsa", "id_dsa", "id_ecdsa", "id_ed25519", "id_ecdsa_sk", "id_ed25519_sk", "credentials", "credentials.json"
    };

    private static readonly HashSet<string> Folders = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ssh", ".gnupg", ".aws", ".azure", ".kube", ".docker", ".gcp", ".vault", ".password-store"
    };

    /// <summary>True for a file name that holds a secret: ".env", ".env.local", "id_ed25519", "server.pem".</summary>
    public static bool IsSecretName(string fileName) =>
        Names.Contains(fileName) || Extensions.Contains(Path.GetExtension(fileName)) ||
        fileName.StartsWith(".env.", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when the path is a secret file, a secrets folder, or inside one.</summary>
    public static bool IsSecretPath(string path)
    {
        var parts = path.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Any(Folders.Contains)) return true;
        return parts.Length > 0 && IsSecretName(parts[^1]);
    }

    /// <summary>The first secret file found in the folder's top two levels, or null. Links are not followed.</summary>
    public static string? FindInFolder(string folder)
    {
        if (!Directory.Exists(folder)) return null;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, MaxRecursionDepth = 1, IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        foreach (var entry in Directory.EnumerateFileSystemEntries(folder, "*", options))
        {
            var name = Path.GetFileName(entry);
            if (Folders.Contains(name) || (File.Exists(entry) && IsSecretName(name))) return entry;
        }
        return null;
    }
}
