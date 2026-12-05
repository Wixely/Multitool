using CupriFace.Binding;
using Multitool.Core;
using Multitool.Engine;

namespace Multitool.App;

[CupriBindable]
public sealed partial class MultitoolModel
{
    public string View { get; set; } = "library";
    public bool Busy { get; set; }
    public bool Reviewing { get; set; }
    public string Status { get; set; } = "No software changes have been made.";
    public string Progress { get; set; } = "";

    public List<AppRow> AllApps { get; set; } = [];
    public List<HistoryRow> History { get; set; } = [];
    public List<FactRow> Settings { get; set; } = [];
    public List<StartupRow> Startup { get; set; } = [];
    public string StartupDisplay => Startup.Count > 0 ? "flex" : "none";
    public string StartupNote => "Starts minimised when you sign in to Windows. Install an app to add it here.";

    // Start menu: one switch per installed app, and Multitool's own.
    public List<StartupRow> Shortcuts { get; set; } = [];
    public string ShortcutsDisplay => Shortcuts.Count > 0 ? "flex" : "none";
    public string ShortcutsNote { get; set; } = "Each shortcut points at the installed version and moves with every update and rollback.";

    // Multitool itself: its version, and an update to it when one is published.
    public string SelfVersion { get; set; } = "";
    public string SelfDetail { get; set; } = "";
    public string SelfState { get; set; } = "";
    public string SelfStateClass { get; set; } = "";
    public List<DetailAction> SelfActions { get; set; } = [];

    /// <summary>The Updates list's row for Multitool, when a newer Multitool is published.</summary>
    public AppRow? SelfUpdateRow { get; set; }

    // Background checks while Multitool runs, and whether finding something shows a notification.
    public int CheckEveryHours { get; set; } = MultitoolSettings.DefaultCheckHours;
    public bool NotifyUpdates { get; set; } = true;
    public string CheckOff => CheckEveryHours == 0 ? "selected" : "";
    public string CheckSixHours => CheckEveryHours is > 0 and < 24 ? "selected" : "";
    public string CheckDaily => CheckEveryHours >= 24 ? "selected" : "";
    public string NotifyLabel => NotifyUpdates ? "On" : "Off";
    public string NotifyClass => NotifyUpdates ? "on" : "";
    public string ChecksNote => CheckEveryHours == 0
        ? "Multitool checks only when it starts and when you ask."
        : $"While Multitool is open, including minimised at sign-in, it checks every {(CheckEveryHours >= 24 ? "day" : $"{CheckEveryHours} hours")}. Nothing is downloaded or installed until you review it.";

    // Advanced: copies installed by hand, and diagnostics.
    public bool AdvancedOpen { get; set; }
    public string AdvancedDisplay => AdvancedOpen ? "flex" : "none";
    public string AdvancedLabel => AdvancedOpen ? "Hide advanced" : "Show advanced";
    public List<HandInstallRow> HandInstalls { get; set; } = [];
    public bool Scanned { get; set; }
    public string HandInstallsEmptyDisplay => Scanned && HandInstalls.Count == 0 ? "flex" : "none";
    public string DiagnosticsResult { get; set; } = "";
    public string DiagnosticsResultDisplay => DiagnosticsResult.Length > 0 ? "flex" : "none";

    // Add an app: detection fills these; the text fields are two-way bound, so the user can adjust them.
    public string AddRepository { get; set; } = "";
    public string AddName { get; set; } = "";
    public string AddArtifact { get; set; } = "";
    public string AddExecutable { get; set; } = "";
    public bool Detected { get; set; }
    public string DetectedRelease { get; set; } = "";
    public string DetectedAsset { get; set; } = "";
    public string DetectedOthers { get; set; } = "";
    public string AddNote { get; set; } = "";
    public string DetectedDisplay => Detected ? "flex" : "none";

    // Collections: the folders, not what is in them. What to collect is chosen in Browse.
    public List<CollectionFolderRow> CollectionFolders { get; set; } = [];
    public string CollectionsEmptyDisplay => CollectionFolders.Count == 0 ? "flex" : "none";

