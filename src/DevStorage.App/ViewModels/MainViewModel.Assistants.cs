using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Diagnostics;
using DevStorage.Core.Engine;

namespace DevStorage.App.ViewModels;

/// <summary>One AI assistant in Settings, with whether it can use this app.</summary>
public sealed record AssistantRowViewModel(Assistant Assistant, AssistantState State, string StateText, string ActionLabel, bool CanAct)
{
    /// <summary>What a screen reader says for this row.</summary>
    public override string ToString() => Assistant.Name + ", " + StateText;
}

/// <summary>
/// "Connect AI assistants" in Settings (AssistantConnect): one click adds this app
/// to Claude, Cursor or VS Code (GitHub Copilot) as a tool they can call, after
/// showing exactly what is written; Claude Code gets a command to copy. What an
/// assistant may then do is still set by the switches above (agents ask before
/// every change unless the person allows otherwise).
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The assistants and their settings files; generated ones in tests.</summary>
    public Func<IReadOnlyList<Assistant>> Assistants { get; init; } = AssistantConnect.Known;

    /// <summary>The command-line tool assistants start; it ships next to the app.</summary>
    public string CliPath { get; init; } =
        DevStorage.Core.StorePackage.LastingPath("sparewise.exe", Path.Combine(AppContext.BaseDirectory, "sparewise.exe"));

    public ObservableCollection<AssistantRowViewModel> AssistantRows { get; } = [];
    [ObservableProperty] private string _assistantsNote = "";

    private void RefreshAssistants()
    {
        AssistantRows.Clear();
        var cliThere = File.Exists(CliPath);
        foreach (var a in Assistants())
        {
            var state = AssistantConnect.StateOf(a);
            AssistantRows.Add(new AssistantRowViewModel(a, state,
                state switch
                {
                    AssistantState.Connected => Localizer.T("Connected: it can use Sparewise."),
                    AssistantState.NotConnected => Localizer.T("Not connected."),
                    AssistantState.Unreadable => Localizer.T("Its settings file could not be read, so it is left alone."),
                    _ => Localizer.T("Not installed on this PC.")
                },
                state == AssistantState.Connected ? Localizer.T("Disconnect") : Localizer.T("Connect"),
                cliThere && state is AssistantState.Connected or AssistantState.NotConnected));
        }
        // Nothing to connect: say plainly that this tab is only for people who use one, so nobody thinks they must set it up.
        if (AssistantRows.Count > 0 && AssistantRows.All(r => r.State == AssistantState.NotInstalled))
        {
            AssistantsNote = Localizer.T("No AI assistant was found on this PC. This tab is only for people who use Claude, Cursor or VS Code; Sparewise needs nothing here.");
            return;
        }
        AssistantsNote = cliThere
            ? Localizer.T("Connected assistants can read and plan. Changes follow the switch above: unless you allow it, they ask you before every change, and they can never delete anything for good.")
            : Localizer.T("The command-line tool was not found next to the app, so assistants could not start it. Install Sparewise with its installer to connect them.");
    }

    [RelayCommand]
    private void ToggleAssistant(AssistantRowViewModel? row)
    {
        if (row is null || !row.CanAct) return;
        var a = row.Assistant;

        string? problem;
        if (row.State == AssistantState.Connected)
        {
            if (!_confirmation.Confirm(Localizer.F("Disconnect {0}", a.Name),
                    Localizer.F("This removes Sparewise from {0}'s settings ({1}) and changes nothing else. A copy of the file is kept first.", a.Name, a.ConfigPath)))
                return;
            problem = AssistantConnect.Disconnect(a);
        }
        else
        {
            var entry = AssistantConnect.EntryFor(a, CliPath).ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            if (!_confirmation.Confirm(Localizer.F("Connect {0}", a.Name),
                    Localizer.F("This adds Sparewise to {0}'s settings ({1}) as \"{2}\":", a.Name, a.ConfigPath, AssistantConnect.EntryName) + "\n\n" + entry + "\n\n" +
                    Localizer.T("Nothing else in the file changes, and a copy of it is kept first (comments in it are not kept in the new file). Restart the assistant to see it.")))
                return;
            problem = AssistantConnect.Connect(a, CliPath);
        }

        if (problem is null) AppLog.Info($"Assistant {a.Id}: {(row.State == AssistantState.Connected ? "disconnected" : "connected")}");
        StatusText = problem is null
            ? (row.State == AssistantState.Connected ? Localizer.F("{0} no longer uses Sparewise.", a.Name) : Localizer.F("{0} can use Sparewise after it restarts.", a.Name))
            : Localizer.F("{0} was not changed: {1}", a.Name, problem);
        RefreshAssistants();
    }

    [RelayCommand]
    private void CopyClaudeCodeCommand()
    {
        _clipboard.SetText(AssistantConnect.ClaudeCodeCommand(CliPath));
        StatusText = Localizer.T("Copied the command for Claude Code. Paste it into a terminal to connect it.");
    }

    [RelayCommand]
    private void CopyCodexCommand()
    {
        _clipboard.SetText(AssistantConnect.CodexCommand(CliPath));
        StatusText = Localizer.T("Copied the command for Codex. Paste it into a terminal, then restart Codex or the ChatGPT app.");
    }
}
