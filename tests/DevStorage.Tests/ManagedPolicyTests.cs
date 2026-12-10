using DevStorage.Core.Cleanup;
using DevStorage.Core.Engine;
using Microsoft.Win32;

namespace DevStorage.Tests;

/// <summary>
/// The organization's managed policy (Group Policy / Intune registry keys): HKLM wins over HKCU
/// field by field, managed fields replace the person's file, and anything invalid fails closed.
/// Sources are fakes here; the registry reader is tested on its own under HKCU\Software\SparewiseTests.
/// </summary>
public sealed class ManagedPolicyTests
{
    private const long Gb = ManagedPolicy.Gigabyte;

    private sealed class FakeSource : IPolicyValueSource
    {
        public Dictionary<string, object> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, List<string>> Lists { get; } = new(StringComparer.OrdinalIgnoreCase);
        public object? Read(string valueName) => Values.TryGetValue(valueName, out var v) ? v : null;
        public IReadOnlyList<string>? ReadList(string subKeyName) => Lists.TryGetValue(subKeyName, out var l) ? l : null;
    }

    [Fact]
    public void Nothing_set_means_nothing_managed()
    {
        var m = ManagedPolicy.Read([new FakeSource(), new FakeSource()]);
        Assert.True(m.IsEmpty);
        Assert.False(m.ManagesAnything);
        Assert.False(m.ManagesUpdates);
        Assert.True(m.UpdatesAllowed);
        var own = new Policy { AllowUnattendedReversible = true, MaxUnattendedBytes = 3 * Gb };
        Assert.Same(own, m.ApplyTo(own));
    }

    [Fact]
    public void Machine_key_wins_over_user_key_field_by_field()
    {
        var hklm = new FakeSource(); hklm.Values[ManagedPolicy.MaxUnattendedGbValue] = 5L;
        var hkcu = new FakeSource(); hkcu.Values[ManagedPolicy.MaxUnattendedGbValue] = 50L; hkcu.Values[ManagedPolicy.AutopilotFloorGbValue] = 40L;

        var m = ManagedPolicy.Read([hklm, hkcu]);

        Assert.Equal(5 * Gb, m.MaxUnattendedBytes);
        Assert.Equal(40 * Gb, m.AutopilotFloorBytes);
        Assert.Null(m.AllowUnattendedReversible);
    }

    [Fact]
    public void Managed_fields_replace_the_file_and_the_rest_stay_the_persons()
    {
        var src = new FakeSource();
        src.Values[ManagedPolicy.AllowUnattendedReversibleValue] = 1L;
        src.Values[ManagedPolicy.UnattendedActionsValue] = new[] { "startup-off", "clean-junk" };
        src.Lists[ManagedPolicy.ExcludedPathsKey] = [@"C:\work\keep", @"**\secret-*"];
        var m = ManagedPolicy.Read([src]);

        var own = new Policy { AllowUnattendedReversible = false, MaxUnattendedBytes = 7 * Gb, AutopilotFloorBytes = 30 * Gb, ExcludedPaths = [@"C:\mine"] };
        var merged = m.ApplyTo(own);

        Assert.True(merged.AllowUnattendedReversible);
        Assert.Equal(7 * Gb, merged.MaxUnattendedBytes);          // not managed: the person's
        Assert.Equal(30 * Gb, merged.AutopilotFloorBytes);        // not managed: the person's
        Assert.Equal([@"C:\work\keep", @"**\secret-*", @"C:\mine"], merged.ExcludedPaths);   // added to the person's, never instead
        Assert.Equal(new HashSet<SystemActionKind> { SystemActionKind.StartupOff, SystemActionKind.CleanJunk }, merged.UnattendedActions);
        Assert.True(m.ManagesAgents);
        Assert.True(m.ManagesActions);
        Assert.True(m.ManagesExcludedPaths);
        Assert.True(m.ManagesAutopilot);   // the shared permission is managed, so autopilot is too
    }

    [Fact]
    public void Disabling_agent_changes_turns_every_unattended_permission_off()
    {
        var src = new FakeSource();
        src.Values[ManagedPolicy.DisableAgentChangesValue] = 1L;
        var m = ManagedPolicy.Read([src]);

        var own = new Policy { AllowUnattendedReversible = true, AutopilotFloorBytes = 50 * Gb, UnattendedActions = new HashSet<SystemActionKind> { SystemActionKind.CleanJunk } };
        var merged = m.ApplyTo(own);

        Assert.False(merged.AllowUnattendedReversible);
        Assert.Equal(0, merged.AutopilotFloorBytes);
        Assert.Empty(merged.UnattendedActions);
        Assert.True(m.ManagesAgents && m.ManagesActions && m.ManagesAutopilot);
    }

