using Multitool.Core;

namespace Multitool.Engine;

/// <summary>A downloaded, verified, and extracted release awaiting the user's confirmation.</summary>
public sealed record PreparedOperation(
    OperationJournal Journal,
    CatalogEntry Entry,
    ReleaseCandidate Candidate,
    PackageLayout Layout,
    OperationPlan Plan,
    InstalledRecord? Installed,
    bool IsRunning)
{
    public string ExtractDirectory { get; init; } = "";
    public string PackageSha256 { get; init; } = "";

    /// <summary>False when the source published no checksum and Multitool computed it from the download.</summary>
    public bool DigestPublished { get; init; } = true;

    /// <summary>A copy installed by hand that this install adopts; settings files beside it are carried in.</summary>
    public string? AdoptedFrom { get; init; }
}

public sealed class OperationFailedException(string message, bool rolledBack, Exception? inner = null) : Exception(message, inner)
{
    public bool RolledBack { get; } = rolledBack;
}

/// <summary>
/// Executes approved plans as journalled transactions: stage, verify, back up, carry configuration,
/// validate, switch, health-check, and commit, with rollback and crash recovery.
/// Everything about an application comes from its catalog entry; packages carry no descriptor.
/// </summary>
public sealed class TransactionEngine
{
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(20);
    private const int BackupsRetained = 3;

    private readonly MultitoolPaths paths;
    private readonly IReleaseProviderFactory providers;
    private readonly IHealthChecker health;
    private readonly IProcessController processes;
    private readonly RegistryStore registry;
    private readonly JournalStore journals;
    private readonly UpgradePlanner planner = new();
    private readonly Func<DateTimeOffset> clock;

    public TransactionEngine(
        MultitoolPaths paths,
        IReleaseProviderFactory providers,
        IHealthChecker health,
        IProcessController processes,
        string architecture,
        Func<DateTimeOffset>? clock = null)
    {
        this.paths = paths;
        this.providers = providers;
        this.health = health;
        this.processes = processes;
        Architecture = architecture;
        this.clock = clock ?? (() => DateTimeOffset.UtcNow);
        registry = new RegistryStore(paths);
        journals = new JournalStore(paths);
    }

    public string Architecture { get; }

