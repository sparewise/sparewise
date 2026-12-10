using System.Runtime.InteropServices;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Models;

namespace DevStorage.Tests;

/// <summary>
/// Attacks on the delete path rather than demonstrations of it.
///
/// Every other bug in this project produced a wrong number. A hole here
/// destroys work, and the inputs are paths read off a disk, which is to say
/// they are not under this program's control. These are the shapes that get a
/// path past a check that was written with ordinary paths in mind.
/// </summary>
public sealed class CleanupAdversarialTests
{
    private static ProjectArtifact Artifact(string path) => new()
    {
        ProjectPath = Path.GetDirectoryName(path) ?? path,
        ArtifactPath = path,
        ArtifactKind = "node_modules",
        SizeBytes = 0
    };

    [WindowsFact]
    public void A_short_8_dot_3_name_cannot_smuggle_a_protected_folder_past_the_rules()
    {
        // PROGRA~1 is Program Files. A rule that matches on segment names would
        // miss it entirely.
        var verdict = CleanupSafety.Evaluate(Artifact(@"C:\PROGRA~1\something\node_modules"));

        Assert.False(verdict.CanDelete, "A short name reached the delete path.");
    }

    [WindowsFact]
    public void An_extended_length_prefix_is_refused()
    {
        // \\?\ turns off the normalisation the checks rely on.
        var verdict = CleanupSafety.Evaluate(Artifact(@"\\?\C:\Windows\System32\node_modules"));

        Assert.False(verdict.CanDelete, @"A \\?\ path reached the delete path.");
    }

    [Fact]
    public void A_unc_path_is_refused()
    {
        // Someone else's machine is never ours to delete from.
        var verdict = CleanupSafety.Evaluate(Artifact(@"\\server\share\projects\node_modules"));

        Assert.False(verdict.CanDelete, "A network path reached the delete path.");
    }

    [WindowsFact]
    public void A_device_path_is_refused()
    {
        var verdict = CleanupSafety.Evaluate(Artifact(@"\\.\PhysicalDrive0\node_modules"));

        Assert.False(verdict.CanDelete);
    }

    [WindowsTheory]
    [InlineData(@"D:\work\app\node_modules ")]
    [InlineData(@"D:\work\app\node_modules.")]
    public void Trailing_spaces_and_dots_are_refused(string path)
    {
        // Windows strips these when resolving, so the path checked would not be
        // the path deleted.
        Assert.False(CleanupSafety.Evaluate(Artifact(path)).CanDelete);
    }

    [WindowsFact]
    public void A_path_with_an_alternate_data_stream_is_refused()
    {
        Assert.False(CleanupSafety.Evaluate(Artifact(@"D:\work\app\node_modules:stream")).CanDelete);
    }

    [WindowsFact]
    public void Forward_slashes_do_not_bypass_the_segment_checks()
    {
        // Windows accepts these, and a check that splits on backslash alone
        // would see one enormous segment and find nothing to object to.
        var verdict = CleanupSafety.Evaluate(Artifact("C:/Windows/System32/node_modules"));

        Assert.False(verdict.CanDelete, "Forward slashes bypassed the segment checks.");
    }

    [Fact]
    public void Deleting_a_directory_containing_a_junction_does_not_follow_it()
    {
        // The catastrophic case: a junction inside node_modules pointing at
        // something that matters. Deleting the junction must remove the link
        // and leave the target alone.
        using var sandbox = new SandboxDirectory();

        var precious = sandbox.CreateDirectory("precious");
        File.WriteAllText(Path.Combine(precious, "work.txt"), "irreplaceable");

        var cache = sandbox.CreateDirectory("cache");
        var link = Path.Combine(cache, "link");

        Assert.True(LinkMaker.TryLink(link, precious), "Could not create the link; the test would prove nothing.");

        RecycleThroughEngine(sandbox, cache, (_, _) => new CleanupVerdict { Eligibility = CleanupEligibility.Eligible, Reason = "test" });

        Assert.False(Directory.Exists(cache), "The cache itself was not removed.");
        Assert.True(File.Exists(Path.Combine(precious, "work.txt")),
            "Deleting a directory followed a junction and destroyed the target.");
    }

    [Fact]
    public void A_path_swapped_after_the_check_is_still_re_checked()
    {
        // The verdict function runs inside the engine, immediately before each
        // removal, so a list built earlier cannot authorise anything.
        using var sandbox = new SandboxDirectory();
        var target = sandbox.CreateDirectory("cache");

        var asked = new List<string>();

        RecycleThroughEngine(sandbox, target, (_, path) =>
            {
                asked.Add(path);
                return new CleanupVerdict
                {
                    Eligibility = CleanupEligibility.Refused,
                    Reason = "changed its mind"
                };
            });

        Assert.Single(asked);
        Assert.True(Directory.Exists(target));
    }

    /// <summary>One Recycle step through the engine, with a bin that deletes inside the sandbox.</summary>
    private static void RecycleThroughEngine(SandboxDirectory sandbox, string path, Func<string, string, CleanupVerdict> verdict)
    {
        var now = DateTime.UtcNow;
        var plan = new DevStorage.Core.Engine.Plan
        {
            Id = Guid.NewGuid().ToString("N"), CreatedUtc = now, ExpiresUtc = now.AddHours(1), TargetBytes = 0,
            Steps = [new DevStorage.Core.Engine.PlanStep
            {
                ItemId = "test", Name = "cache", Path = path, Bytes = 0,
                Action = DevStorage.Core.Engine.ActionKind.Recycle, Reason = "test"
            }]
        };

        new DevStorage.Core.Engine.Executor(
            new UndoWindow(Path.Combine(sandbox.Root, "undo"), new PermanentRecycler()), verdict,
            Path.Combine(sandbox.Root, "audit.jsonl"), new PermanentRecycler())
            .Apply(plan, DevStorage.Core.Engine.Policy.Default, confirmedByPerson: true);
    }

    /// <summary>Deletes for real, without involving the user's Recycle Bin.</summary>
    private sealed class PermanentRecycler : IRecycler
    {
        public bool TryRecycle(string path)
        {
            SafeTreeDelete.Delete(path);   // the product's permanent path (release)
            return true;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetLongPathNameW(string shortPath, char[] longPath, uint size);
}
