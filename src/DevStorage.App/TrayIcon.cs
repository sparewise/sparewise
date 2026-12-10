using System.Runtime.InteropServices;
using DevStorage.Core.Diagnostics;
using System.Windows.Controls;
using System.Windows.Interop;

namespace DevStorage.App;

public enum TrayTipIcon { Info = 1, Warning = 2 }

/// <summary>
/// The notification-area icon, through Windows' own Shell_NotifyIcon. Windows Forms' NotifyIcon did the same
/// but brought all of Windows Forms (about 19 MB) into the package for this one control. The menu is WPF's.
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private const int WM_APP_TRAY = 0x8000 + 1;
    private const int WM_LBUTTONDBLCLK = 0x0203, WM_RBUTTONUP = 0x0205, NIN_BALLOONUSERCLICK = 0x0405;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2;
    private const uint NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4, NIF_INFO = 0x10;

    private readonly HwndSource _window;
    private readonly nint _hIcon;
    private readonly bool _ownsIcon;
    private readonly uint _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
    private string _text = "Sparewise";
    private bool _added;

    public event Action? DoubleClick;
    public event Action? BalloonTipClicked;
    public ContextMenu Menu { get; } = new();

    public TrayIcon(string text)
    {
        // A hidden top-level window (not message-only, which never hears TaskbarCreated) receives the icon's messages.
        _window = new HwndSource(new HwndSourceParameters("SparewiseTray") { WindowStyle = 0, Width = 0, Height = 0 });
        _window.AddHook(Hook);
        (_hIcon, _ownsIcon) = LoadIcon();
        _text = text;
        Add();
    }

    public string Text
    {
        get => _text;
        set { _text = value; Send(NIM_MODIFY, NIF_TIP); }
    }

    public void ShowBalloonTip(string title, string text, TrayTipIcon icon)
    {
        var data = Data(NIF_INFO);
        data.szInfoTitle = Clip(title, 63);
        data.szInfo = Clip(text, 255);
        data.dwInfoFlags = (uint)icon;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private void Add()
    {
        var data = Data(NIF_MESSAGE | NIF_ICON | NIF_TIP);
        _added = Shell_NotifyIcon(NIM_ADD, ref data);
        AppLog.Info(_added ? "Tray icon added" : "Tray icon could not be added");
    }

    private void Send(uint message, uint flags)
    {
        if (!_added) return;
        var data = Data(flags);
        Shell_NotifyIcon(message, ref data);
    }

    private NOTIFYICONDATA Data(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _window.Handle,
        uID = 1,
        uFlags = flags | NIF_MESSAGE | NIF_ICON | NIF_TIP,
        uCallbackMessage = WM_APP_TRAY,
        hIcon = _hIcon,
        szTip = Clip(_text, 127),
        szInfo = "",
        szInfoTitle = ""
    };

    private nint Hook(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WM_APP_TRAY)
        {
            switch ((int)lParam & 0xFFFF)
            {
                case WM_LBUTTONDBLCLK: DoubleClick?.Invoke(); break;
                case NIN_BALLOONUSERCLICK: BalloonTipClicked?.Invoke(); break;
                case WM_RBUTTONUP:
                    // Without the foreground the menu would not close when clicking elsewhere.
                    SetForegroundWindow(hwnd);
                    Menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
                    Menu.IsOpen = true;
                    break;
            }
            handled = true;
        }
        else if (msg == _taskbarCreated)
        {
            // Explorer restarted: the icon has to be added again.
            Add();
        }
        return 0;
    }

    private static string Clip(string text, int max) => text.Length <= max ? text : text[..max];

    private static (nint Icon, bool Owned) LoadIcon()
    {
        var path = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(path) && ExtractIconEx(path, 0, null, out var small, 1) > 0 && small != 0) return (small, true);
        return (LoadIconW(0, new nint(32512)), false); // IDI_APPLICATION, shared: never destroyed
    }

    public void Dispose()
    {
        if (_added) { var data = Data(0); Shell_NotifyIcon(NIM_DELETE, ref data); _added = false; }
        _window.Dispose();
        if (_ownsIcon) DestroyIcon(_hIcon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconEx(string file, int index, nint[]? large, out nint small, uint count);

    [DllImport("user32.dll", EntryPoint = "LoadIconW")]
    private static extern nint LoadIconW(nint instance, nint name);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(nint icon);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(nint hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string name);
}
