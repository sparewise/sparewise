using DevStorage.Core.Analysis;
using DevStorage.Core.Cleanup;
using DevStorage.Core.Engine;

namespace DevStorage.Tests;

/// <summary>System actions against a fake PC: nothing real is switched, cleaned or uninstalled.</summary>
public sealed class SystemActionsTests
{
    private sealed class FakePc : ISystemActionHost
    {
        public List<StartupApp> StartupList =
        [
            new("Discord", @"C:\d\Update.exe", "Run", false, StartupState.On) { ApprovedList = "Run", ApprovedName = "Discord" },
            new("Teams", @"C:\t\ms-teams.exe", "Run", false, StartupState.Off) { ApprovedList = "Run", ApprovedName = "Teams" },
            new("Vendor updater", @"C:\v\u.exe", "Scheduled task", true, StartupState.On) { TaskPath = @"\Vendor\Updater" },
            new("All users thing", @"C:\a.exe", "Run", true, StartupState.On) { ApprovedList = "Run", ApprovedName = "All" }
        ];
        public List<JunkFile> JunkList = [new(JunkKind.TemporaryFile, @"C:\t\old.tmp", 1000, DateTime.UtcNow.AddDays(-30))];
        public List<NpmGlobal> NpmList = [new("jest", "30.0.4", @"C:\npm\jest", 28_000_000, null, null, 0)];
        public List<WslDistro> WslList = [new("Ubuntu", @"C:\wsl\ext4.vhdx", 40L << 30, false)];
        public List<string> Done = [];

        public IReadOnlyList<StartupApp> Startup() => StartupList;
        public bool SwitchStartup(StartupApp app, bool on)
        {
            Done.Add($"startup {app.Name} {(on ? "on" : "off")}");
            StartupList[StartupList.IndexOf(app)] = app with { State = on ? StartupState.On : StartupState.Off };
            return true;
        }
        public IReadOnlyList<JunkFile> Junk() => JunkList;
        public JunkCleanResult CleanJunk(IReadOnlyList<JunkFile> files)
        {
            Done.Add("junk " + files.Count);
            JunkList = [];
            return new(files.Count, files.Sum(f => f.Bytes), 0);
        }
        public IReadOnlyList<NpmGlobal> Npm() => NpmList;
        public Task<bool> NpmUninstall(NpmGlobal package)
        {
            Done.Add("npm uninstall " + package.Name);
            NpmList.Remove(package);
            return Task.FromResult(true);
        }
        public Task<bool> NpmInstall(string nameAtVersion)
        {
            Done.Add("npm install " + nameAtVersion);
            var at = nameAtVersion.LastIndexOf('@');
            NpmList.Add(new(nameAtVersion[..at], nameAtVersion[(at + 1)..], @"C:\npm\x", 1, null, null, 0));
            return Task.FromResult(true);
        }
        public (long MaxBytes, long UsedBytes)? Overflow;
        public (long MaxBytes, long UsedBytes)? BinOverflow(string driveRoot, long addBytes) => Overflow;
        public IReadOnlyList<WslDistro> Wsl() => WslList;
        public Task<bool> WslSparse(string name)
        {
            Done.Add("wsl " + name);
            WslList = [WslList[0] with { Sparse = true }];
            return Task.FromResult(true);
        }
    }

    private static Policy Allow(params SystemActionKind[] kinds) => Policy.Default with { UnattendedActions = kinds.ToHashSet() };

    [Fact]
    public async Task An_npm_install_in_an_edited_plan_file_is_refused_when_applied()
    {
        // The planner refuses these; a saved plan is a file, so applying checks again before anything runs.
        var pc = new FakePc();
        using var box = new SandboxDirectory();
        var now = DateTime.UtcNow;
        foreach (var target in new[] { "left-pad@1.3.0", "x & calc@1.0.0", "jest@30.0.4 & calc" })
        {
            var forged = new SystemActionPlan(Guid.NewGuid().ToString("N"), now, now.AddHours(1),
                [new SystemActionStep(SystemActionKind.NpmInstall, target, 0, "")]);

            var result = await SystemActions.ApplyAsync(forged, Allow(SystemActionKind.NpmInstall), false, pc, new SystemActionStore(box.Root), "agent", "");

            Assert.Equal(StepStatus.Failed, Assert.Single(result.Run!.Steps).Status);
        }
        Assert.DoesNotContain(pc.Done, d => d.StartsWith("npm install"));
    }