    [Theory]
    [InlineData("AllowUnattendedReversible", 2L)]
    [InlineData("AllowUnattendedReversible", "yes")]
    [InlineData("MaxUnattendedGB", 0L)]
    [InlineData("MaxUnattendedGB", "20")]
    [InlineData("AutomaticUpdates", 7L)]
    [InlineData("UndoRetentionDays", 0L)]
    [InlineData("UndoRetentionDays", 366L)]
    [InlineData("UnattendedActions", 1L)]
    public void An_invalid_value_fails_closed(string name, object value)
    {
        var src = new FakeSource();
        src.Values[name] = value;
        src.Values[ManagedPolicy.AllowUnattendedReversibleValue] = src.Values.ContainsKey(ManagedPolicy.AllowUnattendedReversibleValue) ? src.Values[ManagedPolicy.AllowUnattendedReversibleValue] : 1L;

        var m = ManagedPolicy.Read([src]);

        Assert.NotNull(m.Problem);
        Assert.Contains(name, m.Problem);
        var merged = m.ApplyTo(new Policy { AllowUnattendedReversible = true });
        Assert.False(merged.AllowUnattendedReversible);
        Assert.Equal(Policy.Default, merged);
        Assert.True(m.ManagesAnything);
        Assert.False(m.UpdatesAllowed);   // broken policy: nothing unattended, updates included
    }

    [Fact]
    public void An_unknown_action_name_or_a_relative_path_fails_closed()
    {
        var actions = new FakeSource(); actions.Values[ManagedPolicy.UnattendedActionsValue] = new[] { "startup-off", "format-disk" };
        Assert.Contains("format-disk", ManagedPolicy.Read([actions]).Problem);

        var paths = new FakeSource(); paths.Lists[ManagedPolicy.ExcludedPathsKey] = ["cache"];
        Assert.Contains("'cache'", ManagedPolicy.Read([paths]).Problem);
    }

    [Fact]
    public void A_comma_separated_string_is_accepted_for_actions()
    {
        var src = new FakeSource(); src.Values[ManagedPolicy.UnattendedActionsValue] = "startup-off, npm-uninstall;cache-unused";
        var m = ManagedPolicy.Read([src]);
        Assert.Null(m.Problem);
        Assert.Equal(3, m.UnattendedActions!.Count);
    }

    [Fact]
    public void Update_undo_and_fleet_values_are_read()
    {
        var src = new FakeSource();
        src.Values[ManagedPolicy.AutomaticUpdatesValue] = 0L;
        src.Values[ManagedPolicy.UndoRetentionDaysValue] = 30L;
        src.Values[ManagedPolicy.UndoMaxGbValue] = 10L;
        src.Values[ManagedPolicy.FleetAlertFreeBelowGbValue] = 25L;
        src.Values[ManagedPolicy.FleetAlertDaysUntilFullBelowValue] = 14L;
        var m = ManagedPolicy.Read([src]);

        Assert.Equal(UpdatePolicy.Off, m.AutomaticUpdates);
        Assert.False(m.UpdatesAllowed);
        Assert.True(m.ManagesUpdates);
        Assert.Equal(TimeSpan.FromDays(30), m.UndoRetention);
        Assert.Equal(10 * Gb, m.UndoMaxBytes);
        Assert.Equal(25 * Gb, m.FleetAlertFreeBelowBytes);
        Assert.Equal(14, m.FleetAlertDaysUntilFullBelow);
        Assert.False(m.ManagesAnything);   // nothing the settings screen edits
        Assert.Contains("updates off", m.Describe());

        src.Values[ManagedPolicy.AutomaticUpdatesValue] = 2L;
        var pause = ManagedPolicy.Read([src]);
        Assert.True(pause.UpdatesAllowed);
        Assert.False(pause.ManagesUpdates);   // the person may still turn them off

        src.Values[ManagedPolicy.AutomaticUpdatesValue] = 1L;
        var on = ManagedPolicy.Read([src]);
        Assert.True(on.UpdatesAllowed);
        Assert.True(on.ManagesUpdates);
    }

    [Fact]
    public void The_file_reader_applies_a_managed_policy_and_says_when_it_is_broken()
    {
        using var s = new SandboxDirectory();
        var path = Path.Combine(s.Root, "policy.json");
        Assert.Null(PolicyFile.Save(path, new Policy { AllowUnattendedReversible = true, MaxUnattendedBytes = 7 * Gb }));

        var src = new FakeSource(); src.Values[ManagedPolicy.MaxUnattendedGbValue] = 2L;
        var (policy, problem) = PolicyFile.Inspect(path, ManagedPolicy.Read([src]));
        Assert.Null(problem);
        Assert.True(policy.AllowUnattendedReversible);
        Assert.Equal(2 * Gb, policy.MaxUnattendedBytes);

        var (own, _) = PolicyFile.InspectFile(path);
        Assert.Equal(7 * Gb, own.MaxUnattendedBytes);

        src.Values[ManagedPolicy.MaxUnattendedGbValue] = "two";
        var (closed, why) = PolicyFile.Inspect(path, ManagedPolicy.Read([src]));
        Assert.Equal(Policy.Default, closed);
        Assert.Contains("organization's policy could not be used", why);
    }

