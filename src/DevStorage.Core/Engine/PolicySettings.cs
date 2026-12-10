namespace DevStorage.Core.Engine;

/// <summary>
/// The settings screen's form: the policy in the words and units a person uses
/// (gigabytes, on and off), with the checks and the "what will happen" sentence.
/// Kept out of the window so it is tested on every system.
///
/// Autopilot and AI agents share one permission in the settings file
/// (allowUnattendedReversible). The form does not hide that: turning autopilot
/// on turns the agent permission on too, and <see cref="AgentPermissionComesWithAutopilot"/>
/// lets the screen say so next to the switch.
/// </summary>
public sealed record PolicySettings
{
    public const long Gigabyte = 1024L * 1024 * 1024;

    /// <summary>What the floor box shows when autopilot has never been set.</summary>
    public const double SuggestedFloorGb = 50;

    public bool AutopilotOn { get; init; }
    public double AutopilotFloorGb { get; init; } = SuggestedFloorGb;
    public bool AgentsMayChangeWithoutAsking { get; init; }
    public double AgentLimitGb { get; init; } = Policy.Default.MaxUnattendedBytes / (double)Gigabyte;
    public IReadOnlyList<string> NeverTouch { get; init; } = [];

    /// <summary>System actions agents may apply without asking (startup switches, junk, npm tools, WSL disks).</summary>
    public IReadOnlySet<SystemActionKind> AgentActions { get; init; } = new HashSet<SystemActionKind>();

    /// <summary>True when the agent switch is on only because autopilot needs it.</summary>
    public bool AgentPermissionComesWithAutopilot => AutopilotOn;

    /// <summary>Whether agents may apply undoable plans once saved.</summary>
    public bool AgentsAllowed => AgentsMayChangeWithoutAsking || AutopilotOn;

    public static PolicySettings From(Policy policy) => new()
    {
        AutopilotOn = policy.AllowUnattendedReversible && policy.AutopilotFloorBytes > 0,
        AutopilotFloorGb = policy.AutopilotFloorBytes > 0
            ? Math.Round(policy.AutopilotFloorBytes / (double)Gigabyte, 1)
            : SuggestedFloorGb,
        // With autopilot on, the file cannot say whether agents were wanted too.
        // Assume not, so turning autopilot off never leaves agents allowed unasked.
        AgentsMayChangeWithoutAsking = policy.AllowUnattendedReversible && policy.AutopilotFloorBytes <= 0,
        AgentLimitGb = Math.Round(policy.MaxUnattendedBytes / (double)Gigabyte, 1),
        NeverTouch = policy.ExcludedPaths,
        AgentActions = policy.UnattendedActions
    };

    /// <summary>
    /// What stops these settings being saved, one sentence each. Empty when they
    /// can be. <paramref name="driveSizeBytes"/> is the size of the drive autopilot
    /// watches, when known, so a floor it can never reach is caught.
    /// </summary>
    public IReadOnlyList<string> Problems(long? driveSizeBytes = null, Wording.Say? say = null)
    {
        say ??= Wording.English;
        var problems = new List<string>();

        if (AutopilotOn)
        {
            if (!double.IsFinite(AutopilotFloorGb) || AutopilotFloorGb <= 0)
                problems.Add(say("Enter how much free space to keep, in GB, for example 50."));
            else if (driveSizeBytes is { } size && AutopilotFloorGb * Gigabyte >= size)
                problems.Add(say("The drive holds {0:0.#} GB in total, so it can never have {1:0.#} GB free. Choose a smaller number.", size / (double)Gigabyte, AutopilotFloorGb));
        }

        if (AgentsAllowed && (!double.IsFinite(AgentLimitGb) || AgentLimitGb <= 0))
            problems.Add(say("Enter the most that may change without asking, in GB, for example 20."));

        foreach (var path in NeverTouch)
        {
            if (!Path.IsPathFullyQualified(path))
                problems.Add(say("'{0}' is not a full path. Choose it with Add folder instead.", path));
        }

        return problems;
    }