    [Fact]
    public void Available_lists_only_what_can_be_changed_without_administrator_rights()
    {
        var available = SystemActions.Available(new FakePc());
        Assert.Equal(["startup-off:Discord", "startup-on:Teams", "clean-junk:all", "npm-uninstall:jest", "wsl-sparse:Ubuntu"],
            available.Select(a => SystemActions.Code(a.Kind) + ":" + a.Target));
    }

    [Fact]
    public void A_plan_with_any_problem_plans_nothing_and_says_what_is_wrong()
    {
        var (plan, problems) = SystemActions.Plan(["startup-off:Discord", "startup-off:Teams", "startup-off:Vendor updater",
            "startup-off:Nope", "npm-uninstall:left-pad", "reboot", "npm-install:jest", "wsl-sparse:Debian"], new FakePc());

        Assert.Null(plan);
        Assert.Equal(
        [
            "'Teams' is already off.",
            "'Vendor updater' needs administrator rights or Windows' own settings to change; a person does it in the window.",
            "No startup program named 'Nope'.",
            "No npm tool named 'left-pad' is installed.",
            "'reboot' is not an action. Use one of: startup-off, startup-on, clean-junk, npm-uninstall, npm-install, wsl-sparse, cache-unused, model-share.",
            "npm-install needs name@version, such as jest@29.7.0; 'jest' is not.",
            "No WSL distribution named 'Debian'."
        ], problems);
    }

    [Fact]
    public async Task Npm_install_puts_back_only_what_this_app_uninstalled()
    {
        var pc = new FakePc();
        using var box = new SandboxDirectory();
        var store = new SystemActionStore(box.Root);

        var (_, before) = SystemActions.Plan(["npm-install:jest@30.0.4"], pc, reinstallable: store.Reinstallable());
        Assert.Equal("npm-install only puts back a tool this app uninstalled; jest@30.0.4 was not.", Assert.Single(before));

        var (uninstall, _) = SystemActions.Plan(["npm-uninstall:jest"], pc);
        await SystemActions.ApplyAsync(uninstall!, Allow(SystemActionKind.NpmUninstall), false, pc, store, "agent", "");

        Assert.Equal(new HashSet<string> { "jest@30.0.4" }, store.Reinstallable());
        var (back, problems) = SystemActions.Plan(["npm-install:jest@30.0.4"], pc, reinstallable: store.Reinstallable());
        Assert.Empty(problems);
        Assert.NotNull(back);
        var (other, _) = SystemActions.Plan(["npm-install:jest@99.0.0"], pc, reinstallable: store.Reinstallable());
        Assert.Null(other);
    }

    [Fact]
    public void All_users_startup_entries_are_refused()
    {
        var (_, problems) = SystemActions.Plan(["startup-off:All users thing"], new FakePc());
        Assert.Contains("needs administrator rights", Assert.Single(problems));
    }

    [Fact]
    public async Task Without_the_policy_nothing_runs_and_the_refusal_names_the_policy_line()
    {
        var pc = new FakePc();
        using var box = new SandboxDirectory();
        var store = new SystemActionStore(box.Root);
        var (plan, _) = SystemActions.Plan(["startup-off:Discord", "clean-junk"], pc);

        var result = await SystemActions.ApplyAsync(plan!, Allow(SystemActionKind.StartupOff), false, pc, store, "agent", "tidy");

        Assert.False(result.Applied);
        Assert.Contains("\"unattendedActions\": [\"clean-junk\"]", result.Refusal);
        Assert.Contains("sparewise actions apply " + plan!.Id, result.Refusal);
        Assert.Empty(pc.Done);
        Assert.Empty(store.Runs());
    }

    [Fact]
    public async Task An_agent_never_clears_junk_into_a_bin_that_would_overflow()
    {
        var pc = new FakePc { Overflow = (10L << 30, 10L << 30) };
        using var box = new SandboxDirectory();
        var (plan, _) = SystemActions.Plan(["clean-junk"], pc);

        var result = await SystemActions.ApplyAsync(plan!, Allow(SystemActionKind.CleanJunk), false, pc, new SystemActionStore(box.Root), "agent", "tidy");

        var step = Assert.Single(result.Run!.Steps);
        Assert.Equal(StepStatus.Skipped, step.Status);
        Assert.Contains("would overflow", step.Detail);
        Assert.Empty(pc.Done);
    }

