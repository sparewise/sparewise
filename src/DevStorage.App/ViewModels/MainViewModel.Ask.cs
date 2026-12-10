using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DevStorage.Core.Analysis;
using DevStorage.Core.Engine;
using DevStorage.Core.Locations;
using DevStorage.Core.Models;

namespace DevStorage.App.ViewModels;

/// <summary>
/// "Ask about my drive" on Home: a typed question is matched by rules (AskRouter)
/// to something the app answers from its own read-only checks, with one button to
/// the place to act. Works offline in every language; no question leaves the PC;
/// nothing is ever deleted from here.
/// </summary>
public sealed partial class MainViewModel
{
    [ObservableProperty] private string _askQuestion = "";
    [ObservableProperty] private string _askAnswer = "";
    [ObservableProperty] private string _askActionLabel = "";
    [ObservableProperty] private bool _hasAskAction;
    [ObservableProperty] private bool _hasAskAnswer;
    private AppSection? _askTarget;

    /// <summary>The keyword lists, in English and in the window's language.</summary>
    private static IEnumerable<(AskTopic, string)> AskKeywords() =>
        AskRouter.English.Select(k => (k.Topic, k.Keywords + "," + TranslatedKeywords(k.Topic)));

    // Each list is translated whole, so translators give the words people in their language actually type.
    private static string TranslatedKeywords(AskTopic topic) => topic switch
    {
        AskTopic.PhoneBackups => Localizer.T("iphone,ipad,phone backup,itunes,apple devices"),
        AskTopic.StorageSense => Localizer.T("storage sense,automatic cleanup,clean automatically"),
        AskTopic.WindowsUpdate => Localizer.T("windows update,update failed,can't update,cannot update,won't update,not updating"),
        AskTopic.Containers => Localizer.T("docker,wsl,vhdx,virtual disk,virtual machine,container"),
        AskTopic.Slow => Localizer.T("slow,faster,speed up,laggy,freez,hangs,memory,sluggish"),
        AskTopic.AiModels => Localizer.T("ai model,ollama,hugging face,lm studio,models,llm"),
        AskTopic.Backup => Localizer.T("backup,back up,backed up,onedrive,file history,lose my"),
        AskTopic.Apps => Localizer.T("uninstall,apps,programs,installed,startup"),
        AskTopic.Biggest => Localizer.T("biggest,largest,large files,big files,duplicates,photos"),
        AskTopic.WhyFull => Localizer.T("why,full,filling,grow,grew,where did,what is using,what takes"),
        _ => Localizer.T("free up,free space,make room,clean,clear,delete,remove,how much")
    };

    [RelayCommand]
    private void Ask()
    {
        var route = AskRouter.Route(AskQuestion, AskKeywords());
        (string answer, string? action, AppSection? target) = route.Topic switch
        {
            AskTopic.WhatIsFolder => AnswerFolder(route.Path!),
            AskTopic.WhyFull => (FillCauseSentence() is { Length: > 0 } cause
                    ? cause
                    : Localizer.T("The app needs scans on a few different days to see what is growing. Meanwhile, Can it come back and the drive map show where the space is now."),
                Localizer.T("Open the drive map"), AppSection.DriveMap),
            AskTopic.FreeSpace => Rows.Count > 0
                ? (Localizer.F("You can free {0} now: caches that rebuild by themselves. They go to the Recycle Bin, and you confirm first.",
                    LocationRowViewModel.FormatSize(Rows.Where(r => r.CanDelete).Sum(r => r.SizeBytes))), Localizer.T("See caches"), AppSection.Overview)
                : (Localizer.T("Run Smart Scan first: it finds what can be freed in about half a minute."), null, null),
            AskTopic.Backup => (BackupStatus is { Length: > 0 } status ? status : BackupNamesOnly(), Localizer.T("Set up backup"), null),
            AskTopic.Biggest => (Localizer.T("Open the drive map, choose a folder, then Largest files here or Find duplicates here."), Localizer.T("Open the drive map"), AppSection.DriveMap),
            AskTopic.Apps => (Localizer.T("Installed apps lists every program by size and when you last used it, with its own uninstaller."), Localizer.T("See apps"), AppSection.Apps),
            AskTopic.AiModels => Rows.Count > 0
                ? (Localizer.F("{0} of AI models", LocationRowViewModel.FormatSize(Rows.Where(r => r.Category == nameof(ArtifactCategory.AiModels)).Sum(r => r.SizeBytes))),
                    Localizer.T("See caches"), AppSection.Overview)
                : (Localizer.T("Run Smart Scan first: it finds what can be freed in about half a minute."), null, null),
            AskTopic.PhoneBackups => (PhoneBackupsStatus is { Length: > 0 } phones ? phones : Localizer.T("Windows extras lists iPhone and iPad backups with their device and date."),
                Localizer.T("See Windows extras"), AppSection.WindowsExtras),
            AskTopic.StorageSense => (ReadStorageSense() switch
                {
                    DevStorage.Core.Budgets.StorageSenseState.On => Localizer.T("Windows Storage Sense is on: Windows empties temporary files and old Recycle Bin items by itself."),
                    DevStorage.Core.Budgets.StorageSenseState.Off => Localizer.T("Windows Storage Sense is off. Turned on, Windows empties temporary files and old Recycle Bin items by itself, so they never pile up."),
                    _ => Localizer.T("Storage Sense lets Windows empty temporary files and old Recycle Bin items by itself. Open it to see whether it is on.")
                }, Localizer.T("Open Storage Sense"), null),
            AskTopic.WindowsUpdate => AnswerWindowsUpdate(),
            AskTopic.Slow => ((HasSlow ? SlowText
                : Localizer.T("Nothing found that slows this PC: the drive has room, memory has room, it restarted recently and few programs start with Windows."))
                + (TopMemoryUsers() is { Length: > 0 } top ? "\n" + Localizer.F("Using the most memory now: {0}.", top) : ""), null, null),
            AskTopic.Containers => Rows.Count > 0
                ? (Localizer.F("{0} is in containers and virtual disks (Docker, WSL, virtual machines). Their disk files never shrink by themselves, even after you delete things inside them.",
                    LocationRowViewModel.FormatSize(Rows.Where(r => r.Category == nameof(ArtifactCategory.Containers)).Sum(r => r.SizeBytes))),
                    Localizer.T("See caches"), AppSection.Overview)
                : (Localizer.T("Run Smart Scan first: it finds what can be freed in about half a minute."), null, null),
            _ => (Localizer.T("I can answer questions like: Why is my drive full? How much can I free up? Am I backed up? What is C:\\Windows\\WinSxS? Which apps take the most space?"), null, null)
        };

        AskAnswer = answer;
        HasAskAnswer = true;
        _askTarget = target;
        _askTopic = route.Topic;
        AskActionLabel = action ?? "";
        HasAskAction = action is not null;
    }