    /// <summary>Downloads, verifies, and extracts a release into staging. Nothing from the package runs here.</summary>
    public async Task<PreparedOperation> PrepareAsync(CatalogEntry entry, ReleaseCandidate candidate, IProgress<string>? progress, CancellationToken cancellationToken, string? adoptFrom = null)
    {
        if (!entry.Adopted)
            throw new OperationFailedException($"{entry.Name} has not passed adoption checks yet.", rolledBack: false);

        var installed = registry.Find(entry.Id);
        if (adoptFrom is not null && installed is not null)
            throw new OperationFailedException($"{entry.Name} is already installed by Multitool.", rolledBack: false);
        if (installed is not null && candidate.Version < installed.ParsedVersion)
            throw new OperationFailedException("Downgrades require an explicit, application-specific recovery plan.", rolledBack: false);

        var operationId = NewOperationId();
        var journal = new OperationJournal
        {
            OperationId = operationId,
            AppId = entry.Id,
            AppName = entry.Name,
            Kind = installed is null ? OperationKind.Install : OperationKind.Update,
            TargetVersion = candidate.Version.ToString(),
            PreviousVersion = installed?.Version,
            PreviousEntryPoint = installed?.EntryPoint,
            State = JournalState.Prepared,
            StartedAt = clock(),
            StagingDirectory = Path.Combine(paths.StagingDirectory, operationId),
            InstallDirectory = installed?.InstallDirectory ?? Path.Combine(paths.ProgramsRoot, entry.Folder)
        };
        journals.Save(journal);

        var extractDirectory = paths.ExtractStagingFor(operationId);
        try
        {
            var provider = providers.For(entry.Provider);
            var published = await provider.ResolveDigestAsync(candidate.Asset, cancellationToken).ConfigureAwait(false);

            // Release hosts publish checksums; a plain download link or web page usually cannot, so those
            // are checked over HTTPS only, and the review says the checksum was computed, not matched.
            if (published is null && !entry.Provider.IsWeb)
                throw new PackageRejectedException("The release does not declare a SHA-256 digest for its artifact.");
            if (candidate.Asset.Length <= 0 && !entry.Provider.IsWeb)
                throw new PackageRejectedException("The release does not declare the artifact length.");

            Directory.CreateDirectory(journal.StagingDirectory);
            var artifact = Path.Combine(journal.StagingDirectory, "artifact" + Path.GetExtension(candidate.Asset.Name).ToLowerInvariant());
            progress?.Report(candidate.Asset.Length > 0
                ? $"Downloading {entry.Name} {candidate.Version} ({FormatSize(candidate.Asset.Length)})"
                : $"Downloading {entry.Name} {candidate.Version}");
            var source = await provider.OpenAsync(candidate.Asset, cancellationToken).ConfigureAwait(false);
            var digest = await VerifiedDownload.DownloadAsync(source, artifact, candidate.Asset.Length, published, null, cancellationToken).ConfigureAwait(false);
            journal.CompletedSteps.Add(nameof(OperationStepKind.Download));

            progress?.Report("Verifying package contents");
            var layout = PackageInspector.Inspect(artifact, entry, candidate.Release, Architecture);
            journal.CompletedSteps.Add(nameof(OperationStepKind.VerifyPackage));

            var isRunning = installed is not null && processes.IsRunning(installed);
            var target = new ReleaseTarget(
                entry.Id, entry.Name, candidate.Version.Number, digest, new FileInfo(artifact).Length,
                HasHealthCheck: entry.Health.Mode != HealthMode.None,
                CarriesConfiguration: entry.ConfigFiles.Count > 0);
            var installedApp = installed is null ? null : new InstalledApp(installed.Id, installed.ParsedVersion.Number, isRunning);

            OperationPlan plan;
            try
            {
                plan = planner.Plan(target, installedApp);
            }
            catch (InvalidOperationException exception)
            {
                throw new PackageRejectedException(exception.Message);
            }

            if (plan.Kind == OperationKind.Repair && installed!.Version != candidate.Version.ToString())
                plan = plan with { Kind = OperationKind.Update };
            journal.Kind = plan.Kind;

            progress?.Report("Extracting to staging");
            PackageInspector.Extract(artifact, layout, extractDirectory);
            journal.CompletedSteps.Add(nameof(OperationStepKind.ExtractToStaging));
            journals.Save(journal);

            return new PreparedOperation(journal, entry, candidate, layout, plan, installed, isRunning)
            {
                ExtractDirectory = extractDirectory,
                PackageSha256 = digest,
                DigestPublished = published is not null,
                AdoptedFrom = adoptFrom
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Abort(journal, Describe(exception));
            throw new OperationFailedException(Describe(exception), rolledBack: false, exception);
        }
        catch (OperationCanceledException)
        {
            Abort(journal, "Cancelled.");
            throw;
        }
    }

    public void Discard(PreparedOperation prepared) => Abort(prepared.Journal, "Cancelled before any change was made.");

    public async Task<OperationJournal> ApplyAsync(PreparedOperation prepared, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        using var _ = OperationLock.Acquire(paths);
        var journal = prepared.Journal;
        var entry = prepared.Entry;
        var installed = registry.Find(entry.Id);

        if (journal.State != JournalState.Prepared || installed?.Version != prepared.Installed?.Version)
        {
            Abort(journal, "The application changed after the plan was reviewed.");
            throw new OperationFailedException("The application changed after the plan was reviewed. Check again before updating.", rolledBack: false);
        }

        journal.State = JournalState.Applying;
        journals.Save(journal);

        var version = prepared.Candidate.Version.ToString();
        var versionDirectory = Path.Combine(journal.InstallDirectory, "versions", version);
        var record = new InstalledRecord
        {
            Id = entry.Id,
            Name = entry.Name,
            Version = version,
            InstallDirectory = journal.InstallDirectory,
            EntryPoint = prepared.Layout.Executable,
            ProcessNames = entry.ProcessNamesFor(prepared.Layout.Executable),
            ExitArguments = [.. entry.ExitArguments],
            Elevated = entry.Elevated,
            ConfigFiles = [.. entry.ConfigFiles],
            ConfigLocations = [.. entry.ConfigLocations],
            OperationId = journal.OperationId,
            PreviousVersion = prepared.Plan.Kind == OperationKind.Repair ? installed?.PreviousVersion : installed?.Version,
            PreviousEntryPoint = prepared.Plan.Kind == OperationKind.Repair ? installed?.PreviousEntryPoint : installed?.EntryPoint,
            PreviousBackup = installed?.PreviousBackup,
            DownloadedFrom = prepared.Candidate.Asset.DownloadUri.IsFile ? prepared.Candidate.Asset.DownloadUri.LocalPath : prepared.Candidate.Asset.DownloadUri.ToString(),
            PackageSha256 = prepared.PackageSha256,
            DigestPublished = prepared.DigestPublished
        };
        var restartAfter = false;

        try
        {
            // Inventory can change between review and confirmation, so stop is checked even when it was not planned.
            if (installed is not null && processes.IsRunning(installed))
            {
                progress?.Report($"Asking {entry.Name} to close");
                if (!await processes.RequestExitAsync(installed, ExitTimeout, cancellationToken).ConfigureAwait(false))
                    throw new OperationFailedException(StillRunning(installed), rolledBack: false);
                restartAfter = true;
            }
            Completed(journal, OperationStepKind.StopApplication);

            if (installed is not null)
            {
                progress?.Report("Backing up configuration");
                BackUpConfiguration(journal, entry.ConfigLocations);
                record = record with { PreviousBackup = prepared.Plan.Kind == OperationKind.Repair ? installed.PreviousBackup : journal.BackupDirectory };
                Completed(journal, OperationStepKind.BackUpConfiguration);

                if (prepared.Plan.Steps.Any(step => step.Kind == OperationStepKind.CarryConfiguration))
                {
                    progress?.Report("Carrying settings into the new version");
                    var previousDirectory = Path.Combine(installed.InstallDirectory, "versions", installed.Version);
                    foreach (var file in entry.ConfigFiles)
                        ConfigMerger.Carry(Combine(previousDirectory, file), Combine(prepared.ExtractDirectory, file));
                    Completed(journal, OperationStepKind.CarryConfiguration);
                }
            }

            else if (prepared.AdoptedFrom is { } adopted && entry.ConfigFiles.Count > 0)
            {
                // The copy installed by hand keeps running untouched; its settings files seed the managed install.
                progress?.Report("Carrying settings from the copy you installed");
                foreach (var file in entry.ConfigFiles)
                    ConfigMerger.Carry(Combine(adopted, file), Combine(prepared.ExtractDirectory, file));
                Completed(journal, OperationStepKind.CarryConfiguration);
            }

            progress?.Report("Validating staged files");
            if (!File.Exists(Combine(prepared.ExtractDirectory, prepared.Layout.Executable)))
                throw new PackageRejectedException("The staged executable is missing.");
            Completed(journal, OperationStepKind.ValidateStaging);

            progress?.Report("Switching to the new version");
            Switch(journal, prepared, versionDirectory);
            Completed(journal, OperationStepKind.SwitchActiveVersion);

            if (restartAfter)
            {
                journal.NewVersionStarted = true;
                journals.Save(journal);
                processes.Start(Combine(versionDirectory, prepared.Layout.Executable), versionDirectory);
                Completed(journal, OperationStepKind.StartApplication);

                if (prepared.Plan.Steps.Any(step => step.Kind == OperationStepKind.RunHealthCheck))
                {
                    progress?.Report("Running health check");
                    var result = await health.CheckAsync(entry.Health, record, cancellationToken).ConfigureAwait(false);
                    if (!result.Healthy)
                        throw new OperationFailedException(result.Message, rolledBack: false);
                    Completed(journal, OperationStepKind.RunHealthCheck);
                }
            }

            // The registry write is the commit point.
            registry.Upsert(record with { InstalledAt = clock() });
            journal.State = JournalState.Committed;
            journal.FinishedAt = clock();
            Completed(journal, OperationStepKind.Commit);

            progress?.Report("Cleaning up");
            CleanUp(journal);
            Completed(journal, OperationStepKind.RetainRollback);
            return journal;
        }
        catch (Exception exception)
        {
            var message = Describe(exception);
            journal.Error = message;
            var switched = journal.PointerWritten;

            // The new version must be closed before its files and the config it may have touched are restored.
            if (journal.NewVersionStarted && processes.IsRunning(record))
                await processes.RequestExitAsync(record, ExitTimeout, CancellationToken.None).ConfigureAwait(false);

            RollBack(journal);

            if (restartAfter && installed is not null)
            {
                var previous = Combine(Path.Combine(installed.InstallDirectory, "versions", installed.Version), installed.EntryPoint);
                if (File.Exists(previous))
                    processes.Start(previous, Path.GetDirectoryName(previous)!);
            }

            if (exception is OperationCanceledException)
                throw;

            throw new OperationFailedException(
                switched ? $"{message} The previous version and configuration were restored." : $"{message} No changes were kept.",
                rolledBack: true, exception);
        }
    }

    /// <summary>Returns to the retained previous version and restores the config backup taken before it was replaced.</summary>
    public async Task<OperationJournal> RollBackToPreviousAsync(string appId, CancellationToken cancellationToken)
    {
        using var _ = OperationLock.Acquire(paths);
        var installed = registry.Find(appId) ?? throw new OperationFailedException("The application is not installed.", rolledBack: false);
        if (installed.PreviousVersion is null || installed.PreviousEntryPoint is null)
            throw new OperationFailedException("No previous version is retained.", rolledBack: false);

        var previousDirectory = Path.Combine(installed.InstallDirectory, "versions", installed.PreviousVersion);
        if (!Directory.Exists(previousDirectory))
            throw new OperationFailedException("The retained version is missing from disk.", rolledBack: false);

        var operationId = NewOperationId();
        var journal = new OperationJournal
        {
            OperationId = operationId,
            AppId = installed.Id,
            AppName = installed.Name,
            Kind = OperationKind.Rollback,
            TargetVersion = installed.PreviousVersion,
            PreviousVersion = installed.Version,
            PreviousEntryPoint = installed.EntryPoint,
            State = JournalState.Applying,
            StartedAt = clock(),
            StagingDirectory = Path.Combine(paths.StagingDirectory, operationId),
            InstallDirectory = installed.InstallDirectory
        };
        journals.Save(journal);

        try
        {
            if (processes.IsRunning(installed) && !await processes.RequestExitAsync(installed, ExitTimeout, cancellationToken).ConfigureAwait(false))
                throw new OperationFailedException(StillRunning(installed), rolledBack: false);

            // Settings beside the executable live in each version directory, so only outside locations need restoring.
            if (installed.PreviousBackup is { } backup && Directory.Exists(backup))
            {
                for (var index = 0; index < installed.ConfigLocations.Count; index++)
                {
                    var live = Resolve(installed.ConfigLocations[index]);
                    var swap = new ConfigSwap(live, $"{live}.multitool-{journal.OperationId}", FileSystem.PathExists(live));
                    journal.ConfigSwaps.Add(swap);
                    journals.Save(journal);
                    if (swap.LiveExisted)
                        FileSystem.MovePath(live, swap.Retired);
                    FileSystem.CopyPath(Path.Combine(backup, Index(index)), live);
                }
            }

            journal.PointerWritten = true;
            journal.State = JournalState.Switched;
            journals.Save(journal);
            WritePointer(installed.InstallDirectory, new ActivePointer(installed.PreviousVersion, installed.PreviousEntryPoint));

            registry.Upsert(installed with
            {
                Version = installed.PreviousVersion,
                EntryPoint = installed.PreviousEntryPoint,
                InstalledAt = clock(),
                OperationId = journal.OperationId,
                PreviousVersion = null,
                PreviousEntryPoint = null,
                PreviousBackup = null,

                // The earlier version's download was not recorded with it.
                DownloadedFrom = null,
                PackageSha256 = null,
                DigestPublished = false
            });
            journal.State = JournalState.Committed;
            journal.FinishedAt = clock();
            journals.Save(journal);
            CleanUp(journal);
            return journal;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            journal.Error = Describe(exception);
            RollBack(journal);
            throw new OperationFailedException(Describe(exception), rolledBack: true, exception);
        }
    }

    /// <summary>Removes the application's files and registry entry. Configuration and backups are kept.</summary>
    public async Task<OperationJournal> UninstallAsync(string appId, CancellationToken cancellationToken)
    {
        using var _ = OperationLock.Acquire(paths);
        var installed = registry.Find(appId) ?? throw new OperationFailedException("The application is not installed.", rolledBack: false);

        var operationId = NewOperationId();
        var journal = new OperationJournal
        {
            OperationId = operationId,
            AppId = installed.Id,
            AppName = installed.Name,
            Kind = OperationKind.Uninstall,
            PreviousVersion = installed.Version,
            PreviousEntryPoint = installed.EntryPoint,
            State = JournalState.Applying,
            StartedAt = clock(),
            StagingDirectory = Path.Combine(paths.StagingDirectory, operationId),
            InstallDirectory = installed.InstallDirectory
        };
        journals.Save(journal);

        if (processes.IsRunning(installed) && !await processes.RequestExitAsync(installed, ExitTimeout, cancellationToken).ConfigureAwait(false))
        {
            Abort(journal, $"{installed.Name} is still running.");
            throw new OperationFailedException(StillRunning(installed), rolledBack: false);
        }

        registry.Remove(installed.Id);
        journal.State = JournalState.Committed;
        journal.FinishedAt = clock();
        journals.Save(journal);
        FinishUninstall(journal);
        return journal;
    }

    /// <summary>Finishes or rolls back any operation interrupted by a crash. Runs before any new operation.</summary>
    public IReadOnlyList<string> Recover()
    {
        var messages = new List<string>();
        var pending = journals.LoadAll().Where(journal => !journal.IsFinished).ToList();
        if (pending.Count == 0)
            return messages;

        using var _ = OperationLock.Acquire(paths);
        foreach (var journal in pending)
        {
            var record = registry.Find(journal.AppId);
            var committed = journal.Kind == OperationKind.Uninstall
                ? record is null
                : record?.OperationId == journal.OperationId;

            if (journal.State == JournalState.Prepared)
            {
                Abort(journal, "Discarded a release that was prepared but never confirmed.");
            }
            else if (committed)
            {
                journal.State = JournalState.Committed;
                journal.FinishedAt ??= clock();
                journals.Save(journal);
                if (journal.Kind == OperationKind.Uninstall)
                    FinishUninstall(journal);
                else
                    CleanUp(journal);
                messages.Add($"Finished the interrupted {Describe(journal.Kind)} of {journal.AppName}.");
            }
            else if (journal.Kind == OperationKind.Uninstall)
            {
                Abort(journal, "Interrupted before any change was made.");
            }
            else
            {
                journal.Error ??= "Multitool stopped during this operation.";
                RollBack(journal);
                messages.Add($"Rolled back the interrupted {Describe(journal.Kind)} of {journal.AppName}.");
            }
        }

        return messages;
    }

    /// <summary>Copies each outside config location, file or folder, to backup/&lt;index&gt;. A missing location is recorded as absent.</summary>
    private void BackUpConfiguration(OperationJournal journal, IReadOnlyList<string> locations)
    {
        var backup = Path.Combine(paths.BackupDirectory, journal.AppId, journal.OperationId);
        journal.BackupDirectory = backup;
        Directory.CreateDirectory(backup);

        for (var index = 0; index < locations.Count; index++)
        {
            var live = Resolve(locations[index]);
            var copy = Path.Combine(backup, Index(index));
            FileSystem.CopyPath(live, copy);
            journal.ConfigBackups.Add(new ConfigBackup(live, copy));
        }

        journals.Save(journal);
    }

    private void Switch(OperationJournal journal, PreparedOperation prepared, string versionDirectory)
    {
        journal.NewVersionDirectory = versionDirectory;
        if (Directory.Exists(versionDirectory))
        {
            journal.ReplacedVersionDirectory = $"{versionDirectory}.replaced-{journal.OperationId}";
            journals.Save(journal);
            Directory.Move(versionDirectory, journal.ReplacedVersionDirectory);
        }

        journals.Save(journal);
        FileSystem.MoveDirectory(prepared.ExtractDirectory, versionDirectory);

        journal.PointerWritten = true;
        journals.Save(journal);
        WritePointer(journal.InstallDirectory, new ActivePointer(prepared.Candidate.Version.ToString(), prepared.Layout.Executable));
        journal.State = JournalState.Switched;
        journals.Save(journal);
    }

    /// <summary>Undoes a journalled operation. Every step checks disk state so it is safe to repeat after a crash.</summary>
    private void RollBack(OperationJournal journal)
    {
        var switched = journal.PointerWritten;

        if (journal.PointerWritten)
        {
            if (journal.PreviousVersion is not null && journal.PreviousEntryPoint is not null)
                WritePointer(journal.InstallDirectory, new ActivePointer(journal.PreviousVersion, journal.PreviousEntryPoint));
            else
                File.Delete(PointerPath(journal.InstallDirectory));
        }

        // A version that ran may have rewritten its settings; put back the copies taken before it started.
        if (journal.NewVersionStarted)
        {
            foreach (var backup in journal.ConfigBackups)
                FileSystem.ReplacePath(backup.Backup, backup.Live);
        }

        foreach (var swap in Enumerable.Reverse(journal.ConfigSwaps))
        {
            if (swap.LiveExisted && !FileSystem.PathExists(swap.Retired))
                continue; // already restored, or never moved aside

            FileSystem.DeletePath(swap.Live);
            if (swap.LiveExisted)
                FileSystem.MovePath(swap.Retired, swap.Live);
        }

        if (journal.NewVersionDirectory is { } created &&
            (journal.ReplacedVersionDirectory is null || Directory.Exists(journal.ReplacedVersionDirectory)))
        {
            FileSystem.TryDeleteDirectory(created);
            if (journal.ReplacedVersionDirectory is { } replaced && !Directory.Exists(created))
                Directory.Move(replaced, created);
        }

        if (journal.PreviousVersion is null)
        {
            var versions = Path.Combine(journal.InstallDirectory, "versions");
            if (!Directory.Exists(versions) || !Directory.EnumerateFileSystemEntries(versions).Any())
                FileSystem.TryDeleteDirectory(journal.InstallDirectory);
        }

        FileSystem.TryDeleteDirectory(journal.StagingDirectory);
        FileSystem.TryDeleteDirectory(paths.ExtractStagingFor(journal.OperationId));

        journal.State = switched ? JournalState.RolledBack : JournalState.Aborted;
        journal.FinishedAt = clock();
        journals.Save(journal);
    }

    private void Abort(OperationJournal journal, string reason)
    {
        FileSystem.TryDeleteDirectory(journal.StagingDirectory);
        FileSystem.TryDeleteDirectory(paths.ExtractStagingFor(journal.OperationId));
        journal.Error ??= reason;
        journal.State = JournalState.Aborted;
        journal.FinishedAt = clock();
        journals.Save(journal);
    }

    /// <summary>Removes staging and old versions while keeping the active version, the rollback version, and their backups.</summary>
    private void CleanUp(OperationJournal journal)
    {
        FileSystem.TryDeleteDirectory(journal.StagingDirectory);
        FileSystem.TryDeleteDirectory(paths.ExtractStagingFor(journal.OperationId));
        foreach (var swap in journal.ConfigSwaps)
            FileSystem.TryDeletePath(swap.Retired);

        var record = registry.Find(journal.AppId);
        if (record is null)
            return;

        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { record.Version };
        if (record.PreviousVersion is not null)
            keep.Add(record.PreviousVersion);

        var versions = Path.Combine(record.InstallDirectory, "versions");
        if (Directory.Exists(versions))
        {
            foreach (var directory in Directory.EnumerateDirectories(versions))
            {
                if (!keep.Contains(Path.GetFileName(directory)))
                    FileSystem.TryDeleteDirectory(directory);
            }
        }

        var backups = Path.Combine(paths.BackupDirectory, journal.AppId);
        if (Directory.Exists(backups))
        {
            var referencedByPending = journals.LoadAll().Where(item => !item.IsFinished).Select(item => item.BackupDirectory).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var stale = Directory.EnumerateDirectories(backups)
                .OrderByDescending(Path.GetFileName, StringComparer.Ordinal)
                .Skip(BackupsRetained)
                .Where(directory => !string.Equals(directory, record.PreviousBackup, StringComparison.OrdinalIgnoreCase) && !referencedByPending.Contains(directory));
            foreach (var directory in stale)
                FileSystem.TryDeleteDirectory(directory);
        }
    }

    private static string StillRunning(InstalledRecord installed) => installed.Elevated
        ? $"{installed.Name} runs as administrator, so Multitool cannot close it. Close it, then try again."
        : $"{installed.Name} is still running. Save your work, close it, and try again.";

    private static void FinishUninstall(OperationJournal journal) => FileSystem.TryDeleteDirectory(journal.InstallDirectory);

    private void Completed(OperationJournal journal, OperationStepKind step)
    {
        journal.CompletedSteps.Add(step.ToString());
        journals.Save(journal);
    }

    private string Resolve(string location) =>
        NamedLocation.TryParse(location, out var parsed)
            ? parsed.Resolve(paths.NamedRoots)
            : throw new InvalidOperationException($"Invalid config location '{location}'.");

    private static string Combine(string directory, string relative) => Path.Combine([directory, .. relative.Split('/')]);

    public static string PointerPath(string installDirectory) => Path.Combine(installDirectory, "current.json");

    public static ActivePointer? ReadPointer(string installDirectory) =>
        FileSystem.ReadJson(PointerPath(installDirectory), MultitoolJson.Default.ActivePointer);

    private static void WritePointer(string installDirectory, ActivePointer pointer) =>
        FileSystem.WriteJsonAtomic(PointerPath(installDirectory), pointer, MultitoolJson.Default.ActivePointer);

    private string NewOperationId() => $"{clock():yyyyMMddHHmmss}-{Guid.NewGuid():N}"[..23];

    private static string Index(int index) => index.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Describe(OperationKind kind) => kind.ToString().ToLowerInvariant();

    internal static string Describe(Exception exception) => exception switch
    {
        PackageRejectedException or OperationFailedException or ProviderException => exception.Message,
        HttpRequestException => "The release provider could not be reached.",
        UnauthorizedAccessException => "Windows denied access to a file Multitool needed to change.",
        IOException => "A file operation failed; another program may be using the application's files.",
        _ => $"Unexpected {exception.GetType().Name}."
    };

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB"
    };
}
