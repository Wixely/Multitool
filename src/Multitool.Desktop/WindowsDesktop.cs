using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Multitool.App;

namespace Multitool.Desktop;

/// <summary>
/// Notifications and window control for the Windows host. A notification is a notification-area
/// balloon, which Windows 10 and 11 show as a toast and keep in the notification centre. The icon
/// appears only while a notification is unread, and clicking either opens Multitool on its Updates.
/// It runs on its own thread with its own hidden window, apart from the window CupriFace draws.
/// </summary>
internal sealed unsafe partial class WindowsDesktop : IDesktopIntegration, IDisposable
{
    private const uint WmClose = 0x0010;
    private const uint WmDestroy = 0x0002;
    private const uint WmApp = 0x8000;
    private const uint WmTrayCallback = WmApp + 1;
    private const uint WmShowRequest = WmApp + 2;
    private const uint WmLeftButtonUp = 0x0202;
    private const uint NinSelect = 0x0400;
    private const uint NinBalloonUserClick = 0x0405;
    private const uint NimAdd = 0, NimModify = 1, NimDelete = 2, NimSetVersion = 4;
    private const uint NifMessage = 0x1, NifIcon = 0x2, NifTip = 0x4, NifInfo = 0x10;
    private const uint NiifUser = 0x4, NiifLargeIcon = 0x20;
    private const uint NotifyIconVersion4 = 4;
    private const int SwRestore = 9, SwShow = 5;
    private const int GwlExStyle = -20;
    private const uint GwOwner = 4;
    private const long WsExToolWindow = 0x80;

    private static WindowsDesktop? current;

    private readonly ConcurrentQueue<(string Title, string Message)> pending = new();
    private readonly ManualResetEventSlim ready = new();
    private readonly Thread thread;
    private nint window;
    private nint smallIcon;
    private nint largeIcon;
    private bool iconAdded;