    // Index: listings searched as the user types.
    public string IndexQuery { get; set; } = "";
    public string IndexFilter { get; set; } = "all";
    public string IndexSummary { get; set; } = "Loading indexes.";
    public List<IndexRow> IndexItems { get; set; } = [];
    public List<IndexRow> IndexResults => IndexItems
        .Where(row => (IndexFilter == "all" || row.Kind == IndexFilter || (IndexFilter == "collected" && row.Collected)) && row.Matches(IndexQuery))
        .ToList();
    public string IndexEmptyDisplay => IndexResults.Count == 0 ? "flex" : "none";
    public string IndexEmptyText => IndexItems.Count == 0 ? "No indexes are loaded. Open Indexes to refresh them or add one." : "Nothing matches your search.";
    public string FilterAll => IndexFilter == "all" ? "selected" : "";
    public string FilterApps => IndexFilter == IndexItemKind.App ? "selected" : "";
    public string FilterInstallers => IndexFilter == IndexItemKind.Installer ? "selected" : "";
    public string FilterCollected => IndexFilter == "collected" ? "selected" : "";
    public List<IndexSourceRow> IndexSources { get; set; } = [];
    public string IndexAddress { get; set; } = "";
    public bool IndexDefaultsMissing { get; set; }
    public string RestoreIndexesDisplay => IndexDefaultsMissing ? "flex" : "none";

    // Details of one library app or index item.
    public string DetailTitle { get; set; } = "";
    public string DetailSubtitle { get; set; } = "";
    public string DetailInitial { get; set; } = "";
    public string DetailIcon { get; set; } = AppIcons.Fallback;
    public string DetailIconDisplay { get; set; } = "none";
    public string DetailInitialDisplay { get; set; } = "flex";
    public string DetailState { get; set; } = "";
    public string DetailStateClass { get; set; } = "";
    public List<FactRow> DetailFacts { get; set; } = [];
    public List<DetailAction> DetailActions { get; set; } = [];
    public string DetailTemplate { get; set; } = "";
    public string DetailTemplateNote { get; set; } = "";

    /// <summary>The view the details were opened from: library or browse.</summary>
    public string DetailBack { get; set; } = "library";

    public List<FactRow> ReviewFacts { get; set; } = [];
    public List<StepRow> ReviewSteps { get; set; } = [];
    public string ReviewTitle { get; set; } = "";
    public string ReviewSubtitle { get; set; } = "";
    public string ConfirmLabel { get; set; } = "Confirm";
    public string ReviewBadge { get; set; } = "Verified, not applied";

    public List<AppRow> Apps => View == "updates"
        ? [.. SelfUpdateRow is { } self ? [self] : Array.Empty<AppRow>(), .. AllApps.Where(app => app.IsUpdate)]
        : AllApps;

    public string ManagedCount => AllApps.Count(app => app.IsInstalled).ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string UpdateCount => (AllApps.Count(app => app.IsUpdate) + (SelfUpdateRow is null ? 0 : 1)).ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string AttentionCount => AllApps.Count(app => app.NeedsAttention).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public string SectionTitle => View == "updates" ? "Updates" : "Your tools";
    public string SectionSubtitle => View == "updates"
        ? "Each update is verified and reviewed before anything changes."
        : "Install, update, and carry settings forward from one place.";
    public string EmptyText => View == "updates" ? "Everything is up to date." : "No applications are in the catalog.";
    public string EmptyDisplay => Apps.Count == 0 ? "flex" : "none";

    public string LibraryDisplay => !Reviewing && View is "library" or "updates" ? "flex" : "none";
    public string AddDisplay => !Reviewing && View == "add" ? "flex" : "none";
    public string CollectionDisplay => !Reviewing && View == "collection" ? "flex" : "none";
    public string DetailsDisplay => !Reviewing && View == "details" ? "flex" : "none";
    public string BrowseDisplay => !Reviewing && View == "browse" ? "flex" : "none";
    public string IndexesDisplay => !Reviewing && View == "indexes" ? "flex" : "none";
    public string HistoryDisplay => !Reviewing && View == "history" ? "flex" : "none";
    public string HistoryEmptyDisplay => History.Count == 0 ? "flex" : "none";
    public string SettingsDisplay => !Reviewing && View == "settings" ? "flex" : "none";
    public string ReviewDisplay => Reviewing ? "flex" : "none";

