using System.Diagnostics;
using System.Runtime.InteropServices;
using Multitool.Core;

namespace Multitool.Desktop;

/// <summary>
/// Minimises a freshly started application from outside, so no application needs its own
/// start-minimised option. Only main windows are touched: overlays such as Shade's dimming layers and
/// CursorGoblin's cursor are tool windows that click through, and must stay exactly as they are.
/// </summary>
internal static partial class WindowMinimizer
{
    private const int SwHide = 0;
    private const int SwShowMinNoActive = 7;
    private const int GwlExStyle = -20;
    private const uint GwOwner = 4;
    private const long WsExTransparent = 0x00000020;
    private const long WsExToolWindow = 0x00000080;
    private const long WsExNoActivate = 0x08000000;

    // Windows may appear late, and an application may show its window again after it has been hidden,
    // so the result is held until it has stayed put for this long.
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(4);

    public static void Apply(int processId, string mode, TimeSpan wait)
    {
        var command = mode == MinimizeMode.Tray ? SwHide : SwShowMinNoActive;
        var clock = Stopwatch.StartNew();
        TimeSpan? lastChange = null;

        while (clock.Elapsed < wait)
        {
            foreach (var window in MainWindows(processId))
            {
                if (IsWindowVisible(window) && (command == SwHide || !IsIconic(window)))
                {
                    ShowWindowAsync(window, command);
                    lastChange = clock.Elapsed;
                }
            }

            if (lastChange is { } changed && clock.Elapsed - changed > Settle)
                return;

            Thread.Sleep(150);
        }
    }

    private static List<nint> MainWindows(int processId)
    {
        var found = new List<nint>();
        EnumWindows((window, _) =>
        {
            GetWindowThreadProcessId(window, out var owner);
            if (owner == processId && GetWindow(window, GwOwner) == 0 &&
                (GetWindowLongPtrW(window, GwlExStyle) & (WsExToolWindow | WsExTransparent | WsExNoActivate)) == 0)
            {
                found.Add(window);
            }

            return true;
        }, 0);
        return found;
    }

    private delegate bool EnumWindowsProc(nint window, nint parameter);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint parameter);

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
    private static partial bool ShowWindowAsync(nint window, int command);
}

/// <summary>Lets a Windows-subsystem Multitool print to the terminal that started it.</summary>
internal static partial class ParentConsole
{
    private const int StdOutput = -11;
    private const int AttachParentProcess = -1;

    /// <summary>Attaches only when no output was handed over, so redirected output keeps going where it was sent.</summary>
    public static void Attach()
    {
        var output = GetStdHandle(StdOutput);
        if (output == 0 || output == -1)
            AttachConsole(AttachParentProcess);
    }

    [LibraryImport("kernel32.dll")]
    private static partial nint GetStdHandle(int handle);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AttachConsole(int processId);
}