    public WindowsDesktop()
    {
        current = this;
        thread = new Thread(Pump) { IsBackground = true, Name = "Multitool notifications" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait(TimeSpan.FromSeconds(5));
    }

    public event Action? NotificationClicked;

    public void Notify(string title, string message)
    {
        pending.Enqueue((title, message));
        if (window != 0)
            PostMessageW(window, WmShowRequest, 0, 0);
    }

    /// <summary>Asks the main window to close, and makes sure the process ends even if it does not.</summary>
    public void Exit()
    {
        foreach (var main in MainWindows())
            PostMessageW(main, WmClose, 0, 0);

        // The updater waits for this process; a window that ignores the request must not hold it up.
        new Thread(() =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(10));
            Environment.Exit(0);
        }) { IsBackground = true }.Start();
    }

    public void Dispose()
    {
        if (window != 0)
            PostMessageW(window, WmClose, 0, 0);
    }

    private void Pump()
    {
        try
        {
            var instance = GetModuleHandleW(null);
            var className = Marshal.StringToHGlobalUni("MultitoolNotifications");
            var windowClass = new WindowClass
            {
                Size = (uint)sizeof(WindowClass),
                Procedure = (nint)(delegate* unmanaged<nint, uint, nint, nint, nint>)&WindowProcedure,
                Instance = instance,
                ClassName = className
            };
            RegisterClassExW(ref windowClass);
            window = CreateWindowExW(0, className, className, 0, 0, 0, 0, 0, 0, 0, instance, 0);
            if (Environment.ProcessPath is { } path)
                _ = ExtractIconExW(path, 0, out largeIcon, out smallIcon, 1);
        }
        finally
        {
            ready.Set();
        }

        if (window == 0)
            return;

        while (GetMessageW(out var message, 0, 0, 0) > 0)
        {
            TranslateMessage(ref message);
            DispatchMessageW(ref message);
        }
    }

    [UnmanagedCallersOnly]
    private static nint WindowProcedure(nint window, uint message, nint wParam, nint lParam)
    {
        try
        {
            if (current is { } desktop)
            {
                switch (message)
                {
                    case WmShowRequest:
                        while (desktop.pending.TryDequeue(out var notification))
                            desktop.ShowBalloon(notification.Title, notification.Message);
                        return 0;
                    case WmTrayCallback when (uint)(lParam & 0xffff) is NinBalloonUserClick or NinSelect or WmLeftButtonUp:
                        desktop.Clicked();
                        return 0;
                    case WmClose:
                        desktop.RemoveIcon();
                        DestroyWindow(window);
                        return 0;
                    case WmDestroy:
                        PostQuitMessage(0);
                        return 0;
                }
            }
        }
        catch
        {
            // Nothing may cross back into native code; a failed notification is simply not shown.
        }

        return DefWindowProcW(window, message, wParam, lParam);
    }

    private void ShowBalloon(string title, string message)
    {
        var data = IconData();
        if (!iconAdded)
        {
            data.Flags = NifMessage | NifIcon | NifTip;
            SetText(data.Tip, 128, "Multitool: updates ready");
            iconAdded = ShellNotifyIconW(NimAdd, ref data);
            data.TimeoutOrVersion = NotifyIconVersion4;
            ShellNotifyIconW(NimSetVersion, ref data);
        }

        data = IconData();
        data.Flags = NifInfo;
        SetText(data.InfoTitle, 64, title);
        SetText(data.Info, 256, message);
        data.InfoFlags = NiifUser | NiifLargeIcon;
        data.BalloonIcon = largeIcon;
        ShellNotifyIconW(NimModify, ref data);
    }

    private void Clicked()
    {
        RemoveIcon();
        foreach (var main in MainWindows())
        {
            ShowWindow(main, IsIconic(main) ? SwRestore : SwShow);
            SetForegroundWindow(main);
        }

        NotificationClicked?.Invoke();
    }

    private void RemoveIcon()
    {
        if (!iconAdded)
            return;
        var data = IconData();
        ShellNotifyIconW(NimDelete, ref data);
        iconAdded = false;
    }

    private NotifyIconData IconData() => new()
    {
        Size = (uint)sizeof(NotifyIconData),
        Window = window,
        Id = 1,
        CallbackMessage = WmTrayCallback,
        Icon = smallIcon
    };

    private static void SetText(char* buffer, int capacity, string text)
    {
        var length = Math.Min(text.Length, capacity - 1);
        text.AsSpan(0, length).CopyTo(new Span<char>(buffer, capacity));
        buffer[length] = '\0';
    }

    /// <summary>Multitool's own top-level windows: visible or minimised, unowned, and not tool windows.</summary>
    private List<nint> MainWindows()
    {
        lock (Found)
        {
            Found.Clear();
            EnumWindows(&CollectWindow, 0);
            return Found.Where(found => found != window && GetWindow(found, GwOwner) == 0 && (IsWindowVisible(found) || IsIconic(found)) &&
                (GetWindowLongPtrW(found, GwlExStyle) & WsExToolWindow) == 0).ToList();
        }
    }

    private static readonly List<nint> Found = [];

    [UnmanagedCallersOnly]
    private static int CollectWindow(nint found, nint parameter)
    {
        GetWindowThreadProcessId(found, out var owner);
        if (owner == Environment.ProcessId)
            Found.Add(found);
        return 1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowClass
    {
        public uint Size;
        public uint Style;
        public nint Procedure;
        public int ClassExtra;
        public int WindowExtra;
        public nint Instance;
        public nint Icon;
        public nint Cursor;
        public nint Background;
        public nint MenuName;
        public nint ClassName;
        public nint SmallIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam;
        public nint LParam;
        public uint Time;
        public int X;
        public int Y;
        public uint Private;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint Size;
        public nint Window;
        public uint Id;
        public uint Flags;
        public uint CallbackMessage;
        public nint Icon;
        public fixed char Tip[128];
        public uint State;
        public uint StateMask;
        public fixed char Info[256];
        public uint TimeoutOrVersion;
        public fixed char InfoTitle[64];
        public uint InfoFlags;
        public Guid Item;
        public nint BalloonIcon;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint GetModuleHandleW(string? name);

    [LibraryImport("user32.dll")]
    private static partial ushort RegisterClassExW(ref WindowClass windowClass);

    [LibraryImport("user32.dll")]
    private static partial nint CreateWindowExW(uint exStyle, nint className, nint title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyWindow(nint window);

    [LibraryImport("user32.dll")]
    private static partial nint DefWindowProcW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial int GetMessageW(out Message message, nint window, uint min, uint max);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool TranslateMessage(ref Message message);

    [LibraryImport("user32.dll")]
    private static partial nint DispatchMessageW(ref Message message);

    [LibraryImport("user32.dll")]
    private static partial void PostQuitMessage(int code);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessageW(nint window, uint message, nint wParam, nint lParam);

    [LibraryImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShellNotifyIconW(uint message, ref NotifyIconData data);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint ExtractIconExW(string file, int index, out nint large, out nint small, uint count);

    [LibraryImport("user32.dll")]
    private static partial int EnumWindows(delegate* unmanaged<nint, nint, int> callback, nint parameter);

    [LibraryImport("user32.dll")]
    private static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    [LibraryImport("user32.dll")]
    private static partial nint GetWindow(nint window, uint command);

    [LibraryImport("user32.dll")]
    private static partial long GetWindowLongPtrW(nint window, int index);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsWindowVisible(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint window);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ShowWindow(nint window, int command);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);
}