    public string NavLibrary => View is "library" or "add" || (View == "details" && DetailBack == "library") ? "selected" : "";
    public string NavBrowse => View is "browse" or "indexes" || (View == "details" && DetailBack == "browse") ? "selected" : "";
    public string NavCollection => View == "collection" ? "selected" : "";
    public string NavUpdates => View == "updates" ? "selected" : "";
    public string NavHistory => View == "history" ? "selected" : "";
    public string NavSettings => View == "settings" ? "selected" : "";

    public string BusyClass => Busy ? "busy" : "";
    public string CheckLabel => Busy ? "Working" : "Check for updates";
    public string ProgressDisplay => Progress.Length > 0 ? "flex" : "none";

    public string NameFor(string? id) => AllApps.FirstOrDefault(app => app.Id == id)?.Name ?? "This application";

    public void Load(IReadOnlyList<AppStatus> statuses, IReadOnlyList<OperationJournal> journals, string? pendingUninstall, Func<string, bool>? startsAtSignIn = null)
    {
        AllApps = statuses.Select(status => AppRow.From(status, pendingUninstall, startsAtSignIn?.Invoke(status.Entry.Id) ?? false)).ToList();
        History = journals.Take(50).Select(HistoryRow.From).ToList();
    }

    public void ShowReview(PreparedOperation prepared)
    {
        var installed = prepared.Installed;
        var entry = prepared.Entry;
        var name = prepared.Entry.Name;
        var restarts = prepared.Plan.Steps.Any(step => step.Kind == OperationStepKind.StartApplication);

        ReviewTitle = prepared.Plan.Kind switch
        {
            OperationKind.Install => $"Install {name}",
            OperationKind.Repair => $"Repair {name}",
            _ => $"Update {name}"
        };
        ReviewSubtitle = installed is null
            ? $"Version {prepared.Candidate.Version} from {prepared.Entry.Provider.Describe()}"
            : $"{installed.Version} to {prepared.Candidate.Version} from {prepared.Entry.Provider.Describe()}";
        ConfirmLabel = prepared.Plan.Kind == OperationKind.Install ? "Install" : "Apply update";
        ReviewBadge = "Verified, not applied";

        ReviewFacts =
        [
            new("Download", prepared.DigestPublished
                ? $"{TransactionEngine.FormatSize(prepared.Candidate.Asset.Length)}, SHA-256 {prepared.PackageSha256[..12]} matched the published checksum"
                : $"SHA-256 {prepared.PackageSha256[..12]} computed on download; {prepared.Entry.Provider.Describe()} publishes no checksum, so only HTTPS vouches for it"),
            new("Running app", entry.Elevated
                ? prepared.IsRunning
                    ? $"{name} runs as administrator, so Multitool cannot close it. Close it before applying"
                    : $"Not running. {name} runs as administrator, so open it yourself afterwards"
                : prepared.IsRunning
                    ? entry.ExitArguments.Count > 0
                        ? $"{name} will be asked to quit ({string.Join(' ', entry.ExitArguments)}), then started again"
                        : $"{name} will be asked to close, then started again"
                    : "Not running; nothing will be closed"),
            new("Executable", prepared.Layout.Root.Length == 0 ? prepared.Layout.Executable : $"{prepared.Layout.Executable} (from {prepared.Layout.Root.TrimEnd('/')})"),
            new("Settings files", entry.ConfigFiles.Count == 0
                ? "None beside the executable"
                : installed is null
                    ? $"{string.Join(", ", entry.ConfigFiles)} from the release defaults"
                    : $"{string.Join(", ", entry.ConfigFiles)} carried forward; your values are kept"),
            new("Settings elsewhere", entry.ConfigLocations.Count == 0
                ? "None declared"
                : installed is null
                    ? string.Join(", ", entry.ConfigLocations)
                    : $"Backed up before the switch: {string.Join(", ", entry.ConfigLocations)}"),
            new("Health check", entry.Health.Mode == HealthMode.None
                ? "None declared"
                : restarts
                    ? $"{(entry.Health.Mode == HealthMode.Http ? "Health endpoint must answer" : "Must keep running")} for {entry.Health.TimeoutSeconds}s; a failure restores the previous state"
                    : "Runs when Multitool restarts the app; it is not running now"),
            new("Rollback", installed is null ? "A failure removes everything this install added" : $"{installed.Version} and its config backup are kept"),
            new("Elevation", "Not required; installs for this Windows user only")
        ];

        if (prepared.AdoptedFrom is { } adopted)
        {
            ReviewTitle = $"Adopt {name}";
            ReviewSubtitle = $"Version {prepared.Candidate.Version}, the release your copy matches, from {prepared.Entry.Provider.Describe()}";
            ConfirmLabel = "Adopt";
            ReviewFacts.Insert(1, new("Your copy", entry.ConfigFiles.Count > 0
                ? $"{adopted}: its {string.Join(", ", entry.ConfigFiles)} is carried in. The copy itself is left where it is; delete it once the managed one works"
                : $"{adopted} is left where it is. Its settings live outside the program folder, so the managed copy uses them as they are; delete the old copy once it works"));
        }

        var done = prepared.Journal.CompletedSteps.ToHashSet();
        ReviewSteps = prepared.Plan.Steps
            .Select(step => new StepRow(Describe(step.Kind, name), done.Contains(step.Kind.ToString()) ? "Done" : "Next", done.Contains(step.Kind.ToString()) ? "done" : ""))
            .ToList();
        Reviewing = true;
    }

