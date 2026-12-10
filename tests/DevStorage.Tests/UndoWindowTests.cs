using DevStorage.Core.Cleanup;

namespace DevStorage.Tests;

/// <summary>
/// The undo window moves real directories, so every test runs in a sandbox and
/// the Recycle Bin is faked: nothing here touches anything outside the sandbox.
/// </summary>
public sealed class UndoWindowTests
{
    private sealed class FakeRecycler(bool accept) : IRecycler
    {
        public List<string> Recycled { get; } = [];

        public bool TryRecycle(string path)
        {
            if (!accept) return false;
            Recycled.Add(path);
            Directory.Delete(path, recursive: true);   // stands in for the bin, inside the sandbox
            return true;
        }
    }

    private static (SandboxDirectory Sandbox, UndoWindow Window, string Cache, FakeRecycler Bin) Setup(bool binAccepts = true)
    {
        var sandbox = new SandboxDirectory();
        var cache = sandbox.CreateDirectory("npm-cache");
        sandbox.CreateFile(Path.Combine("npm-cache", "a.bin"), 1000);
        sandbox.CreateFile(Path.Combine("npm-cache", "sub", "b.bin"), 500);

        var bin = new FakeRecycler(binAccepts);
        return (sandbox, new UndoWindow(Path.Combine(sandbox.Root, "undo"), bin), cache, bin);
    }

    [Fact]
    public void With_a_file_open_the_rest_is_held_and_putting_it_back_merges_without_loss()
    {
        // Found in the VM: "free 5MB" chose the Edge cache while Edge was open and nothing moved at all.
        var (sandbox, window, cache, _) = Setup();
        using var _s = sandbox;
        var open = Path.Combine(cache, "sub", "journal");
        File.WriteAllBytes(open, new byte[50]);

        HoldResult held;
        using (new FileStream(open, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))   // as browsers hold cache files
        {
            held = window.Hold(cache, "Edge cache", 1550);

            Assert.True(held.Held, held.Error);
            Assert.True(held.Item!.Partial);
            Assert.Equal(1, held.Item.LeftInUse);
            Assert.Equal(1500, held.Item.Bytes);                                       // measured, not the planned size
            Assert.True(File.Exists(open));                                            // the open file stayed
            Assert.False(File.Exists(Path.Combine(cache, "a.bin")));                   // the rest was set aside
            Assert.True(Single(window.List()).Partial);                                // and that is recorded
        }

        var restored = window.Restore(held.Item.Id);

        Assert.True(restored.Restored, restored.Error);
        Assert.Equal(1000, new FileInfo(Path.Combine(cache, "a.bin")).Length);
        Assert.Equal(500, new FileInfo(Path.Combine(cache, "sub", "b.bin")).Length);
        Assert.Equal(50, new FileInfo(open).Length);
        Assert.Empty(window.List());
    }

    private static HeldItem Single(IReadOnlyList<HeldItem> items) => Assert.Single(items);

    [Fact]
    public void Hold_then_restore_puts_back_exactly_what_was_there()
    {
        var (sandbox, window, cache, _) = Setup();
        using var _s = sandbox;

        var held = window.Hold(cache, "npm cache", 1500);

        Assert.True(held.Held, held.Error);
        Assert.False(Directory.Exists(cache));
        Assert.Single(window.List());

        var restored = window.Restore(held.Item!.Id);

        Assert.True(restored.Restored, restored.Error);
        Assert.Equal(1000, new FileInfo(Path.Combine(cache, "a.bin")).Length);
        Assert.Equal(500, new FileInfo(Path.Combine(cache, "sub", "b.bin")).Length);
        Assert.Empty(window.List());
    }

    [Fact]
    public void Restore_never_overwrites_a_rebuilt_original()
    {
        var (sandbox, window, cache, _) = Setup();
        using var _s = sandbox;

        var held = window.Hold(cache, "npm cache", 1500);
        Directory.CreateDirectory(cache);                    // the tool rebuilt it
        File.WriteAllText(Path.Combine(cache, "new.txt"), "fresh");

        var restored = window.Restore(held.Item!.Id);

        Assert.False(restored.Restored);
        Assert.Contains("Nothing was overwritten", restored.Error);
        Assert.Equal("fresh", File.ReadAllText(Path.Combine(cache, "new.txt")));
        Assert.Single(window.List());                        // still held, still restorable
    }