    /// <summary>The policy to save. Call only when <see cref="Problems"/> is empty.</summary>
    public Policy ToPolicy() => new()
    {
        AllowUnattendedReversible = AgentsAllowed,
        MaxUnattendedBytes = AgentsAllowed ? (long)(AgentLimitGb * Gigabyte) : Policy.Default.MaxUnattendedBytes,
        AutopilotFloorBytes = AutopilotOn ? (long)(AutopilotFloorGb * Gigabyte) : 0,
        ExcludedPaths = NeverTouch
            .Select(p => p.Trim())
            .Where(p => p.Length > 0)
            .Distinct(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
            .ToList(),
        UnattendedActions = AgentActions
    };

    /// <summary>The plain name of a system action, for the settings screen and its explanation.</summary>
    public static string ActionName(SystemActionKind kind, Wording.Say say) => kind switch
    {
        SystemActionKind.StartupOff => say("turn startup programs off"),
        SystemActionKind.StartupOn => say("turn startup programs back on"),
        SystemActionKind.CleanJunk => say("move Windows junk to the Recycle Bin"),
        SystemActionKind.NpmUninstall => say("uninstall npm tools"),
        SystemActionKind.NpmInstall => say("reinstall npm tools"),
        _ => say("let WSL disks give space back (closes Linux windows)")
    };

    /// <summary>Adds a folder to the never-touch list, once.</summary>
    public PolicySettings WithNeverTouch(string folder)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var trimmed = folder.Trim().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (trimmed.Length == 0 || trimmed.EndsWith(':')) trimmed = folder.Trim();   // keep "C:\" whole
        return NeverTouch.Contains(trimmed, comparer) ? this : this with { NeverTouch = [.. NeverTouch, trimmed] };
    }

    public PolicySettings WithoutNeverTouch(string folder) =>
        this with { NeverTouch = NeverTouch.Where(p => p != folder).ToList() };

    /// <summary>
    /// What these settings will do, in plain sentences, given the free space now.
    /// <paramref name="monitorRunning"/> says whether the notification-area monitor,
    /// which is what runs autopilot, is set to run.
    /// </summary>
    public IReadOnlyList<string> Explain(long? freeBytesNow, bool monitorRunning) =>
        Explain(freeBytesNow, monitorRunning, Wording.English);

    /// <summary>The same sentences, in the words <paramref name="say"/> gives.</summary>
    public IReadOnlyList<string> Explain(long? freeBytesNow, bool monitorRunning, Wording.Say say)
    {
        var lines = new List<string>();

        if (!AutopilotOn)
        {
            lines.Add(say("Autopilot is off. Nothing changes on this computer unless you choose it."));
        }
        else
        {
            lines.Add(say("When free space drops below {0:0.#} GB, autopilot shrinks folders you have not used in a month, at most once a day, and tells you how to undo it. It never deletes anything.",
                AutopilotFloorGb));

            if (freeBytesNow is { } free)
            {
                lines.Add(free < AutopilotFloorGb * Gigabyte
                    ? say("You have {0:0.#} GB free now, which is below {1:0.#} GB, so it would act the next time it checks.", free / (double)Gigabyte, AutopilotFloorGb)
                    : say("You have {0:0.#} GB free now, so there is nothing for it to do yet.", free / (double)Gigabyte));
            }

            if (!monitorRunning)
                lines.Add(say("Autopilot only works while Sparewise runs in the notification area. Turn on \"Start in the notification area when I sign in\" below."));
        }

        if (AgentsAllowed)
        {
            lines.Add(say("AI agents you connect may make changes that can be undone, up to {0:0.#} GB at a time, without asking you. They can never delete anything for good, and changes that go to the {1} still need you.",
                AgentLimitGb, say(Wording.BinName)));
        }
        else
        {
            lines.Add(say("AI agents you connect must ask you before every change."));
        }

        if (AgentActions.Count > 0)
            lines.Add(say("AI agents may also do these without asking: {0}. Each is recorded and shown under Changes made by agents.",
                string.Join(", ", AgentActions.OrderBy(k => k).Select(k => ActionName(k, say)))));

        if (NeverTouch.Count > 0)
            lines.Add(say("{0} folder(s) will never be shrunk, set aside or deleted.", NeverTouch.Count));

        return lines;
    }
}
