using System.Diagnostics;
using System.Security.Cryptography;
using Multitool.Core;

namespace Multitool.Engine;

/// <summary>The running Multitool: its version, its executable, and whether it is the released single file.</summary>
public sealed record MultitoolIdentity(string Version, string? ExecutablePath, bool IsRelease, IReadOnlyList<string> Arguments)
{
    public static MultitoolIdentity Development { get; } = new("0.0.0", null, false, []);

    public ReleaseVersion ParsedVersion => ReleaseVersion.TryParse(Version, out var version) ? version : ReleaseVersion.Parse("0.0.0");
}

/// <summary>A verified Multitool download awaiting the user's confirmation.</summary>
public sealed record PreparedSelfUpdate(SelfUpdateJournal Journal, ReleaseCandidate Candidate);

/// <summary>The process work the update and adoption code needs, behind an interface so both can be tested without starting anything.</summary>
public interface IProgramHost
{
    /// <summary>Waits for a process to exit; returns false when it is still running at the timeout.</summary>
    Task<bool> WaitForExitAsync(int processId, TimeSpan timeout, CancellationToken cancellationToken);

    /// <summary>Runs an executable to completion and returns its exit code, or null when it did not finish in time.</summary>
    Task<int?> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken);

    void Start(string executable, IReadOnlyList<string> arguments);

    /// <summary>The product name and version in an executable's version resource, read without running it.</summary>
    (string? Product, string? Version) Inspect(string executable);

    /// <summary>Whether a process is running from exactly this file.</summary>
    bool IsRunning(string executable);

    /// <summary>Runs <c>&lt;executable&gt; --version</c> with no window and returns what it printed, or null.</summary>
    Task<string?> ReadVersionAsync(string executable, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>
/// Updates Multitool itself. There is no second installed program: the verified download is a copy of
/// the same Multitool.exe, and after the normal process exits it runs the apply role. That role backs
/// up the installed executable and Multitool's state, swaps the new executable in, and checks that it
/// starts. A failure, or a crash at any point, restores the backup.
/// </summary>
public sealed class SelfUpdater
{
    /// <summary>Where Multitool's releases come from, described like any catalog entry.</summary>
    public static readonly CatalogEntry Entry = new()
    {
        Id = "wixely.multitool",
        Name = "Multitool",
        Summary = "Wixely application manager",
        Provider = new ProviderSpec { Kind = ProviderSpec.GitHub, Owner = "Wixely", Repository = "Multitool" },
        Artifact = "multitool-{tag}-{rid}.exe",
        Executable = "Multitool.exe",
        Adopted = true
    };

    public const string ApplyRole = "--apply-update";
    public const string VerifyRole = "--verify-startup";

    private static readonly TimeSpan ParentExitTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan UnlockTimeout = TimeSpan.FromSeconds(30);

    // A first start extracts the bundle, which takes a few seconds on a slow disk.
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(90);
    private static readonly string[] StateFiles = ["settings.json", "registry.json", "catalog.json", "shortcuts.json"];

    private readonly MultitoolPaths paths;
    private readonly IReleaseProviderFactory providers;
    private readonly IProgramHost host;
    private readonly string architecture;
    private readonly ActivityLog? log;
    private readonly Func<DateTimeOffset> clock;

    public SelfUpdater(MultitoolPaths paths, IReleaseProviderFactory providers, MultitoolIdentity identity, IProgramHost host, string architecture, ActivityLog? log = null, Func<DateTimeOffset>? clock = null)
    {
        this.paths = paths;
        this.providers = providers;
        Identity = identity;
        this.host = host;
        this.architecture = architecture;
        this.log = log;
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public MultitoolIdentity Identity { get; }
    public ReleaseCandidate? Latest { get; private set; }
    public string? Problem { get; private set; }

    /// <summary>Only the released single file updates itself; a development build has nothing to replace.</summary>
    public bool CanUpdate => Identity.IsRelease && Identity.ExecutablePath is not null;

    public bool UpdateAvailable => Latest is { } latest && latest.Version > Identity.ParsedVersion;

    public string Root => Path.Combine(paths.DataRoot, "self-update");

    /// <summary>Finds Multitool's newest release. A development build has nothing to update, so it does not ask.</summary>
    public async Task CheckAsync(CancellationToken cancellationToken)
    {
        if (!CanUpdate)
            return;
        try
        {
            var releases = await providers.For(Entry.Provider).ListReleasesAsync(Entry.Provider, Entry.Name, cancellationToken).ConfigureAwait(false);
            Latest = ReleaseSelector.SelectLatest(Entry, releases, architecture);
            Problem = Latest is null ? "No Multitool release carries a Windows executable." : null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Problem = TransactionEngine.Describe(exception);
        }
    }

    /// <summary>Downloads the newer Multitool, verifies its digest and identity, and stages it. Nothing from it runs.</summary>
    public async Task<PreparedSelfUpdate> PrepareAsync(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (!CanUpdate)
            throw new OperationFailedException("This is a development build of Multitool. Only the released Multitool.exe updates itself.", rolledBack: false);
        if (Latest is not { } candidate || !UpdateAvailable)
            throw new OperationFailedException("Multitool is up to date.", rolledBack: false);

        var operationId = $"{clock():yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..23];
        var directory = Path.Combine(Root, operationId);
        var journal = new SelfUpdateJournal
        {
            OperationId = operationId,
            FromVersion = Identity.Version,
            ToVersion = candidate.Version.ToString(),
            State = SelfUpdateState.Prepared,
            StartedAt = clock(),
            Target = Identity.ExecutablePath!,
            Staged = Path.Combine(directory, "Multitool.exe"),
            Backup = Path.Combine(directory, "previous", "Multitool.exe"),
            StateBackup = Path.Combine(directory, "state"),
            DownloadedFrom = candidate.Asset.DownloadUri.ToString()
        };
        Save(journal);

        try
        {
            var provider = providers.For(Entry.Provider);
            var published = await provider.ResolveDigestAsync(candidate.Asset, cancellationToken).ConfigureAwait(false)
                ?? throw new PackageRejectedException("The Multitool release does not declare a SHA-256 digest for its executable.");
            if (candidate.Asset.Length <= 0)
                throw new PackageRejectedException("The Multitool release does not declare the executable's length.");

            progress?.Report($"Downloading Multitool {candidate.Version} ({TransactionEngine.FormatSize(candidate.Asset.Length)})");
            var source = await provider.OpenAsync(candidate.Asset, cancellationToken).ConfigureAwait(false);
            journal.NewSha256 = await VerifiedDownload.DownloadAsync(source, journal.Staged, candidate.Asset.Length, published, null, cancellationToken).ConfigureAwait(false);
            journal.DigestPublished = true;

            progress?.Report("Checking that the download is Multitool");
            CheckIdentity(journal.Staged, candidate.Version);
            Save(journal);
            log?.Write($"self-update prepared {journal.FromVersion} -> {journal.ToVersion} sha256 {journal.NewSha256}");
            return new PreparedSelfUpdate(journal, candidate);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Abort(journal, TransactionEngine.Describe(exception));
            throw new OperationFailedException(TransactionEngine.Describe(exception), rolledBack: false, exception);
        }
        catch (OperationCanceledException)
        {
            Abort(journal, "Cancelled.");
            throw;
        }
    }

    public void Discard(PreparedSelfUpdate prepared) => Abort(prepared.Journal, "Cancelled before any change was made.");

    /// <summary>
    /// Backs up Multitool's state and starts the staged copy in its apply role. The caller must then
    /// exit promptly: the apply role waits for this process before it touches the executable.
    /// </summary>
    public void Confirm(PreparedSelfUpdate prepared)
    {
        var journal = prepared.Journal;
        if (journal.State != SelfUpdateState.Prepared || !File.Exists(journal.Staged) || Sha256(journal.Staged) != journal.NewSha256)
        {
            Abort(journal, "The download changed after it was verified.");
            throw new OperationFailedException("The Multitool download changed after it was verified. Check again.", rolledBack: false);
        }

        journal.PreviousSha256 = Sha256(journal.Target);
        Directory.CreateDirectory(journal.StateBackup);
        foreach (var name in StateFiles)
            FileSystem.CopyPath(Path.Combine(paths.DataRoot, name), Path.Combine(journal.StateBackup, name));

        journal.ParentProcessId = Environment.ProcessId;
        journal.Arguments = [.. Identity.Arguments];
        journal.State = SelfUpdateState.Confirmed;
        Save(journal);
        log?.Write($"self-update confirmed {journal.FromVersion} -> {journal.ToVersion}");
        // The same arguments, so the apply role works on this data root and not the default one.
        host.Start(journal.Staged, [ApplyRole, JournalPath(journal), .. Identity.Arguments]);
    }

    /// <summary>
    /// The apply role, run by the staged copy once the normal process has gone. Returns the exit code.
    /// Whatever happens, a Multitool is started again afterwards: the new one, or the restored old one.
    /// </summary>
    public async Task<int> ApplyAsync(string journalPath, string runningExecutable, CancellationToken cancellationToken)
    {
        // A journal from another data root would restore that root's state files into this one.
        if (!FileSystem.IsWithin(Root, journalPath))
            return 2;

        var journal = FileSystem.ReadJson(journalPath, MultitoolJson.Default.SelfUpdateJournal);
        if (journal is null || journal.State != SelfUpdateState.Confirmed)
            return 1;
        if (!SamePath(runningExecutable, journal.Staged))
            return 2;

        var parentExited = false;
        try
        {
            if (!await host.WaitForExitAsync(journal.ParentProcessId, ParentExitTimeout, cancellationToken).ConfigureAwait(false))
                throw new OperationFailedException("The running Multitool did not close.", rolledBack: false);
            parentExited = true;
            await WaitUntilWritableAsync(journal.Target, cancellationToken).ConfigureAwait(false);

            using var _ = OperationLock.Acquire(paths);
            if (Sha256(journal.Target) != journal.PreviousSha256)
                throw new OperationFailedException("Multitool.exe changed after the update was confirmed.", rolledBack: false);

            journal.State = SelfUpdateState.Applying;
            Save(journal);
            Directory.CreateDirectory(Path.GetDirectoryName(journal.Backup)!);
            File.Copy(journal.Target, journal.Backup, overwrite: true);
            if (Sha256(journal.Backup) != journal.PreviousSha256)
                throw new OperationFailedException("The backup of Multitool.exe could not be verified.", rolledBack: false);

            ReplaceFile(journal.Staged, journal.Target);
            journal.State = SelfUpdateState.Replaced;
            Save(journal);

            var result = Path.Combine(Path.GetDirectoryName(journalPath)!, "startup.txt");
            File.Delete(result);
            var exitCode = await host.RunAsync(journal.Target, [VerifyRole, result, .. journal.Arguments], StartupTimeout, cancellationToken).ConfigureAwait(false);
            var reported = File.Exists(result) ? File.ReadAllText(result).Trim() : "";
            if (exitCode != 0 || !StartupMatches(reported, journal.ToVersion))
                throw new OperationFailedException(exitCode is null
                    ? $"Multitool {journal.ToVersion} did not finish starting within {StartupTimeout.TotalSeconds:0} seconds."
                    : $"Multitool {journal.ToVersion} did not start correctly.", rolledBack: false);

            journal.State = SelfUpdateState.Committed;
            journal.FinishedAt = clock();
            Save(journal);
            log?.Write($"self-update committed {journal.ToVersion}");
            host.Start(journal.Target, journal.Arguments);
            return 0;
        }
        catch (Exception exception)
        {
            var message = TransactionEngine.Describe(exception);
            if (journal.State is SelfUpdateState.Applying or SelfUpdateState.Replaced)
                RollBack(journal, message);
            else
                Abort(journal, message);

            // The old Multitool still open is the one the user has; a second copy would only confuse.
            if (parentExited)
                host.Start(journal.Target, journal.Arguments);
            return 3;
        }
    }

    /// <summary>
    /// Settles any update a crash interrupted, and returns what is worth telling the user about updates
    /// that finished since Multitool last showed its window. Runs at every start, before anything else.
    /// </summary>
    public IReadOnlyList<string> Recover()
    {
        var messages = new List<string>();
        foreach (var (path, journal) in Journals())
        {
            if (!journal.IsFinished)
                Settle(journal);

            if (journal.IsFinished && !journal.Reported && journal.State != SelfUpdateState.Aborted)
            {
                messages.Add(journal.State == SelfUpdateState.Committed
                    ? $"Multitool was updated to {journal.ToVersion}."
                    : $"Multitool {journal.ToVersion} could not be installed, so {journal.FromVersion} was kept. {journal.Error}".TrimEnd());
                journal.Reported = true;
                FileSystem.WriteJsonAtomic(path, journal, MultitoolJson.Default.SelfUpdateJournal);
            }
        }

        CleanUp();
        return messages;
    }

    /// <summary>Finished updates of Multitool, newest first.</summary>
    public IReadOnlyList<SelfUpdateJournal> History() =>
        Journals().Select(pair => pair.Journal).Where(journal => journal.IsFinished && journal.State != SelfUpdateState.Aborted).ToList();

    private void Settle(SelfUpdateJournal journal)
    {
        switch (journal.State)
        {
            case SelfUpdateState.Prepared:
                Abort(journal, "Discarded a Multitool download that was never confirmed.");
                break;

            // The apply role may still be waiting for the old process to exit; leave it to finish.
            case SelfUpdateState.Confirmed or SelfUpdateState.Applying or SelfUpdateState.Replaced when host.IsRunning(journal.Staged):
                break;

            case SelfUpdateState.Confirmed:
                Abort(journal, "The update did not start, so nothing changed.");
                break;

            default:
            {
                var current = File.Exists(journal.Target) ? Sha256(journal.Target) : "";
                if (current == journal.NewSha256 && Identity.ExecutablePath is { } running && SamePath(running, journal.Target) &&
                    ReleaseVersion.TryParse(journal.ToVersion, out var target) && Identity.ParsedVersion.CompareTo(target) == 0)
                {
                    // The new version is the one running this code, so it started: that is the check the crash interrupted.
                    journal.State = SelfUpdateState.Committed;
                    journal.FinishedAt = clock();
                    Save(journal);
                }
                else if (current == journal.PreviousSha256)
                {
                    RestoreState(journal);
                    journal.State = SelfUpdateState.RolledBack;
                    journal.Error ??= "Multitool stopped during the update; the previous version is still in place.";
                    journal.FinishedAt = clock();
                    Save(journal);
                }
                else
                {
                    RollBack(journal, "Multitool stopped during the update.");
                }

                break;
            }
        }
    }

    private void RollBack(SelfUpdateJournal journal, string message)
    {
        journal.Error = message;
        try
        {
            if (File.Exists(journal.Backup) && Sha256(journal.Backup) == journal.PreviousSha256 &&
                (!File.Exists(journal.Target) || Sha256(journal.Target) != journal.PreviousSha256))
                ReplaceFile(journal.Backup, journal.Target);
            RestoreState(journal);
            journal.State = SelfUpdateState.RolledBack;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            journal.Error = $"{message} Restoring the previous Multitool.exe failed; a copy is in {Path.GetDirectoryName(journal.Backup)}.";
            journal.State = SelfUpdateState.RolledBack;
        }

        journal.FinishedAt = clock();
        Save(journal);
        log?.Write($"self-update rolled back {journal.ToVersion}: {journal.Error}");
    }

    private void RestoreState(SelfUpdateJournal journal)
    {
        if (!Directory.Exists(journal.StateBackup))
            return;
        foreach (var name in StateFiles)
        {
            var saved = Path.Combine(journal.StateBackup, name);
            var live = Path.Combine(paths.DataRoot, name);
            if (File.Exists(saved))
                File.Copy(saved, live, overwrite: true);
            else
                FileSystem.TryDeletePath(live);
        }
    }

    private void Abort(SelfUpdateJournal journal, string reason)
    {
        FileSystem.TryDeletePath(journal.Staged);
        journal.Error ??= reason;
        journal.State = SelfUpdateState.Aborted;
        journal.FinishedAt = clock();
        Save(journal);
    }

    /// <summary>Keeps the newest ten journals and only the newest backup of the replaced executable.</summary>
    private void CleanUp()
    {
        var all = Journals();
        var newestBackup = all.FirstOrDefault(pair => pair.Journal.State == SelfUpdateState.Committed).Journal?.Backup;
        foreach (var (index, (path, journal)) in all.Index())
        {
            if (!journal.IsFinished)
                continue;
            var directory = Path.GetDirectoryName(path)!;
            if (index >= 10)
            {
                FileSystem.TryDeleteDirectory(directory);
                continue;
            }

            FileSystem.TryDeletePath(journal.Staged);
            FileSystem.TryDeleteDirectory(journal.StateBackup);
            if (!string.Equals(journal.Backup, newestBackup, StringComparison.OrdinalIgnoreCase))
                FileSystem.TryDeleteDirectory(Path.GetDirectoryName(journal.Backup));
        }
    }

    private List<(string Path, SelfUpdateJournal Journal)> Journals()
    {
        if (!Directory.Exists(Root))
            return [];

        var journals = new List<(string, SelfUpdateJournal)>();
        foreach (var directory in Directory.EnumerateDirectories(Root))
        {
            var path = Path.Combine(directory, "journal.json");
            try
            {
                if (FileSystem.ReadJson(path, MultitoolJson.Default.SelfUpdateJournal) is { } journal)
                    journals.Add((path, journal));
            }
            catch (System.Text.Json.JsonException)
            {
            }
        }

        return journals.OrderByDescending(pair => pair.Item2.OperationId, StringComparer.Ordinal).ToList();
    }

    private void CheckIdentity(string staged, ReleaseVersion expected)
    {
        using (var stream = File.OpenRead(staged))
        {
            Span<byte> header = stackalloc byte[2];
            if (stream.Read(header) != 2 || header[0] != (byte)'M' || header[1] != (byte)'Z')
                throw new PackageRejectedException("The download is not a Windows program.");
        }

        var (product, version) = host.Inspect(staged);
        if (!string.Equals(product, "Multitool", StringComparison.Ordinal))
            throw new PackageRejectedException("The download does not identify itself as Multitool.");
        if (!ReleaseVersion.TryParse(version, out var actual) || actual.CompareTo(expected) != 0)
            throw new PackageRejectedException($"The download says it is version {version ?? "unknown"}, not {expected}.");
    }

    private static bool StartupMatches(string reported, string version) =>
        reported.StartsWith("ok ", StringComparison.Ordinal) &&
        ReleaseVersion.TryParse(reported[3..], out var started) &&
        ReleaseVersion.TryParse(version, out var expected) &&
        started.CompareTo(expected) == 0;

    private static async Task WaitUntilWritableAsync(string path, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + UnlockTimeout;
        while (true)
        {
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    return;
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Copies beside the target and renames over it, so the target is never half written.</summary>
    private static void ReplaceFile(string source, string target)
    {
        var temporary = target + ".new";
        File.Copy(source, temporary, overwrite: true);
        File.Move(temporary, target, overwrite: true);
    }

    private string JournalPath(SelfUpdateJournal journal) => Path.Combine(Root, journal.OperationId, "journal.json");

    private void Save(SelfUpdateJournal journal) => FileSystem.WriteJsonAtomic(JournalPath(journal), journal, MultitoolJson.Default.SelfUpdateJournal);

    internal static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static bool SamePath(string left, string right) =>
        string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
}

/// <summary>The update and adoption process work, done with <see cref="Process"/>.</summary>
public sealed class ProcessProgramHost : IProgramHost
{
    public async Task<bool> WaitForExitAsync(int processId, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Process process;
        try
        {
            process = Process.GetProcessById(processId);
        }
        catch (ArgumentException)
        {
            return true;
        }

        using (process)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return false;
            }
        }
    }

    public async Task<int?> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var process = Process.Start(StartInfo(executable, arguments));
        if (process is null)
            return null;

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            process.Kill(entireProcessTree: true);
            return null;
        }
    }

    public void Start(string executable, IReadOnlyList<string> arguments)
    {
        using var _ = Process.Start(StartInfo(executable, arguments));
    }

    public (string? Product, string? Version) Inspect(string executable)
    {
        var info = FileVersionInfo.GetVersionInfo(executable);
        return (info.ProductName, info.ProductVersion);
    }

    public bool IsRunning(string executable)
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable)))
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is { } path && string.Equals(Path.GetFullPath(path), Path.GetFullPath(executable), StringComparison.OrdinalIgnoreCase))
                        return true;
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    // A process another user owns is not this one.
                }
            }
        }

        return false;
    }

    public async Task<string?> ReadVersionAsync(string executable, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var start = StartInfo(executable, ["--version"]);
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        try
        {
            using var process = Process.Start(start);
            if (process is null)
                return null;

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(timeout);
            var output = process.StandardOutput.ReadToEndAsync(limit.Token);
            try
            {
                await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
                return (await output.ConfigureAwait(false)).Trim();
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                process.Kill(entireProcessTree: true);
                return null;
            }
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static ProcessStartInfo StartInfo(string executable, IReadOnlyList<string> arguments)
    {
        var start = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        return start;
    }
}