    [Fact]
    public async Task Allowed_actions_run_are_recorded_with_who_and_why_and_can_be_undone()
    {
        var pc = new FakePc();
        using var box = new SandboxDirectory();
        var store = new SystemActionStore(box.Root);
        var (plan, _) = SystemActions.Plan(["startup-off:Discord", "npm-uninstall:jest", "clean-junk", "wsl-sparse:Ubuntu"], pc);

        var result = await SystemActions.ApplyAsync(plan!, Allow(Enum.GetValues<SystemActionKind>()), false, pc, store, "Claude Code", "Free space before the build");

        Assert.True(result.Applied);
        Assert.Equal(["startup Discord off", "npm uninstall jest", "junk 1", "wsl Ubuntu"], pc.Done);
        var run = Assert.Single(store.Runs());
        Assert.Equal("Claude Code", run.By);
        Assert.Equal("Free space before the build", run.Reason);
        Assert.All(run.Steps, s => Assert.Equal(StepStatus.Done, s.Status));
        Assert.Equal([(SystemActionKind.NpmInstall, "jest@30.0.4"), (SystemActionKind.StartupOn, "Discord")], run.UndoSteps);

        pc.Done.Clear();
        var undo = await SystemActions.UndoAsync(run, pc, store, "Claude Code");

        Assert.True(undo.Applied);
        Assert.Equal(["npm install jest@30.0.4", "startup Discord on"], pc.Done);
        Assert.Equal(2, store.Runs().Count);
    }

    [Fact]
    public async Task A_person_confirming_needs_no_policy()
    {
        var pc = new FakePc();
        using var box = new SandboxDirectory();
        var (plan, _) = SystemActions.Plan(["startup-off:Discord"], pc);

        var result = await SystemActions.ApplyAsync(plan!, Policy.Default, true, pc, new SystemActionStore(box.Root), "a person", "");

        Assert.True(result.Applied);
        Assert.Equal(["startup Discord off"], pc.Done);
    }

    [Fact]
    public async Task Each_step_is_checked_again_when_it_runs()
    {
        var pc = new FakePc();
        using var box = new SandboxDirectory();
        var (plan, _) = SystemActions.Plan(["startup-off:Discord", "npm-uninstall:jest"], pc);
        pc.StartupList[0] = pc.StartupList[0] with { State = StartupState.Off };   // the person turned it off meanwhile
        pc.NpmList.Clear();                                                       // and uninstalled jest

        var result = await SystemActions.ApplyAsync(plan!, Allow(SystemActionKind.StartupOff, SystemActionKind.NpmUninstall), false, pc,
            new SystemActionStore(box.Root), "agent", "");

        Assert.Empty(pc.Done);
        Assert.All(result.Run!.Steps, s => Assert.Equal(StepStatus.Skipped, s.Status));
        Assert.Empty(result.Run.UndoSteps);
    }

    [Fact]
    public async Task An_expired_plan_is_refused()
    {
        var pc = new FakePc();
        using var box = new SandboxDirectory();
        var (plan, _) = SystemActions.Plan(["startup-off:Discord"], pc, DateTime.UtcNow.AddHours(-1));

        var result = await SystemActions.ApplyAsync(plan!, Allow(SystemActionKind.StartupOff), false, pc, new SystemActionStore(box.Root), "agent", "");

        Assert.False(result.Applied);
        Assert.Contains("expired", result.Refusal);
        Assert.Empty(pc.Done);
    }

    [Fact]
    public async Task Only_one_change_runs_at_a_time()
    {
        var pc = new FakePc();
        using var box = new SandboxDirectory();
        var store = new SystemActionStore(box.Root);
        var (plan, _) = SystemActions.Plan(["startup-off:Discord"], pc);

        using (store.TryLock())
        {
            var result = await SystemActions.ApplyAsync(plan!, Allow(SystemActionKind.StartupOff), false, pc, store, "agent", "");
            Assert.False(result.Applied);
            Assert.Contains("Another change is running", result.Refusal);
        }
        Assert.Empty(pc.Done);
        Assert.True((await SystemActions.ApplyAsync(plan!, Allow(SystemActionKind.StartupOff), false, pc, store, "agent", "")).Applied);
    }

