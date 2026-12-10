using DevStorage.Core.Analysis;

namespace DevStorage.Tests;

/// <summary>On a real drive most bytes are Windows and programs; they get their own kind instead of "Other".</summary>
public sealed class WindowsProgramsTypeTests
{
    [Theory]
    [InlineData(@"C:\Windows\System32\kernel32.dll", FileType.WindowsPrograms)]
    [InlineData(@"C:\Windows\WinSxS\amd64_x\setup.exe", FileType.WindowsPrograms)]          // inside Windows, an .exe is not an installer
    [InlineData(@"C:\Program Files\App\app.exe", FileType.WindowsPrograms)]
    [InlineData(@"C:\Program Files (x86)\App\data.pak", FileType.WindowsPrograms)]
    [InlineData(@"C:\ProgramData\Vendor\cache.bin", FileType.WindowsPrograms)]
    [InlineData(@"C:\Users\you\AppData\Local\Programs\cursor\Cursor.exe", FileType.WindowsPrograms)]
    [InlineData(@"C:\pagefile.sys", FileType.WindowsPrograms)]
    [InlineData(@"C:\Program Files\App\manual.pdf", FileType.Document)]                    // what a program ships keeps its kind
    [InlineData(@"C:\Users\you\Downloads\setup.exe", FileType.Installer)]                  // a downloaded .exe is still an installer
    [InlineData(@"C:\Users\you\Documents\Windows\notes.txt", FileType.Document)]          // a folder named Windows below the root is the person's
    [InlineData(@"C:\Users\you\Documents\thing.xyz", FileType.Other)]
    [InlineData(@"D:\tools\plugin.dll", FileType.WindowsPrograms)]
    public void Windows_and_program_files_get_their_own_kind(string path, FileType expected) =>
        Assert.Equal(expected, FileTypes.Classify(path, 1000));

    [Fact]
    public void The_search_can_ask_for_them() =>
        Assert.True(FileQuery.Parse("type:windows").Matches(new FileFacts(@"C:\Windows\a.dll", 10, DateTime.UtcNow, DateTime.UtcNow), DateTime.UtcNow, accessTrusted: false));
}
