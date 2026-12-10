namespace DevStorage.Core.Scanning;

/// <summary>
/// Files whose content lives in the cloud (OneDrive and other "files on demand"
/// providers). Opening one for reading makes Windows download it, so anything
/// that reads file contents must skip them.
/// </summary>
public static class CloudPlaceholder
{
    private const FileAttributes RecallOnOpen = (FileAttributes)0x00040000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

    public const FileAttributes Attributes = FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess;

    public static bool IsCloudOnly(FileAttributes attributes) => (attributes & Attributes) != 0;
}
