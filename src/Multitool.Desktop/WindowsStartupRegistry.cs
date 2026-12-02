using Microsoft.Win32;
using Multitool.Engine;

namespace Multitool.Desktop;

/// <summary>Sign-in entries in the current user's Run key. No elevation is involved.</summary>
internal sealed class WindowsStartupRegistry : IStartupRegistry
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    // Task Manager's Startup tab records its enabled/disabled switch here, separately from the Run key.
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    public string? Read(string name)
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        if (run?.GetValue(name) is not string command)
            return null;

        // An odd first byte means the entry was disabled in Task Manager; Windows will not run it.
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
        return approved?.GetValue(name) is byte[] { Length: > 0 } state && (state[0] & 1) == 1 ? null : command;
    }

    public void Write(string name, string command)
    {
        using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
            run.SetValue(name, command, RegistryValueKind.String);

        // Turning an entry on in Multitool also clears a Task Manager "disabled" mark left on it.
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
        approved?.DeleteValue(name, throwOnMissingValue: false);
    }

    public void Remove(string name)
    {
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true))
            run?.DeleteValue(name, throwOnMissingValue: false);

        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true);
        approved?.DeleteValue(name, throwOnMissingValue: false);
    }
}