    [Fact]
    public void The_registry_reader_reads_a_test_key_and_never_needs_the_real_ones()
    {
        if (!OperatingSystem.IsWindows()) return;

        var subKey = @"Software\SparewiseTests\" + Guid.NewGuid().ToString("N");
        try
        {
            using (var key = Registry.CurrentUser.CreateSubKey(subKey))
            {
                key.SetValue(ManagedPolicy.AllowUnattendedReversibleValue, 1, RegistryValueKind.DWord);
                key.SetValue(ManagedPolicy.MaxUnattendedGbValue, 12, RegistryValueKind.DWord);
                key.SetValue(ManagedPolicy.UnattendedActionsValue, new[] { "clean-junk", "startup-off" }, RegistryValueKind.MultiString);
                key.SetValue(ManagedPolicy.AutomaticUpdatesValue, 0, RegistryValueKind.DWord);
                using var list = key.CreateSubKey(ManagedPolicy.ExcludedPathsKey);
                list.SetValue("2", @"C:\second");
                list.SetValue("1", @"C:\first");
            }

            var source = new RegistryPolicySource(RegistryHive.CurrentUser, subKey);
            Assert.Equal(1L, source.Read(ManagedPolicy.AllowUnattendedReversibleValue));
            Assert.Null(source.Read("NotThere"));
            Assert.Equal([@"C:\first", @"C:\second"], source.ReadList(ManagedPolicy.ExcludedPathsKey));
            Assert.Null(source.ReadList("NoSuchList"));
            Assert.StartsWith("HKCU\\", source.Location);

            var m = ManagedPolicy.Read([source]);
            Assert.Null(m.Problem);
            Assert.True(m.AllowUnattendedReversible);
            Assert.Equal(12 * Gb, m.MaxUnattendedBytes);
            Assert.Equal(2, m.UnattendedActions!.Count);
            Assert.Equal(UpdatePolicy.Off, m.AutomaticUpdates);
            Assert.Equal([@"C:\first", @"C:\second"], m.ExcludedPaths);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(subKey, throwOnMissingSubKey: false);
        }

        // A key that does not exist reads as nothing managed.
        Assert.True(ManagedPolicy.Read([new RegistryPolicySource(RegistryHive.CurrentUser, @"Software\SparewiseTests\never-" + Guid.NewGuid().ToString("N"))]).IsEmpty);
    }

    private sealed class CountingRecycler : IRecycler
    {
        public List<string> Recycled { get; } = [];
        public bool TryRecycle(string path) { Recycled.Add(path); Directory.Delete(path, true); return true; }
    }

    [Fact]
    public void The_undo_window_keeps_to_a_managed_size_by_recycling_the_oldest_first()
    {
        using var s = new SandboxDirectory();
        var recycler = new CountingRecycler();
        var window = new UndoWindow(Path.Combine(s.Root, "undo"), recycler);
        var now = new DateTime(2026, 10, 12, 8, 0, 0, DateTimeKind.Utc);
        var older = s.CreateDirectory("older"); File.WriteAllBytes(Path.Combine(older, "a.bin"), new byte[600]);
        var newer = s.CreateDirectory("newer"); File.WriteAllBytes(Path.Combine(newer, "b.bin"), new byte[500]);   // holds record the measured size
        Assert.True(window.Hold(older, "older", 600, retention: TimeSpan.FromDays(14), nowUtc: now.AddDays(-2)).Held);
        Assert.True(window.Hold(newer, "newer", 500, retention: TimeSpan.FromDays(14), nowUtc: now.AddDays(-1)).Held);

        // Within the limit: nothing goes.
        Assert.Equal(0, window.Expire(now, maxBytes: 2000));
        Assert.Equal(2, window.List().Count);

        // Over the limit: the oldest goes first, and only until it fits.
        Assert.Equal(1, window.Expire(now, maxBytes: 1000));
        Assert.Equal(["newer"], window.List().Select(i => i.DisplayName));

        // No limit: only expiry removes items.
        Assert.Equal(0, window.Expire(now, maxBytes: null));
        Assert.Equal(1, window.Expire(now.AddDays(20), maxBytes: null));
        Assert.Empty(window.List());
    }
}