    [Fact]
    public void Plans_and_runs_survive_a_round_trip_and_odd_ids_are_not_looked_up()
    {
        using var box = new SandboxDirectory();
        var store = new SystemActionStore(box.Root);
        var (plan, _) = SystemActions.Plan(["npm-uninstall:jest", "clean-junk"], new FakePc());
        store.SavePlan(plan!);

        var loaded = store.LoadPlan(plan!.Id)!;
        Assert.Equal(plan.Steps, loaded.Steps);
        Assert.Equal(plan.ExpiresUtc, loaded.ExpiresUtc);
        Assert.Null(store.LoadPlan(@"..\..\policy"));
        Assert.Null(store.LoadRun("not-an-id"));
    }

    [Fact]
    public void The_policy_file_carries_unattended_actions_and_an_unknown_one_fails_closed()
    {
        using var box = new SandboxDirectory();
        var path = Path.Combine(box.Root, "policy.json");

        Assert.Null(PolicyFile.Save(path, Allow(SystemActionKind.StartupOff, SystemActionKind.CleanJunk)));
        var (policy, problem) = PolicyFile.Inspect(path);
        Assert.Null(problem);
        Assert.Equal(new HashSet<SystemActionKind> { SystemActionKind.StartupOff, SystemActionKind.CleanJunk }, policy.UnattendedActions);

        File.WriteAllText(path, """{"allowUnattendedReversible": true, "unattendedActions": ["startup-off", "format-disk"]}""");
        (policy, problem) = PolicyFile.Inspect(path);
        Assert.Contains("format-disk", problem);
        Assert.Empty(policy.UnattendedActions);
        Assert.False(policy.AllowUnattendedReversible);
    }

    [Fact]
    public void The_settings_screen_keeps_unattended_actions_and_says_what_they_allow()
    {
        var settings = PolicySettings.From(Allow(SystemActionKind.StartupOff));
        Assert.Equal([SystemActionKind.StartupOff], settings.ToPolicy().UnattendedActions);
        Assert.Contains(settings.Explain(null, true), l => l.Contains("turn startup programs off"));
    }
}