    public void ShowSelfUpdateReview(PreparedSelfUpdate prepared)
    {
        var journal = prepared.Journal;
        ReviewTitle = "Update Multitool";
        ReviewSubtitle = $"{journal.FromVersion} to {journal.ToVersion} from GitHub Wixely/Multitool";
        ConfirmLabel = "Update and restart";
        ReviewBadge = "Verified, not applied";
        ReviewFacts =
        [
            new("Download", $"{TransactionEngine.FormatSize(prepared.Candidate.Asset.Length)}, SHA-256 {journal.NewSha256[..12]} matched the published checksum, and the file says it is Multitool {journal.ToVersion}"),
            new("Replaces", journal.Target),
            new("While it updates", "Multitool closes. The verified copy replaces Multitool.exe, checks that the new version starts, and opens it"),
            new("If it fails", $"Multitool {journal.FromVersion} and its settings are put back and opened again"),
            new("Your applications", "Not touched; they keep running")
        ];
        ReviewSteps =
        [
            new("Download Multitool and check its SHA-256 and identity", "Done", "done"),
            new("Back up Multitool's settings and close it", "Next", ""),
            new("Back up Multitool.exe and put the new version in its place", "Next", ""),
            new("Check that the new version starts, or restore the backup", "Next", ""),
            new("Open Multitool again", "Next", "")
        ];
        Reviewing = true;
    }

    public void ShowInstallerReview(PreparedInstaller prepared)
    {
        var item = prepared.Item;
        var length = new FileInfo(prepared.File).Length;
        ReviewTitle = $"Run {item.Name}";
        ReviewSubtitle = $"Version {prepared.Candidate.Version} from {item.Source.Describe()}";
        ConfirmLabel = "Run installer";
        ReviewBadge = "Verified, not run";
        ReviewFacts =
        [
            new("Download", prepared.DigestPublished
                ? $"{TransactionEngine.FormatSize(length)}, SHA-256 {prepared.Sha256[..12]} matched the published checksum"
                : $"{TransactionEngine.FormatSize(length)}, SHA-256 {prepared.Sha256[..12]} computed on download; {item.Source.Describe()} publishes no checksum, so only HTTPS vouches for it"),
            new("Installer", prepared.FileName),
            new("Listed by", $"{item.IndexName} ({SoftwareIndexes.Describe(item.IndexUrl)})"),
            new("When it runs", "The installer opens with its own screens. Windows asks for permission if it needs administrator rights"),
            new("Afterwards", "Multitool does not track or uninstall what it installs. The download is removed after a day")
        ];
        if (item.Notes is { Length: > 0 } notes)
            ReviewFacts.Add(new("Note", notes));

        ReviewSteps =
        [
            new("Download the installer", "Done", "done"),
            new("Check length, SHA-256, and that it is a Windows program", "Done", "done"),
            new($"Start {prepared.FileName}", "Next", "")
        ];
        Reviewing = true;
    }

