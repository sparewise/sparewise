using System.Text.Json;
using DevStorage.Core.Engine;

namespace DevStorage.Tests;

/// <summary>
/// The settings screen's model and the file it writes. Every file is written
/// inside a sandbox; the real settings file is never read or written.
/// </summary>
public class PolicySettingsTests
{
    private const long Gb = PolicySettings.Gigabyte;

    [Fact]
    public void Saved_settings_read_back_exactly()
    {
        using var sandbox = new SandboxDirectory();
        var path = Path.Combine(sandbox.Root, "policy.json");
        var keep = sandbox.CreateDirectory("keep-this");
        var policy = new Policy
        {
            AllowUnattendedReversible = true, MaxUnattendedBytes = 7 * Gb,
            AutopilotFloorBytes = 40 * Gb, ExcludedPaths = [keep]
        };

        Assert.Null(PolicyFile.Save(path, policy));
        var read = PlanStore.LoadPolicy(path);

        Assert.True(read.AllowUnattendedReversible);
        Assert.Equal(7 * Gb, read.MaxUnattendedBytes);
        Assert.Equal(40 * Gb, read.AutopilotFloorBytes);
        Assert.Equal([keep], read.ExcludedPaths);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void Fields_this_version_does_not_know_are_kept()
    {
        using var sandbox = new SandboxDirectory();
        var path = Path.Combine(sandbox.Root, "policy.json");
        File.WriteAllText(path, """{"allowUnattendedReversible": false, "futureSetting": {"a": [1, 2]}}""");

        Assert.Null(PolicyFile.Save(path, new Policy { AllowUnattendedReversible = true }));

        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        Assert.True(doc.RootElement.GetProperty("allowUnattendedReversible").GetBoolean());
        Assert.Equal(2, doc.RootElement.GetProperty("futureSetting").GetProperty("a").GetArrayLength());
    }

    [Fact]
    public void A_relative_folder_is_refused_and_nothing_is_written()
    {
        using var sandbox = new SandboxDirectory();
        var path = Path.Combine(sandbox.Root, "policy.json");

        var error = PolicyFile.Save(path, new Policy { ExcludedPaths = ["relative\\folder"] });

        Assert.NotNull(error);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void A_broken_file_is_reported_and_the_safe_default_applies()
    {
        using var sandbox = new SandboxDirectory();
        var path = Path.Combine(sandbox.Root, "policy.json");
        File.WriteAllText(path, "{ not json");

        var (policy, problem) = PolicyFile.Inspect(path);

        Assert.False(policy.AllowUnattendedReversible);
        Assert.NotNull(problem);
    }

    [Fact]
    public void A_relative_folder_in_the_file_is_named_in_the_problem()
    {
        using var sandbox = new SandboxDirectory();
        var path = Path.Combine(sandbox.Root, "policy.json");
        File.WriteAllText(path, """{"allowUnattendedReversible": true, "excludedPaths": ["cache"]}""");

        var (policy, problem) = PolicyFile.Inspect(path);

        Assert.False(policy.AllowUnattendedReversible);
        Assert.Contains("'cache'", problem);
    }

    [Fact]
    public void Saving_over_a_broken_file_replaces_it()
    {
        using var sandbox = new SandboxDirectory();
        var path = Path.Combine(sandbox.Root, "policy.json");
        File.WriteAllText(path, "{ not json");

        Assert.Null(PolicyFile.Save(path, new Policy { AllowUnattendedReversible = true }));

        Assert.Null(PolicyFile.Inspect(path).Problem);
        Assert.True(PlanStore.LoadPolicy(path).AllowUnattendedReversible);
    }

    [Fact]
    public void A_missing_file_means_everything_off()
    {
        var settings = PolicySettings.From(Policy.Default);

        Assert.False(settings.AutopilotOn);
        Assert.False(settings.AgentsAllowed);
        Assert.Equal(PolicySettings.SuggestedFloorGb, settings.AutopilotFloorGb);
        Assert.Equal(20, settings.AgentLimitGb);
    }

    [Fact]
    public void Autopilot_brings_the_agent_permission_with_it_and_the_screen_can_say_so()
    {
        var settings = new PolicySettings { AutopilotOn = true, AutopilotFloorGb = 50, AgentLimitGb = 20 };

        var policy = settings.ToPolicy();

        Assert.True(settings.AgentPermissionComesWithAutopilot);
        Assert.True(policy.AllowUnattendedReversible);
        Assert.Equal(50 * Gb, policy.AutopilotFloorBytes);
        Assert.Equal(20 * Gb, policy.MaxUnattendedBytes);
    }

    [Fact]
    public void Turning_autopilot_off_after_reloading_does_not_leave_agents_allowed()
    {
        var saved = new PolicySettings { AutopilotOn = true, AutopilotFloorGb = 50 }.ToPolicy();

        var reloaded = PolicySettings.From(saved) with { AutopilotOn = false };

        Assert.False(reloaded.AgentsAllowed);
        Assert.False(reloaded.ToPolicy().AllowUnattendedReversible);
        Assert.Equal(0, reloaded.ToPolicy().AutopilotFloorBytes);
    }

    [Fact]
    public void Agents_alone_do_not_turn_autopilot_on()
    {
        var policy = new PolicySettings { AgentsMayChangeWithoutAsking = true, AgentLimitGb = 5 }.ToPolicy();

        Assert.True(policy.AllowUnattendedReversible);
        Assert.Equal(0, policy.AutopilotFloorBytes);
        Assert.False(PolicySettings.From(policy).AutopilotOn);
        Assert.True(PolicySettings.From(policy).AgentsMayChangeWithoutAsking);
    }

    [Fact]
    public void Numbers_are_checked_only_for_what_is_switched_on()
    {
        Assert.Empty(new PolicySettings { AutopilotFloorGb = double.NaN, AgentLimitGb = -1 }.Problems());

        Assert.Single(new PolicySettings { AutopilotOn = true, AutopilotFloorGb = 0 }.Problems());
        Assert.Single(new PolicySettings { AgentsMayChangeWithoutAsking = true, AgentLimitGb = 0 }.Problems());
    }

    [Fact]
    public void A_floor_the_drive_can_never_reach_is_caught()
    {
        var settings = new PolicySettings { AutopilotOn = true, AutopilotFloorGb = 600 };

        Assert.Contains("can never have", Assert.Single(settings.Problems(driveSizeBytes: 500 * Gb)));
        Assert.Empty(settings.Problems(driveSizeBytes: 1000 * Gb));
    }

    [Fact]
    public void Never_touch_folders_must_be_full_paths_and_are_added_once()
    {
        using var sandbox = new SandboxDirectory();
        var folder = sandbox.CreateDirectory("photos");

        var settings = new PolicySettings()
            .WithNeverTouch(folder)
            .WithNeverTouch(folder + Path.DirectorySeparatorChar);

        Assert.Equal([folder], settings.NeverTouch);
        Assert.Empty(settings.Problems());
        Assert.Single(settings.WithNeverTouch("photos").Problems());
        Assert.Empty(settings.WithoutNeverTouch(folder).NeverTouch);
    }

    [Fact]
    public void The_explanation_says_what_will_happen_today()
    {
        var settings = new PolicySettings { AutopilotOn = true, AutopilotFloorGb = 50 };

        var below = string.Join(" ", settings.Explain(freeBytesNow: 30 * Gb, monitorRunning: true));
        var above = string.Join(" ", settings.Explain(freeBytesNow: 80 * Gb, monitorRunning: false));

        Assert.Contains("would act the next time it checks", below);
        Assert.DoesNotContain("notification area", below);
        Assert.Contains("nothing for it to do yet", above);
        Assert.Contains("notification area", above);
        Assert.Contains("never deletes anything", below);
    }

    [Fact]
    public void With_everything_off_the_explanation_promises_nothing_changes()
    {
        var text = string.Join(" ", new PolicySettings().Explain(freeBytesNow: 1, monitorRunning: false));

        Assert.Contains("Autopilot is off", text);
        Assert.Contains("must ask you before every change", text);
    }
}
