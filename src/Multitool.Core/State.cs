namespace Multitool.Core;

/// <summary>Multitool's record of one installed application.</summary>
public sealed record InstalledRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string InstallDirectory { get; set; } = "";

    /// <summary>The executable relative to the version directory, with forward slashes.</summary>
    public string EntryPoint { get; set; } = "";
    public List<string> ProcessNames { get; set; } = [];
    public List<string> ExitArguments { get; set; } = [];
    public bool Elevated { get; set; }
    public List<string> ConfigFiles { get; set; } = [];
    public List<string> ConfigLocations { get; set; } = [];
    public DateTimeOffset InstalledAt { get; set; }

    /// <summary>The address the active version was downloaded from.</summary>
    public string? DownloadedFrom { get; set; }

    /// <summary>The SHA-256 of the downloaded package, and whether the source published it.</summary>
    public string? PackageSha256 { get; set; }
    public bool DigestPublished { get; set; }

    /// <summary>The journalled operation that committed this record; recovery uses it to detect a finished commit.</summary>
    public string OperationId { get; set; } = "";

    /// <summary>The version retained for rollback, with the config backup taken before it was replaced.</summary>
    public string? PreviousVersion { get; set; }
    public string? PreviousEntryPoint { get; set; }
    public string? PreviousBackup { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public ReleaseVersion ParsedVersion => ReleaseVersion.Parse(Version);
}

public sealed record InstalledRegistry
{
    public int Schema { get; set; } = 1;
    public List<InstalledRecord> Apps { get; set; } = [];
}

/// <summary>The active-version pointer stored in each application's install directory.</summary>
public sealed record ActivePointer(string Version, string EntryPoint);

public enum JournalState
{
    Prepared,
    Applying,
    Switched,
    Committed,
    RolledBack,
    Aborted
}

/// <summary>A config file or folder replaced during an operation; Retired holds the previous live copy.</summary>
public sealed record ConfigSwap(string Live, string Retired, bool LiveExisted);

/// <summary>A config location outside the install directory and where its pre-operation copy is kept.</summary>
public sealed record ConfigBackup(string Live, string Backup);

/// <summary>The Start menu shortcuts Multitool made, so it only ever changes or removes its own.</summary>
public sealed record ShortcutRecord
{
    /// <summary>By application id, or <c>multitool</c>.</summary>
    public Dictionary<string, OwnedShortcut> Shortcuts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed record OwnedShortcut(string Path, string Target);

public enum SelfUpdateState
{
    /// <summary>Downloaded and verified; waiting for the user.</summary>
    Prepared,

    /// <summary>Confirmed; Multitool is closing and the staged copy will take over.</summary>
    Confirmed,

    /// <summary>The staged copy has started replacing the installed executable.</summary>
    Applying,

    /// <summary>The new executable is in place and its startup is being checked.</summary>
    Replaced,
    Committed,
    RolledBack,
    Aborted
}

/// <summary>
/// The journal of one update of Multitool itself. The normal process writes it up to
/// <see cref="SelfUpdateState.Confirmed"/>; the staged copy, running the apply role, writes the rest.
/// </summary>
public sealed record SelfUpdateJournal
{
    public string OperationId { get; set; } = "";
    public string FromVersion { get; set; } = "";
    public string ToVersion { get; set; } = "";
    public SelfUpdateState State { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }

    /// <summary>The installed Multitool.exe that is replaced.</summary>
    public string Target { get; set; } = "";

    /// <summary>The verified download, which runs the apply role.</summary>
    public string Staged { get; set; } = "";

    /// <summary>A copy of the replaced executable, restored on rollback.</summary>
    public string Backup { get; set; } = "";

    /// <summary>Multitool's own state files, copied before the switch and restored on rollback.</summary>
    public string StateBackup { get; set; } = "";
    public string PreviousSha256 { get; set; } = "";
    public string NewSha256 { get; set; } = "";
    public bool DigestPublished { get; set; }
    public string DownloadedFrom { get; set; } = "";

    /// <summary>The process the apply role waits for before touching the executable.</summary>
    public int ParentProcessId { get; set; }

    /// <summary>Arguments Multitool is started again with afterwards, such as a trial data root.</summary>
    public List<string> Arguments { get; set; } = [];
    public string? Error { get; set; }

    /// <summary>Set once the outcome has been shown to the user.</summary>
    public bool Reported { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsFinished => State is SelfUpdateState.Committed or SelfUpdateState.RolledBack or SelfUpdateState.Aborted;
}

/// <summary>The resumable record of one mutation. It is written before each change it describes.</summary>
public sealed record OperationJournal
{
    public string OperationId { get; set; } = "";
    public string AppId { get; set; } = "";
    public string AppName { get; set; } = "";
    public OperationKind Kind { get; set; }
    public string? TargetVersion { get; set; }
    public string? PreviousVersion { get; set; }
    public string? PreviousEntryPoint { get; set; }
    public JournalState State { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string StagingDirectory { get; set; } = "";
    public string InstallDirectory { get; set; } = "";
    public string? BackupDirectory { get; set; }
    public string? NewVersionDirectory { get; set; }
    public string? ReplacedVersionDirectory { get; set; }
    public bool PointerWritten { get; set; }
    public List<ConfigSwap> ConfigSwaps { get; set; } = [];
    public List<ConfigBackup> ConfigBackups { get; set; } = [];

    /// <summary>Set before the new version is started; from then on rollback also restores the backed-up config.</summary>
    public bool NewVersionStarted { get; set; }
    public List<string> CompletedSteps { get; set; } = [];
    public string? Error { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsFinished => State is JournalState.Committed or JournalState.RolledBack or JournalState.Aborted;
}