    public void HideReview()
    {
        Reviewing = false;
        ReviewFacts = [];
        ReviewSteps = [];
    }

    private static string Describe(OperationStepKind step, string name) => step switch
    {
        OperationStepKind.Download => "Download the release artifact",
        OperationStepKind.VerifyPackage => "Check length, SHA-256, archive paths, and the executable",
        OperationStepKind.StopApplication => $"Ask {name} to close",
        OperationStepKind.BackUpConfiguration => "Back up configuration outside the install directory",
        OperationStepKind.ExtractToStaging => "Extract into a fresh staging directory",
        OperationStepKind.CarryConfiguration => "Carry settings files into the new version",
        OperationStepKind.ValidateStaging => "Validate staged files and configuration",
        OperationStepKind.SwitchActiveVersion => "Switch the active version",
        OperationStepKind.StartApplication => $"Start {name} again",
        OperationStepKind.RunHealthCheck => "Run the application's health check",
        OperationStepKind.Commit => "Record the new version",
        OperationStepKind.RetainRollback => "Keep the previous version for rollback",
        _ => step.ToString()
    };
}

[CupriBindable]
public sealed partial class AppRow
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Initial { get; set; } = "";
    public string IconSource { get; set; } = AppIcons.Fallback;
    public string IconDisplay { get; set; } = "none";
    public string InitialDisplay { get; set; } = "flex";
    public string Summary { get; set; } = "";
    public string VersionLine { get; set; } = "";
    public string State { get; set; } = "";
    public string StateClass { get; set; } = "";
    public string Action { get; set; } = "";
    public string ActionKind { get; set; } = "";
    public string OpenDisplay { get; set; } = "none";
    public string RollbackDisplay { get; set; } = "none";
    public string RollbackLabel { get; set; } = "Roll back";
    public string UninstallDisplay { get; set; } = "none";
    public string UninstallLabel { get; set; } = "Uninstall";
    public string RemoveDisplay { get; set; } = "none";
    public bool IsInstalled { get; set; }
    public bool IsUpdate { get; set; }
    public bool NeedsAttention { get; set; }

    /// <summary>
    /// Only the buttons that apply to this card. Hidden buttons still cost layout on every hover,
    /// so they are left out rather than set to display:none.
    /// </summary>
    public List<RowAction> Actions
    {
        get
        {
            var actions = new List<RowAction>();
            if (OpenDisplay == "flex")
                actions.Add(new RowAction(Id, "Open", "open", "secondary"));
            if (RollbackDisplay == "flex")
                actions.Add(new RowAction(Id, RollbackLabel, "rollback", "secondary"));
            if (UninstallDisplay == "flex")
                actions.Add(new RowAction(Id, UninstallLabel, "uninstall", "secondary"));
            if (RemoveDisplay == "flex")
                actions.Add(new RowAction(Id, "Remove", "remove", "secondary"));
            actions.Add(new RowAction(Id, Action, ActionKind, "primary " + ActionKind));
            return actions;
        }
    }

    public static AppRow From(AppStatus status, string? pendingUninstall, bool startsAtSignIn = false)
    {
        var entry = status.Entry;
        var installed = status.Installed;
        var latest = status.Latest;
        var state = status.State;
        var running = status.IsRunning ? " · running" : "";

        var row = new AppRow
        {
            Id = entry.Id,
            Name = entry.Name,
            Initial = entry.Name[..1].ToUpperInvariant(),
            Summary = entry.Source == "user" ? $"{entry.Summary} · user catalog" : entry.Summary,
            IsInstalled = installed is not null,
            IsUpdate = state == AppState.UpdateAvailable,
            NeedsAttention = status.Problem is not null,
            OpenDisplay = installed is not null && state != AppState.UpToDate ? "flex" : "none",
            RollbackDisplay = installed?.PreviousVersion is not null ? "flex" : "none",
            RollbackLabel = installed?.PreviousVersion is { } previous ? $"Back to {previous}" : "Roll back",
            UninstallDisplay = installed is not null ? "flex" : "none",
            RemoveDisplay = entry.Source == "user" && installed is null ? "flex" : "none",
            UninstallLabel = pendingUninstall == entry.Id ? "Confirm" : "Uninstall"
        };

        (row.VersionLine, row.State, row.StateClass, row.Action, row.ActionKind) = state switch
        {
            AppState.NotAdopted => ("Not managed yet · adoption checks pending", "Adoption needed", "", "Locked", "locked"),
            AppState.NotInstalled => ("Not installed · check for the latest release", "Not installed", "", "Check", "check"),
            AppState.Available => ($"Not installed · latest {latest!.Version} · {TransactionEngine.FormatSize(latest.Asset.Length)}", "Available", "ready", "Install", "install"),
            AppState.UpdateAvailable => ($"Installed {installed!.Version} · latest {latest!.Version}{running}", "Update ready", "update", "Update", "update"),
            AppState.Unavailable => (status.Problem ?? "Release source unavailable", "Unavailable", "warn", "Retry", "check"),
            _ => ($"Installed {installed!.Version}{(latest is null ? "" : $" · latest {latest.Version}")}{running}", "Up to date", "ready", "Open", "open")
        };

        if (installed is not null && startsAtSignIn)
            row.VersionLine += " · starts at sign-in";

        if (status.Problem is not null && state != AppState.Unavailable)
            row.VersionLine += $" · {status.Problem}";

        AppIcons.Apply(row);
        return row;
    }
}

