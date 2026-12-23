using System.Runtime.InteropServices;
using System.Windows.Interop;
using Bench.Core.Localization;

namespace Bench.App.Services;

/// <summary>Notification-area icon through the shell API, which avoids loading Windows Forms for one icon.</summary>
public sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = 0x8001;
    private const int LeftButtonUp = 0x0202, RightButtonUp = 0x0205, NotificationClicked = 0x0405;
    private const uint Add = 0, Modify = 1, Delete = 2;
    private const uint HasMessage = 1, HasIcon = 2, HasTip = 4, HasInfo = 0x10;
    private const int InformationIcon = 1, WarningIcon = 2, RespectQuietTime = 0x80;
    private const int MaxTitle = 63, MaxText = 255;
    private const int ApplicationIconId = 32512;

    private readonly HwndSource _window;
    private readonly Action _open;
    private readonly Action _froze;
    private readonly Action _exit;
    private readonly int _taskbarCreated;
    private NotifyIconData _data;

    public TrayIcon(Action open, Action froze, Action exit)
    {
        _open = open;
        _froze = froze;
        _exit = exit;
        _window = new HwndSource(new HwndSourceParameters("BenchTray") { Width = 0, Height = 0, WindowStyle = 0 });
        _window.AddHook(OnMessage);
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");

        var icon = LoadIcon(GetModuleHandle(null), ApplicationIconId);
        _data = new NotifyIconData
        {
            Size = Marshal.SizeOf<NotifyIconData>(),
            Window = _window.Handle,
            Id = 1,
            Flags = HasMessage | HasIcon | HasTip,
            CallbackMessage = CallbackMessage,
            Icon = icon != 0 ? icon : LoadIcon(0, ApplicationIconId),
            Tip = "Bench",
            Info = "",
            InfoTitle = "",
        };
        Shell_NotifyIcon(Add, ref _data);
    }

    public void Dispose()
    {
        Shell_NotifyIcon(Delete, ref _data);
        _window.Dispose();
    }

    /// <summary>Windows shows this as a normal notification. A click opens the window.</summary>
    public void Notify(string title, string text, bool warning)
    {
        var data = _data;
        data.Flags = HasInfo;
        data.InfoTitle = Limit(title, MaxTitle);
        data.Info = Limit(text, MaxText);
        data.InfoFlags = (warning ? WarningIcon : InformationIcon) | RespectQuietTime;
        Shell_NotifyIcon(Modify, ref data);

        static string Limit(string value, int length) => value.Length <= length ? value : value[..(length - 1)] + "…";
    }

    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        // Explorer restarted: the icon is gone and has to be added again.
        if (message == _taskbarCreated) Shell_NotifyIcon(Add, ref _data);
        if (message != CallbackMessage) return 0;
        handled = true;
        switch ((int)lParam)
        {
            case LeftButtonUp or NotificationClicked: _open(); break;
            case RightButtonUp: ShowMenu(); break;
        }

        return 0;
    }

    private void ShowMenu()
    {
        const uint text = 0, returnCommand = 0x0100;
        var menu = CreatePopupMenu();
        AppendMenu(menu, text, 1, Loc.T("tray.open"));
        AppendMenu(menu, text, 3, Loc.T("freeze.report"));
        AppendMenu(menu, text, 2, Loc.T("tray.exit"));
        GetCursorPos(out var point);
        // Without taking the foreground the menu would stay open after clicking elsewhere.
        SetForegroundWindow(_window.Handle);
        var command = TrackPopupMenu(menu, returnCommand, point.X, point.Y, 0, _window.Handle, 0);
        DestroyMenu(menu);
        if (command == 1) _open();
        if (command == 3) _froze();
        if (command == 2) _exit();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        public int X, Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public int Size;
        public nint Window;
        public int Id;
        public uint Flags;
        public int CallbackMessage;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Tip;
        public int State;
        public int StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string Info;
        public int Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string InfoTitle;
        public int InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIcon(uint message, ref NotifyIconData data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "LoadIconW")]
    private static extern nint LoadIcon(nint module, nint id);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetModuleHandleW")]
    private static extern nint GetModuleHandle(string? name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterWindowMessageW")]
    private static extern int RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    private static extern nint CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "AppendMenuW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenu(nint menu, uint flags, nint id, string text);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(nint menu);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenu(nint menu, uint flags, int x, int y, int reserved, nint window, nint rectangle);
}
