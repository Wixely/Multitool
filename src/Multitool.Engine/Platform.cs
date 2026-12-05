using System.Diagnostics;
using Multitool.Core;

namespace Multitool.Engine;

/// <summary>Finds, asks to close, and starts an application's registered processes.</summary>
public interface IProcessController
{
    bool IsRunning(InstalledRecord record);

    /// <summary>Whether each application is running, from one look at the process list.</summary>
    IReadOnlyList<bool> AreRunning(IReadOnlyList<InstalledRecord> records) => records.Select(IsRunning).ToList();

    /// <summary>Asks the application to exit. Returns false when it is still running after the timeout; it is never killed.</summary>
    Task<bool> RequestExitAsync(InstalledRecord record, TimeSpan timeout, CancellationToken cancellationToken);

    /// <summary>Starts the executable and returns its process id, or null when none can be reported.</summary>
    int? Start(string executable, string workingDirectory);

    /// <summary>The files running processes with these image names were started from, where they can be read.</summary>
    IReadOnlyList<string> ExecutablePaths(IReadOnlyCollection<string> processNames) => [];
}

public sealed class ProcessController : IProcessController
{
    public bool IsRunning(InstalledRecord record)
    {
        var processes = FindProcesses(record);
        foreach (var process in processes)
            process.Dispose();
        return processes.Count > 0;
    }

    /// <summary>One snapshot of the process list for every record, instead of one full enumeration per process name.</summary>
    public IReadOnlyList<bool> AreRunning(IReadOnlyList<InstalledRecord> records)
    {
        if (records.Count == 0)
            return [];

        var all = Process.GetProcesses();
        try
        {
            var byName = all.ToLookup(process => process.ProcessName, StringComparer.OrdinalIgnoreCase);
            return records
                .Select(record => record.ProcessNames.Any(name => byName[name].Any(process => record.Elevated || BelongsTo(process, record.InstallDirectory))))
                .ToList();
        }
        finally
        {
            foreach (var process in all)
                process.Dispose();
        }
    }

    public async Task<bool> RequestExitAsync(InstalledRecord record, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var processes = FindProcesses(record);
        try
        {
            if (processes.Count == 0)
                return true;

            // An elevated process ignores requests from a normal one; the user has to close it.
            if (record.Elevated)
                return false;

            var deadline = DateTime.UtcNow + timeout;

            // Tray applications hide when their window is closed, so their own exit command comes first.
            if (record.ExitArguments.Count > 0 && ActiveExecutable(record) is { } executable)
            {
                await RunExitCommandAsync(executable, record.ExitArguments, timeout, cancellationToken).ConfigureAwait(false);
                if (await WaitForExitAsync(processes, deadline, cancellationToken).ConfigureAwait(false))
                    return true;
            }

            foreach (var process in processes)
            {
                try
                {
                    process.CloseMainWindow();
                }
                catch (InvalidOperationException)
                {
                }
            }

            return await WaitForExitAsync(processes, deadline, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
    }

    /// <summary>Starts through the Windows shell, so the app inherits none of Multitool's handles and its own elevation request is honoured.</summary>
    public int? Start(string executable, string workingDirectory)
    {
        using var process = Process.Start(new ProcessStartInfo(executable) { WorkingDirectory = workingDirectory, UseShellExecute = true });
        return process?.Id;
    }

    public IReadOnlyList<string> ExecutablePaths(IReadOnlyCollection<string> processNames)
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in processNames)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                using (process)
                {
                    try
                    {
                        if (process.MainModule?.FileName is { } path)
                            paths.Add(path);
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        // Elevated or another user's: its path cannot be read, and it is not adoptable from here.
                    }
                }
            }
        }

        return [.. paths];
    }

    private static string? ActiveExecutable(InstalledRecord record)
    {
        var path = Path.Combine([record.InstallDirectory, "versions", record.Version, .. record.EntryPoint.Split('/')]);
        return File.Exists(path) ? path : null;
    }

    private static async Task RunExitCommandAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        try
        {
            using var request = Process.Start(start);
            if (request is null)
                return;

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            try
            {
                await request.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                request.Kill();
            }
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
        {
            // The exit command is a courtesy; the window close request below still runs.
        }
    }

    private static async Task<bool> WaitForExitAsync(List<Process> processes, DateTime deadline, CancellationToken cancellationToken)
    {
        while (DateTime.UtcNow < deadline)
        {
            if (processes.All(HasExited))
                return true;
            await Task.Delay(250, cancellationToken).ConfigureAwait(false);
        }

        return processes.All(HasExited);
    }

    private static List<Process> FindProcesses(InstalledRecord record)
    {
        var found = new List<Process>();
        foreach (var name in record.ProcessNames)
        {
            foreach (var process in Process.GetProcessesByName(name))
            {
                // An elevated process's image path cannot be read from a normal process, so its name has to do.
                if (record.Elevated || BelongsTo(process, record.InstallDirectory))
                    found.Add(process);
                else
                    process.Dispose();
            }
        }

        return found;
    }

    /// <summary>Only processes whose image lives in the app's install directory are treated as the app.</summary>
    private static bool BelongsTo(Process process, string installDirectory)
    {
        try
        {
            var path = process.MainModule?.FileName;
            return path is not null && FileSystem.IsWithin(installDirectory, path);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Access-denied processes belong to another user or elevation level, so they are not this app.
            return false;
        }
    }

    private static bool HasExited(Process process)
    {
        try
        {
            return process.HasExited;
        }
        catch (InvalidOperationException)
        {
            return true;
        }
    }
}