[CupriBindable]
public sealed partial class HistoryRow
{
    public string When { get; set; } = "";
    public string Title { get; set; } = "";
    public string Result { get; set; } = "";
    public string ResultClass { get; set; } = "";
    public string Detail { get; set; } = "";

    public static HistoryRow From(OperationJournal journal)
    {
        var version = journal.TargetVersion ?? journal.PreviousVersion;
        return new HistoryRow
        {
            When = journal.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture),
            Title = $"{journal.Kind} {journal.AppName} {version}".Trim(),
            Result = journal.State switch
            {
                JournalState.Committed => "Completed",
                JournalState.RolledBack => "Rolled back",
                JournalState.Aborted => "Not applied",
                JournalState.Prepared => "Awaiting review",
                _ => "In progress"
            },
            ResultClass = journal.State switch
            {
                JournalState.Committed => "ready",
                JournalState.RolledBack => "update",
                _ => ""
            },
            Detail = journal.Error ?? ""
        };
    }
}

/// <summary>Artwork for known applications, taken from each project's own icon and embedded under Assets/apps.</summary>
public static class AppIcons
{
    public const string Fallback = "Assets/multitool-icon.png";
    private static readonly HashSet<string> Embedded = [.. typeof(AppIcons).Assembly.GetManifestResourceNames()];

    public static string? For(string appId) =>
        Embedded.Contains($"Assets/apps/{appId}.png") ? $"Assets/apps/{appId}.png" : null;

    public static void Apply(AppRow row)
    {
        var icon = For(row.Id);
        row.IconSource = icon ?? Fallback;
        row.IconDisplay = icon is null ? "none" : "flex";
        row.InitialDisplay = icon is null ? "flex" : "none";
    }
}

/// <summary>One sign-in switch in Settings: Multitool itself, or an installed application.</summary>
[CupriBindable]
public sealed partial class StartupRow
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Initial { get; set; } = "";
    public string IconSource { get; set; } = AppIcons.Fallback;
    public string IconDisplay { get; set; } = "flex";
    public string InitialDisplay { get; set; } = "none";
    public string Detail { get; set; } = "";
    public string Label { get; set; } = "Off";
    public string StateClass { get; set; } = "";

    public static StartupRow For(string key, string name, string? icon, string detail, bool enabled) => new()
    {
        Key = key,
        Name = name,
        Initial = name[..1].ToUpperInvariant(),
        IconSource = icon ?? AppIcons.Fallback,
        IconDisplay = icon is null ? "none" : "flex",
        InitialDisplay = icon is null ? "flex" : "none",
        Detail = detail,
        Label = enabled ? "On" : "Off",
        StateClass = enabled ? "on" : ""
    };

    public static string DetailFor(Multitool.Core.CatalogEntry entry) => entry switch
    {
        { Elevated: true } => "Runs as administrator: Windows asks for permission at each sign-in, and it opens normally",
        { StartMinimized: Multitool.Core.MinimizeMode.Tray } => "Starts hidden in the tray",
        _ => "Starts minimised to the taskbar"
    };
}