    [Fact]
    public void Expiry_recycles_and_never_deletes_permanently()
    {
        var (sandbox, window, cache, bin) = Setup(binAccepts: true);
        using var _s = sandbox;
        var now = DateTime.UtcNow;

        window.Hold(cache, "npm cache", 1500, TimeSpan.FromDays(14), nowUtc: now);

        Assert.Equal(0, window.Expire(now.AddDays(13)));     // not yet
        Assert.Equal(1, window.Expire(now.AddDays(15)));
        Assert.Single(bin.Recycled);
        Assert.Empty(window.List());
    }

    [Fact]
    public void When_the_bin_declines_an_expired_item_it_stays_held()
    {
        var (sandbox, window, cache, _) = Setup(binAccepts: false);
        using var _s = sandbox;
        var now = DateTime.UtcNow;

        var held = window.Hold(cache, "npm cache", 1500, TimeSpan.FromDays(1), nowUtc: now);

        Assert.Equal(0, window.Expire(now.AddDays(5)));
        Assert.True(Directory.Exists(held.Item!.HeldPath));
        Assert.True(window.Restore(held.Item.Id).Restored);
    }

    [Fact]
    public void A_crash_before_the_move_is_resolved_as_never_moved()
    {
        var (sandbox, window, cache, _) = Setup();
        using var _s = sandbox;

        // Simulate: intent manifest written, then the process died before moving.
        var held = window.Hold(cache, "npm cache", 1500);
        window.Restore(held.Item!.Id);                       // back to the original state
        var manifests = Path.Combine(sandbox.Root, "undo", "manifests");
        File.WriteAllText(Path.Combine(manifests, "dead.json"),
            $$"""{"id":"dead","originalPath":{{System.Text.Json.JsonSerializer.Serialize(cache)}},"heldPath":{{System.Text.Json.JsonSerializer.Serialize(Path.Combine(sandbox.Root, "undo", "items", "dead"))}},"displayName":"x","bytes":1,"heldAtUtc":"2026-09-26T00:00:00Z","expiresAtUtc":"2026-10-10T00:00:00Z","state":"Moving"}""");

        window.Recover();

        Assert.Empty(window.List());
        Assert.True(Directory.Exists(cache));
    }

    [Fact]
    public void A_crash_after_the_move_is_resolved_as_held()
    {
        var (sandbox, window, cache, _) = Setup();
        using var _s = sandbox;

        var held = window.Hold(cache, "npm cache", 1500);
        var manifest = Path.Combine(sandbox.Root, "undo", "manifests", held.Item!.Id + ".json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("\"Held\"", "\"Moving\""));

        window.Recover();

