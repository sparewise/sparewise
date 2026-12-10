using CommunityToolkit.Mvvm.ComponentModel;

namespace DevStorage.App.ViewModels;

/// <summary>
/// The sub-tabs of Free space now (redesign): Shrink unused folders, Free a set amount, Move folders, Linux (WSL)
/// and Docker disks, and Set aside (what can still be put back). The last three appear only when they hold something.
/// </summary>
public partial class MainViewModel
{
    public const int ShrinkTabIndex = 0, FreeTargetTabIndex = 1, MoveFoldersTabIndex = 2, WslTabIndex = 3, HeldTabIndex = 4;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShrinkTab), nameof(IsFreeTargetTab), nameof(IsMoveFoldersTab), nameof(IsWslTab), nameof(IsHeldTab))]
    private int _freeTab;

    public bool IsShrinkTab => FreeTab is not (FreeTargetTabIndex or MoveFoldersTabIndex or WslTabIndex or HeldTabIndex);
    public bool IsFreeTargetTab => FreeTab == FreeTargetTabIndex;
    public bool IsMoveFoldersTab => FreeTab == MoveFoldersTabIndex;
    public bool IsWslTab => FreeTab == WslTabIndex;
    public bool IsHeldTab => FreeTab == HeldTabIndex;
}