[CupriBindable]
public sealed partial class FactRow
{
    public FactRow()
    {
    }

    public FactRow(string label, string value)
    {
        Label = label;
        Value = value;
    }

    public string Label { get; set; } = "";
    public string Value { get; set; } = "";
}

[CupriBindable]
public sealed partial class StepRow
{
    public StepRow()
    {
    }

    public StepRow(string text, string stateLabel, string stateClass)
    {
        Text = text;
        StateLabel = stateLabel;
        StateClass = stateClass;
    }

    public string Text { get; set; } = "";
    public string StateLabel { get; set; } = "";
    public string StateClass { get; set; } = "";
}

/// <summary>One result on the Browse page.</summary>
[CupriBindable]
public sealed partial class IndexRow
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Initial { get; set; } = "";
    public string Summary { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Kind { get; set; } = IndexItemKind.App;
    public string KindLabel { get; set; } = "";
    public string KindClass { get; set; } = "";
    public string PrimaryLabel { get; set; } = "";
    public string PrimaryAction { get; set; } = "";
    public string SearchText { get; set; } = "";
    public bool Collected { get; set; }
    public string CollectLabel { get; set; } = "Collect";

    public bool Matches(string? query) =>
        string.IsNullOrWhiteSpace(query) ||
        query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word => SearchText.Contains(word, StringComparison.OrdinalIgnoreCase));

    public static IndexRow From(string key, IndexItem item, bool inLibrary, bool collected = false)
    {
        var (label, action) = item.IsInstaller ? ("Run once", "run") : inLibrary ? ("In library", "library") : ("Install", "install");
        var parts = new List<string>();
        if (item.Publisher is { Length: > 0 } publisher)
            parts.Add(publisher);
        parts.Add(item.Source.Describe());
        parts.Add(item.IndexName);
        if (item.Tags.Count > 0)
            parts.Add(string.Join(", ", item.Tags.Take(4)));
        return new IndexRow
        {
            Key = key,
            Name = item.Name,
            Initial = item.Name[..1].ToUpperInvariant(),
            Summary = item.Summary,
            Detail = string.Join(" · ", parts),
            Kind = item.Kind ?? IndexItemKind.App,
            KindLabel = item.IsInstaller ? "Installer" : item.Elevated ? "App · admin" : "App",
            KindClass = item.IsInstaller ? "update" : "ready",
            PrimaryLabel = label,
            PrimaryAction = action,
            Collected = collected,
            CollectLabel = collected ? "Collected" : "Collect",
            SearchText = string.Join(' ', [item.Id, item.Name, item.Publisher ?? "", item.Summary, .. item.Tags])
        };
    }
}

/// <summary>One index in the Indexes view.</summary>
[CupriBindable]
public sealed partial class IndexSourceRow
{
    public string Url { get; set; } = "";
    public string Name { get; set; } = "";
    public string Initial { get; set; } = "";
    public string Detail { get; set; } = "";
    public string StateClass { get; set; } = "";

    public static IndexSourceRow From(IndexSource source)
    {
        var problems = source.Problems.Count == 0 ? "" : " · " + string.Join(" ", source.Problems.Take(2)) + (source.Problems.Count > 2 ? $" (and {source.Problems.Count - 2} more)" : "");
        return new IndexSourceRow
        {
            Url = source.Url,
            Name = source.Name,
            Initial = source.Name[..1].ToUpperInvariant(),
            Detail = $"{SoftwareIndexes.Describe(source.Url)} · {source.Items.Count} item{(source.Items.Count == 1 ? "" : "s")} · {source.Origin}{problems}",
            StateClass = source.Listing is null ? "warn" : ""
        };
    }
}

/// <summary>A button on the details view. <see cref="Command"/> names what it does; <see cref="Argument"/> what it acts on.</summary>
[CupriBindable]
public sealed partial class DetailAction
{
    public string Label { get; set; } = "";
    public string Command { get; set; } = "";
    public string Argument { get; set; } = "";
    public string Style { get; set; } = "secondary";