    private AskTopic _askTopic;

    /// <summary>From Windows Update's own log: did an update fail because the drive was full, and how much room it still needs.</summary>
    private (string, string?, AppSection?) AnswerWindowsUpdate()
    {
        var need = _updateRoom ?? (ReadSystemDrive() is { } drive ? UpdateRoom.Check(UpdateHistory(), drive.FreeBytes, DateTime.UtcNow) : null);
        if (need is null)
            return (Localizer.T("Windows Update has not failed for lack of space in the last 30 days."), Localizer.T("Open Windows Update"), null);
        if (need.ShortfallBytes == 0)
            return (Localizer.T("An update could not install earlier because the drive was full. There is room now: try Windows Update again."), Localizer.T("Open Windows Update"), null);

        // Free space now, with the room still needed filled in: the same plan and questions as typing it there.
        FreeTargetGb = Math.Ceiling(need.ShortfallBytes / (1024.0 * 1024 * 1024)).ToString(System.Globalization.CultureInfo.CurrentCulture);
        return (Localizer.F("An update could not install on {0} because the drive was full. It needs about {1} more free space.",
                need.FailedUtc.ToLocalTime().ToString("d", System.Globalization.CultureInfo.CurrentCulture), LocationRowViewModel.FormatSize(need.ShortfallBytes)),
            Localizer.T("Make room"), AppSection.FreeSpace);
    }

    private (string, string?, AppSection?) AnswerFolder(string path)
    {
        var e = FolderGuide.Explain(path, Locations, FolderPathResolver, Localizer.F);
        if (e is null)
            return (Localizer.F("{0} is not a folder the app knows, so it does not guess. Open it on the drive map to see what is inside.", path),
                Localizer.T("Open the drive map"), AppSection.DriveMap);
        var verdict = e.Verdict switch
        {
            FolderVerdict.SafeToClear => Localizer.T("Rebuilds itself"),
            FolderVerdict.UseItsTool => Localizer.T("Remove with its tool"),
            FolderVerdict.Yours => Localizer.T("Your files"),
            _ => Localizer.T("Leave to Windows")
        };
        return ($"{e.Title} ({verdict}): {e.What}", null, null);
    }

    /// <summary>Backups by folder name, when the drive has not been checked yet (no sizes).</summary>
    private string BackupNamesOnly()
    {
        var folders = BackupCheck.Check(PersonalFolders(), OneDriveRoots(), FileHistoryLastBackup(), DateTime.UtcNow);
        var none = folders.Where(f => f.Kind == BackupKind.NoneSeen).Select(f => FolderLabel(f.Name)).ToList();
        var seen = folders.Where(f => f.Kind != BackupKind.NoneSeen).Select(f => FolderLabel(f.Name)).ToList();
        var lines = new List<string>();
        if (none.Count > 0) lines.Add(Localizer.F("No backup the app can see: {0}.", string.Join(", ", none)));
        if (seen.Count > 0) lines.Add(Localizer.F("Backed up: {0}.", string.Join(", ", seen)));
        return string.Join(" ", lines);
    }

    [RelayCommand]
    private void DoAskAction()
    {
        if (_askTopic == AskTopic.WindowsUpdate && _askTarget == AppSection.FreeSpace)
        {
            Navigate(AppSection.FreeSpace);
            if (PlanFreeTargetCommand.CanExecute(null)) PlanFreeTargetCommand.Execute(null);
            return;
        }
        if (_askTarget is { } section) { Navigate(section); return; }
        if (_askTopic == AskTopic.Backup && !StartProgram("ms-settings:backup", "")) StatusText = Localizer.F("Could not open {0}.", "ms-settings:backup");
        if (_askTopic == AskTopic.StorageSense) OpenStorageSenseCommand.Execute(null);
        if (_askTopic == AskTopic.WindowsUpdate && !StartProgram("ms-settings:windowsupdate", "")) StatusText = Localizer.F("Could not open {0}.", "ms-settings:windowsupdate");
    }

    /// <summary>The three programs using the most memory now, AI agents counted with what they started. Replaceable for tests.</summary>
    public Func<string> TopMemoryUsers { get; init; } = () =>
    {
        var users = DevStorage.Core.Analysis.MemoryReport.Group(DevStorage.Core.Analysis.MemoryHistory.ReadProcesses(), new HashSet<string>(), top: 3);
        return string.Join(", ", users.Select(u => $"{u.Name} {LocationRowViewModel.FormatSize(u.Bytes)}"));
    };
}