        var item = Assert.Single(window.List());
        Assert.Equal(HoldState.Held, item.State);
        Assert.True(window.Restore(item.Id).Restored);
    }

    [Fact]
    public void A_crash_halfway_through_moving_is_recovered_and_every_file_comes_back()
    {
        var (sandbox, window, cache, _) = Setup();
        using var _s = sandbox;
        var before = Directory.EnumerateFiles(cache, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(cache, f)).OrderBy(f => f).ToList();
        Assert.True(before.Count >= 2);

        // Simulate the power going off in the middle: the manifest still says Moving, some files are already in
        // the undo window and the rest are still in the original folder.
        var held = window.Hold(cache, "npm cache", 1500);
        var manifest = Path.Combine(sandbox.Root, "undo", "manifests", held.Item!.Id + ".json");
        File.WriteAllText(manifest, File.ReadAllText(manifest).Replace("\"Held\"", "\"Moving\""));
        var heldFiles = Directory.EnumerateFiles(held.Item.HeldPath, "*", SearchOption.AllDirectories).ToList();
        foreach (var file in heldFiles.Take(heldFiles.Count / 2))
        {
            var back = Path.Combine(cache, Path.GetRelativePath(held.Item.HeldPath, file));
            Directory.CreateDirectory(Path.GetDirectoryName(back)!);
            File.Move(file, back);
        }

        window.Recover();

        var item = Assert.Single(window.List());
        Assert.Equal(HoldState.Held, item.State);
        Assert.True(item.Partial);                            // the half in the window is held; the rest never left
        Assert.True(window.Restore(item.Id).Restored);         // merged back, nothing overwritten
        var after = Directory.EnumerateFiles(cache, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(cache, f)).OrderBy(f => f).ToList();
        Assert.Equal(before, after);                          // every file is where it was
        Assert.Empty(window.List());
    }

    [Fact]
    public void A_crashed_hold_that_moved_no_file_leaves_no_row_claiming_otherwise()
    {
        // Review finding: a Moving manifest whose held folder holds only empty folders was promoted by Recover()
        // to a "held, partial" row of 0 bytes, while the original folder still had everything.
        var (sandbox, window, cache, _) = Setup();
        using var _s = sandbox;
        var heldPath = Path.Combine(sandbox.Root, "undo", "items", "ghost");
        Directory.CreateDirectory(Path.Combine(heldPath, "sub"));
        var manifests = Directory.CreateDirectory(Path.Combine(sandbox.Root, "undo", "manifests")).FullName;
        File.WriteAllText(Path.Combine(manifests, "ghost.json"),
            $$"""{"id":"ghost","originalPath":{{System.Text.Json.JsonSerializer.Serialize(cache)}},"heldPath":{{System.Text.Json.JsonSerializer.Serialize(heldPath)}},"displayName":"x","bytes":0,"heldAtUtc":"2026-09-26T00:00:00Z","expiresAtUtc":"2026-10-10T00:00:00Z","state":"Moving"}""");

        window.Recover();

        Assert.Empty(window.List());
        Assert.False(Directory.Exists(heldPath));
        Assert.Equal(1000, new FileInfo(Path.Combine(cache, "a.bin")).Length);   // untouched
    }

    [WindowsFact("Access rules are Windows ACLs.")]
    public void When_a_partial_hold_fails_halfway_what_reached_the_window_is_recorded_as_held_and_comes_back()
    {
        // Review finding: a thrown move inside HoldWhatCan put things back, but what could not go back stayed in
        // the window under a manifest still saying "Moving", while Hold reported failure. Here the folder refuses
        // new files (so nothing can go back) and a sub-folder cannot be listed (so the move throws halfway).
        var (sandbox, window, cache, _) = Setup();
        using var _s = sandbox;
        var sub = Path.Combine(cache, "sub");
        var open = Path.Combine(sub, "journal");
        File.WriteAllBytes(open, new byte[50]);

        using var denyAdd = AccessDenier.Deny(cache, System.Security.AccessControl.FileSystemRights.CreateFiles);
        using var denyList = AccessDenier.Deny(sub, System.Security.AccessControl.FileSystemRights.ListDirectory);
        if (!denyAdd.TookEffect(() => File.Create(Path.Combine(cache, "probe")).Dispose()) ||
            !denyList.TookEffect(() => Directory.EnumerateFileSystemEntries(sub).Any()))
            return;   // this account is not subject to deny rules here (elevated backup rights); nothing to prove

        HoldResult held;
        using (new FileStream(open, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            held = window.Hold(cache, "Edge cache", 1550);

        Assert.True(held.Held, held.Error);                                        // a.bin really left the folder
        Assert.True(held.Item!.Partial);
        Assert.Equal(1000, held.Item.Bytes);
        Assert.Equal(HoldState.Held, held.Item.State);
        var row = Single(window.List());
        Assert.Equal(HoldState.Held, row.State);
        Assert.Equal(1000, row.Bytes);
        Assert.False(File.Exists(Path.Combine(cache, "a.bin")));
        Assert.True(File.Exists(Path.Combine(sub, "b.bin")));

        denyAdd.Dispose();
        denyList.Dispose();
        var restored = window.Restore(held.Item.Id);

        Assert.True(restored.Restored, restored.Error);
        Assert.Equal(1000, new FileInfo(Path.Combine(cache, "a.bin")).Length);
        Assert.Equal(500, new FileInfo(Path.Combine(sub, "b.bin")).Length);
        Assert.Equal(50, new FileInfo(open).Length);
        Assert.Empty(window.List());
    }

    [Fact]
    public void A_crash_between_gathering_for_the_bin_and_the_bin_call_is_settled_and_everything_comes_back()
    {
        // The engine gathers a cache's movable files into one folder before asking the Recycle Bin. If the process
        // dies in between, that folder must be on record, so it is found, shown and can be put back.
        var (sandbox, window, cache, _) = Setup();
        using var _s = sandbox;
        var open = Path.Combine(cache, "sub", "journal");
        File.WriteAllBytes(open, new byte[50]);

        GatherResult? gather;
        using (new FileStream(open, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            gather = window.BeginGather(cache, "npm cache");          // ... and then the power goes off: no EndGather
        Assert.NotNull(gather);
        Assert.Equal(1, gather.Left);
        Assert.Equal(1500, gather.Item.Bytes);
        Assert.Contains("(cleaned ", Path.GetFileName(gather.Item.HeldPath));
        Assert.False(File.Exists(Path.Combine(cache, "a.bin")));

        var later = new UndoWindow(Path.Combine(sandbox.Root, "undo"), new FakeRecycler(true));
        later.Recover();

        var item = Assert.Single(later.List());
        Assert.Equal(HoldState.Held, item.State);
        Assert.True(item.Partial);
        Assert.Equal(1500, item.Bytes);
        Assert.True(later.Restore(item.Id).Restored);
        Assert.Equal(1000, new FileInfo(Path.Combine(cache, "a.bin")).Length);
        Assert.Equal(500, new FileInfo(Path.Combine(cache, "sub", "b.bin")).Length);
        Assert.Equal(50, new FileInfo(open).Length);
        Assert.Empty(later.List());
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(sandbox.Root, "undo", "items")));
    }

    [Fact]
    public void When_the_bin_declines_a_gather_everything_goes_back_and_no_record_stays()
    {
        var (sandbox, window, cache, _) = Setup();
        using var _s = sandbox;

        var gather = window.BeginGather(cache, "npm cache");
        Assert.NotNull(gather);
        window.EndGather(gather.Item, recycled: false);

        Assert.Equal(1000, new FileInfo(Path.Combine(cache, "a.bin")).Length);
        Assert.Equal(500, new FileInfo(Path.Combine(cache, "sub", "b.bin")).Length);
        Assert.Empty(window.List());
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(sandbox.Root, "undo", "items")));
    }

    [Fact]
    public void When_a_declined_gather_cannot_all_go_back_the_rest_stays_on_record_as_a_partial_hold()
    {
        // The program made a new a.bin while its old one was gathered: the old one is never written over, so
        // it stays in the window, and the record says so instead of calling it a failure and forgetting it.
        var (sandbox, window, cache, _) = Setup();
        using var _s = sandbox;

        var gather = window.BeginGather(cache, "npm cache");
        Assert.NotNull(gather);
        File.WriteAllBytes(Path.Combine(cache, "a.bin"), new byte[7]);
        window.EndGather(gather.Item, recycled: false);

        var item = Assert.Single(window.List());
        Assert.Equal(HoldState.Held, item.State);
        Assert.True(item.Partial);
        Assert.Equal(1000, item.Bytes);
        Assert.Equal(7, new FileInfo(Path.Combine(cache, "a.bin")).Length);
        Assert.Equal(500, new FileInfo(Path.Combine(cache, "sub", "b.bin")).Length);
    }

    [Fact]
    public void A_hold_records_the_size_measured_after_the_move_not_the_plans_figure()
    {
        // The plan's size is from scan time; the folder may have changed since. The row must say what is held.
        var (sandbox, window, cache, _) = Setup();
        using var _s = sandbox;

        var held = window.Hold(cache, "npm cache", 999_999);

        Assert.True(held.Held, held.Error);
        Assert.Equal(1500, held.Item!.Bytes);
        Assert.Equal(1500, Single(window.List()).Bytes);
    }

    [Fact]
    public void A_link_to_another_folder_is_never_held()
    {
        // Moving a junction sets aside the link, not what it points at: the row would claim the target's size while
        // holding a few bytes, and every removal rule already refuses a link.
        var (sandbox, window, _, _) = Setup();
        using var _s = sandbox;
        var precious = sandbox.CreateDirectory("precious");
        File.WriteAllText(Path.Combine(precious, "work.txt"), "irreplaceable");
        var link = Path.Combine(sandbox.Root, "link");
        if (!LinkMaker.TryLink(link, precious)) return;   // no link possible here; nothing to prove

        var held = window.Hold(link, "link", 1_000_000);

        Assert.False(held.Held);
        Assert.Contains("link", held.Error);
        Assert.True(Directory.Exists(link));
        Assert.Equal("irreplaceable", File.ReadAllText(Path.Combine(precious, "work.txt")));
        Assert.Empty(window.List());
    }

    [Fact]
    public void The_undo_folder_itself_cannot_be_held()
    {
        var (sandbox, window, _, _) = Setup();
        using var _s = sandbox;
        Directory.CreateDirectory(Path.Combine(sandbox.Root, "undo"));

        Assert.False(window.Hold(Path.Combine(sandbox.Root, "undo"), "undo", 0).Held);
        Assert.False(window.Hold(sandbox.Root, "parent of undo", 0).Held);
    }

    [Fact]
    public void A_missing_path_is_refused()
    {
        var (sandbox, window, _, _) = Setup();
        using var _s = sandbox;

        var held = window.Hold(Path.Combine(sandbox.Root, "nope"), "nope", 0);

        Assert.False(held.Held);
        Assert.Contains("no longer there", held.Error);
    }

    [Fact]
    public void A_tampered_manifest_pointing_outside_the_window_is_ignored()
    {
        var (sandbox, window, cache, _) = Setup();
        using var _s = sandbox;

        window.Hold(cache, "npm cache", 1500);
        var manifests = Path.Combine(sandbox.Root, "undo", "manifests");
        var outside = sandbox.CreateDirectory("precious");
        File.WriteAllText(Path.Combine(manifests, "evil.json"),
            $$"""{"id":"evil","originalPath":"C:\\x","heldPath":{{System.Text.Json.JsonSerializer.Serialize(outside)}},"displayName":"x","bytes":1,"heldAtUtc":"2020-01-01T00:00:00Z","expiresAtUtc":"2020-01-02T00:00:00Z","state":"Held"}""");

        window.Expire(DateTime.UtcNow);

        Assert.True(Directory.Exists(outside), "An expired manifest pointing outside the window was acted on.");
        Assert.DoesNotContain(window.List(), i => i.Id == "evil");
    }

    [Fact]
    public void Release_frees_the_space_of_a_held_item_and_only_that()
    {
        var (sandbox, window, cache, _) = Setup();
        using var _s = sandbox;
        var neighbour = sandbox.CreateDirectory("neighbour");

        var held = window.Hold(cache, "npm cache", 1500);
        var result = window.Release(held.Item!.Id);

        Assert.True(result.Released, result.Error);
        Assert.False(Directory.Exists(held.Item.HeldPath));
        Assert.False(Directory.Exists(cache));
        Assert.True(Directory.Exists(neighbour));
        Assert.Empty(window.List());
    }

    [Fact]
    public void Release_of_an_unknown_id_does_nothing()
    {
        var (sandbox, window, cache, _) = Setup();
        using var _s = sandbox;

        Assert.False(window.Release("nope").Released);
        Assert.True(Directory.Exists(cache));
    }

    [Fact]
    public void Release_of_a_folder_containing_a_junction_does_not_follow_it()
    {
        // Release is the one permanent deletion, so the catastrophic case is
        // proven here too: removing a held folder must remove a link inside it,
        // never what the link points at.
        var (sandbox, window, cache, _) = Setup();
        using var _s = sandbox;
        var precious = sandbox.CreateDirectory("precious");
        File.WriteAllText(Path.Combine(precious, "work.txt"), "irreplaceable");

        Assert.True(LinkMaker.TryLink(Path.Combine(cache, "link"), precious), "Could not create the link; the test would prove nothing.");

        var held = window.Hold(cache, "npm cache", 1500);
        Assert.True(window.Release(held.Item!.Id).Released);

        Assert.True(File.Exists(Path.Combine(precious, "work.txt")), "Release followed a link and destroyed its target.");
    }
}