public sealed class StartupProgramMissingTests
{
    [Theory]
    [InlineData(@"""C:\Gone\App.exe"" --tray", true)]
    [InlineData(@"C:\Gone\App.exe --tray", true)]
    [InlineData(@"""C:\Here\App.exe""", false)]
    [InlineData("app.exe --tray", false)]          // found on PATH: never called missing
    [InlineData("", false)]
    public void A_program_named_by_full_path_that_is_gone_is_missing(string command, bool missing)
    {
        var app = new DevStorage.Core.Analysis.StartupApp("App", command, "Run", false, DevStorage.Core.Analysis.StartupState.On);
        Assert.Equal(missing, app.ProgramMissing(p => p.StartsWith(@"C:\Here", StringComparison.OrdinalIgnoreCase)));
    }
}

public sealed class StartupDisplayNameTests
{
    [Theory]
    [InlineData("com.todesktop.25020447d4kq915", @"C:\Users\u\AppData\Local\Programs\Perplexity\Perplexity.exe", "Perplexity")]
    [InlineData("Discord", @"C:\d\Update.exe --processStart Discord.exe", "Discord")]
    [InlineData("Microsoft.Lists", @"C:\x\lists.exe", "Microsoft.Lists")]   // one dot: a real name, kept
    [InlineData("com.vendor.app", "", "com.vendor.app")]                      // no program to name it by
    public void An_id_style_entry_is_shown_by_its_program_name(string entry, string command, string expected) =>
        Assert.Equal(expected, DevStorage.Core.Analysis.StartupApps.DisplayName(entry, command));
}

public sealed class CacheUnusedActionTests
{
    private sealed class Host : ISystemActionHost
    {
        public List<CacheAge> Caches { get; } = [new("npm-cache", "npm cache", @"C:\npm", 10, 7, 3, 90)];
        public int Cleared;
        public IReadOnlyList<StartupApp> Startup() => [];
        public bool SwitchStartup(StartupApp app, bool on) => false;
        public IReadOnlyList<DevStorage.Core.Cleanup.JunkFile> Junk() => [];
        public DevStorage.Core.Cleanup.JunkCleanResult CleanJunk(IReadOnlyList<DevStorage.Core.Cleanup.JunkFile> files) => new(0, 0, 0);
        public IReadOnlyList<NpmGlobal> Npm() => [];
        public Task<bool> NpmUninstall(NpmGlobal package) => Task.FromResult(false);
        public Task<bool> NpmInstall(string nameAtVersion) => Task.FromResult(false);
        public IReadOnlyList<WslDistro> Wsl() => [];
        public Task<bool> WslSparse(string name) => Task.FromResult(false);
        public IReadOnlyList<CacheAge> UnusedCaches() => Caches;
        public (DevStorage.Core.Cleanup.HeldItem? Held, string? Problem) ClearUnused(CacheAge age)
        {
            Cleared++;
            return (new DevStorage.Core.Cleanup.HeldItem { Id = "h1", OriginalPath = age.Path, HeldPath = "x", DisplayName = age.Name, Bytes = age.StaleBytes,
                HeldAtUtc = DateTime.UtcNow, ExpiresAtUtc = DateTime.UtcNow.AddDays(14), State = DevStorage.Core.Cleanup.HoldState.Held }, null);
        }
    }

    [Fact]
    public async Task An_agent_clears_the_unused_part_only_when_the_policy_allows_it()
    {
        var host = new Host();
        var store = new SystemActionStore(Path.Combine(Path.GetTempPath(), "sa-" + Guid.NewGuid().ToString("N")));
        var (plan, problems) = SystemActions.Plan(["cache-unused:npm-cache"], host);
        Assert.Empty(problems);

        var refused = await SystemActions.ApplyAsync(plan!, Policy.Default, false, host, store, "agent", "test");
        Assert.False(refused.Applied);
        Assert.Equal(0, host.Cleared);

        var allowed = Policy.Default with { UnattendedActions = new HashSet<SystemActionKind> { SystemActionKind.CacheUnused } };
        var done = await SystemActions.ApplyAsync(plan!, allowed, false, host, store, "agent", "test");
        Assert.Equal(StepStatus.Done, Assert.Single(done.Run!.Steps).Status);
        Assert.Contains("sparewise undo h1", done.Run.Steps[0].Detail);
    }

    [Fact]
    public void A_cache_with_no_unused_part_cannot_be_planned() =>
        Assert.Contains("No unused part", Assert.Single(SystemActions.Plan(["cache-unused:pip-cache"], new Host()).Problems));
}

public sealed class ModelShareActionTests
{
    private sealed class Host : ISystemActionHost
    {
        public List<ModelCopy> Copies { get; } = [new("Ollama", "llama3", @"C:\o\blob", "LM Studio", "pub/llama3", @"C:\lm\m.gguf", 5_000_000_000, "abc")];
        public int Shared;
        public IReadOnlyList<StartupApp> Startup() => [];
        public bool SwitchStartup(StartupApp app, bool on) => false;
        public IReadOnlyList<DevStorage.Core.Cleanup.JunkFile> Junk() => [];
        public DevStorage.Core.Cleanup.JunkCleanResult CleanJunk(IReadOnlyList<DevStorage.Core.Cleanup.JunkFile> files) => new(0, 0, 0);
        public IReadOnlyList<NpmGlobal> Npm() => [];
        public Task<bool> NpmUninstall(NpmGlobal package) => Task.FromResult(false);
        public Task<bool> NpmInstall(string nameAtVersion) => Task.FromResult(false);
        public IReadOnlyList<WslDistro> Wsl() => [];
        public Task<bool> WslSparse(string name) => Task.FromResult(false);
        public IReadOnlyList<ModelCopy> ModelCopies() => Copies;
        public string? ShareModel(ModelCopy copy, string runId) { Shared++; return null; }
    }

    [Fact]
    public async Task Models_are_stored_once_by_an_agent_only_when_allowed()
    {
        var host = new Host();
        var store = new SystemActionStore(Path.Combine(Path.GetTempPath(), "ms-" + Guid.NewGuid().ToString("N")));
        var (plan, _) = SystemActions.Plan(["model-share"], host);

        Assert.False((await SystemActions.ApplyAsync(plan!, Policy.Default, false, host, store, "agent", "t")).Applied);
        Assert.Equal(0, host.Shared);

        var allowed = Policy.Default with { UnattendedActions = new HashSet<SystemActionKind> { SystemActionKind.ModelShare } };
        var run = (await SystemActions.ApplyAsync(plan!, allowed, false, host, store, "agent", "t")).Run!;
        Assert.Equal(StepStatus.Done, run.Steps[0].Status);
        Assert.Contains("models unshare", run.Steps[0].Detail);
    }
}