    public static DetailAction Of(string label, string command, string argument = "", bool primary = false) =>
        new() { Label = label, Command = command, Argument = argument, Style = primary ? "primary" : "secondary" };
}

/// <summary>One collection folder: where it is, how full it is, and how it keeps old versions. Never which apps it holds.</summary>
[CupriBindable]
public sealed partial class CollectionFolderRow
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public string Initial { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Result { get; set; } = "";
    public string ResultClass { get; set; } = "";
    public string ResultDisplay => Result.Length > 0 ? "flex" : "none";
    public string State { get; set; } = "";
    public string StateClass { get; set; } = "";
    public string Keep { get; set; } = "";
    public bool Available { get; set; }
    public string ActionsDisplay => Available ? "flex" : "none";

    public static CollectionFolderRow From(InstallerCollection collection, CollectionFolderSummary summary, (string Text, string Class)? result)
    {
        var updated = summary.UpdatedAt is { } at ? $"updated {at.ToLocalTime():yyyy-MM-dd HH:mm}" : "never updated";
        return new CollectionFolderRow
        {
            Path = collection.Root,
            Name = collection.Name,
            Initial = collection.Name[..1].ToUpperInvariant(),
            Available = summary.Available,
            State = summary.Available ? "Connected" : "Not connected",
            StateClass = summary.Available ? "ready" : "warn",
            Detail = summary.Available
                ? $"{collection.Root} · {summary.Items} item{(summary.Items == 1 ? "" : "s")}, {summary.Collected} downloaded · Latest {TransactionEngine.FormatSize(summary.LatestBytes)} · Archive {TransactionEngine.FormatSize(summary.ArchiveBytes)} · {updated}"
                : $"{collection.Root} · connect the drive or share to update it",
            Keep = summary.KeepArchived == 1 ? "Keeps 1 older version" : $"Keeps {summary.KeepArchived} older versions",
            Result = result?.Text ?? (summary.Problems.Count > 0 ? string.Join(" ", summary.Problems.Take(2)) : ""),
            ResultClass = result?.Class ?? (summary.Problems.Count > 0 ? "warn" : "")
        };
    }
}

/// <summary>A copy of a catalog application installed by hand, found in Settings → Advanced.</summary>
[CupriBindable]
public sealed partial class HandInstallRow
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string Initial { get; set; } = "";
    public string IconSource { get; set; } = AppIcons.Fallback;
    public string IconDisplay { get; set; } = "none";
    public string InitialDisplay { get; set; } = "flex";
    public string Detail { get; set; } = "";
    public string State { get; set; } = "";
    public string StateClass { get; set; } = "";
    public string AdoptDisplay { get; set; } = "none";

    public static HandInstallRow From(string key, HandInstall found)
    {
        var icon = AppIcons.For(found.Entry.Id);
        return new HandInstallRow
        {
            Key = key,
            Name = found.Version is { } version ? $"{found.Entry.Name} {version}" : found.Entry.Name,
            Initial = found.Entry.Name[..1].ToUpperInvariant(),
            IconSource = icon ?? AppIcons.Fallback,
            IconDisplay = icon is null ? "none" : "flex",
            InitialDisplay = icon is null ? "flex" : "none",
            Detail = $"{found.Executable} · {found.Detail}",
            State = found.State switch
            {
                HandInstallState.Verified => "Matches release",
                HandInstallState.Different => "Not a release",
                _ => "Unknown"
            },
            StateClass = found.State switch
            {
                HandInstallState.Verified => "ready",
                HandInstallState.Different => "warn",
                _ => ""
            },
            AdoptDisplay = found.State == HandInstallState.Verified ? "block" : "none"
        };
    }
}

/// <summary>One button on a library card.</summary>
[CupriBindable]
public sealed partial class RowAction
{
    public RowAction()
    {
    }

    public RowAction(string id, string label, string action, string style)
    {
        Id = id;
        Label = label;
        Action = action;
        Style = style;
    }

    public string Id { get; set; } = "";
    public string Label { get; set; } = "";
    public string Action { get; set; } = "";
    public string Style { get; set; } = "secondary";
}
