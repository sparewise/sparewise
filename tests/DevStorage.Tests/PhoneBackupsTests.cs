using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

public sealed class PhoneBackupsTests
{
    private const string Plist = """
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
            <key>Build Version</key><string>20F66</string>
            <key>Device Name</key><string>Pat's iPhone</string>
            <key>Last Backup Date</key><date>2023-05-01T10:00:00Z</date>
            <key>Product Type</key><string>iPhone14,2</string>
        </dict>
        </plist>
        """;

    [Fact]
    public void Each_backup_is_listed_with_its_device_date_and_size_largest_first_and_nothing_changes()
    {
        using var s = new SandboxDirectory();
        var classic = Path.Combine(s.Root, "Roaming", "Apple Computer", "MobileSync", "Backup");
        var store = Path.Combine(s.Root, "Profile", "Apple", "MobileSync", "Backup");
        s.CreateFile("Roaming/Apple Computer/MobileSync/Backup/00008101-AAA/ab/abcdef", 5_000);
        File.WriteAllText(Path.Combine(classic, "00008101-AAA", "Info.plist"), Plist);
        s.CreateFile("Profile/Apple/MobileSync/Backup/00008030-BBB/cd/cdef01", 9_000);
        File.WriteAllText(Path.Combine(store, "00008030-BBB", "Info.plist"), "bplist00 binary, unreadable here");
        var before = Directory.GetFiles(s.Root, "*", SearchOption.AllDirectories).Length;

        var found = PhoneBackups.Find([classic, store, Path.Combine(s.Root, "missing")]);

        Assert.Equal(2, found.Count);
        Assert.EndsWith("00008030-BBB", found[0].Folder);        // larger first
        Assert.Null(found[0].DeviceName);                        // binary plist: no name, still listed
        Assert.Equal("Pat's iPhone", found[1].DeviceName);
        Assert.Equal("iPhone14,2", found[1].ProductType);
        Assert.Equal(new DateTime(2023, 5, 1, 10, 0, 0, DateTimeKind.Utc), found[1].LastBackupUtc);
        Assert.True(found[1].Bytes >= 5_000);
        Assert.Equal(before, Directory.GetFiles(s.Root, "*", SearchOption.AllDirectories).Length);
    }
}
