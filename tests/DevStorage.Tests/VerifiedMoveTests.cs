using DevStorage.Core.Engine;
using DevStorage.Core.Cleanup;

namespace DevStorage.Tests;

/// <summary>Moving the person's files to another drive: copied, checked file by file, originals only after.</summary>
public sealed class VerifiedMoveTests
{
    private sealed class FakeRecycler : IRecycler
    {
        public List<string> Recycled { get; } = [];
        public bool TryRecycle(string path) { Recycled.Add(path); return true; }
    }

    private static string Make(SandboxDirectory s)
    {
        s.CreateFile("Pictures/2019/beach.jpg", 300_000);
        s.CreateFile("Pictures/2019/trip/mountain.jpg", 200_000);
        s.CreateFile("Pictures/2019/notes.txt", 50);
        Directory.CreateDirectory(Path.Combine(s.Root, "Pictures", "2019", "empty"));
        File.SetLastWriteTimeUtc(Path.Combine(s.Root, "Pictures", "2019", "beach.jpg"), new DateTime(2019, 7, 1, 0, 0, 0, DateTimeKind.Utc));
        return Path.Combine(s.Root, "Pictures", "2019");
    }

    [Fact]
    public void Every_file_is_copied_and_checked_dates_kept_and_only_then_the_originals_may_go()
    {
        using var s = new SandboxDirectory();
        using var card = new SandboxDirectory();
        var source = Make(s);
        var recycler = new FakeRecycler();

        var result = VerifiedMove.CopyAndVerify(source, card.Root);

        Assert.True(result.AllVerified);
        Assert.Equal(3, result.Files);
        Assert.Equal(500_050, result.Bytes);
        var copy = Path.Combine(card.Root, "2019");
        Assert.Equal(File.ReadAllBytes(Path.Combine(source, "trip", "mountain.jpg")), File.ReadAllBytes(Path.Combine(copy, "trip", "mountain.jpg")));
        Assert.Equal(new DateTime(2019, 7, 1, 0, 0, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(Path.Combine(copy, "beach.jpg")));
        Assert.True(Directory.Exists(Path.Combine(copy, "empty")));
        Assert.True(Directory.Exists(source));                     // copying never touches the originals

        // The engine's rule agrees the originals may go: the copy is complete.
        Assert.True(new RemovalRules().Check(Removals.MovedOriginalAt(source, copy, result.Bytes), DateTime.UtcNow)!.CanDelete);
        Directory.Delete(Path.Combine(copy, "trip"), recursive: true);
        Assert.False(new RemovalRules().Check(Removals.MovedOriginalAt(source, copy, result.Bytes), DateTime.UtcNow)!.CanDelete);
    }

    [Fact]
    public void A_copy_that_reads_back_different_stops_the_move_and_keeps_the_originals()
    {
        using var s = new SandboxDirectory();
        using var card = new SandboxDirectory();
        var source = Make(s);
        var recycler = new FakeRecycler();

        var result = VerifiedMove.CopyAndVerify(source, card.Root, null, CancellationToken.None,
            afterCopy: copy => { if (copy.EndsWith("beach.jpg", StringComparison.Ordinal)) File.WriteAllBytes(copy, new byte[300_000].Select(_ => (byte)1).ToArray()); });

        Assert.False(result.AllVerified);
        Assert.Equal(["beach.jpg"], result.Mismatched);
    }

    [Fact]
    public void The_destination_must_be_another_drive_with_room_and_not_already_holding_it()
    {
        using var s = new SandboxDirectory();
        var source = Make(s);
        long? Plenty(string _) => 10L * 1024 * 1024 * 1024;

        Assert.Equal(MoveProblem.SameDrive, VerifiedMove.Check(source, Path.Combine(s.Root, "elsewhere"), 500_050, Plenty));
        Assert.Equal(MoveProblem.InsideItself, VerifiedMove.Check(source, Path.Combine(source, "trip"), 500_050, Plenty));
        Assert.Equal(MoveProblem.SourceMissing, VerifiedMove.Check(Path.Combine(s.Root, "nope"), @"Z:\", 1, Plenty));

        // A drive other than the sandbox's: its letter only has to differ for the check.
        var otherDrive = (Path.GetPathRoot(s.Root)!.StartsWith("Z", StringComparison.OrdinalIgnoreCase) ? @"Y:\" : @"Z:\") + "Card";
        Assert.Equal(MoveProblem.None, VerifiedMove.Check(source, otherDrive, 500_050, Plenty));
        Assert.Equal(MoveProblem.NotEnoughSpace, VerifiedMove.Check(source, otherDrive, 500_050, _ => 600_000));
        Assert.Equal(MoveProblem.NotEnoughSpace, VerifiedMove.Check(source, otherDrive, 500_050, _ => null));
    }

    [Fact]
    public void A_folder_holding_a_link_is_not_moved()
    {
        using var s = new SandboxDirectory();
        var source = Make(s);
        var target = s.CreateDirectory("elsewhere");
        // A junction (no admin rights needed, unlike a symbolic link).
        using (var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                   $"/c mklink /J \"{Path.Combine(source, "link")}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false }))
            p!.WaitForExit();
        Assert.True(Directory.Exists(Path.Combine(source, "link")));

        Assert.Equal(MoveProblem.HasLinks, VerifiedMove.Check(source, @"Z:\Card", 500_050, _ => long.MaxValue / 2));
    }
}
