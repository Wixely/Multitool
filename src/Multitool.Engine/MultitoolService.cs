using System.Collections.Concurrent;
using Multitool.Core;

namespace Multitool.Engine;

public enum AppState
{
    NotAdopted,
    NotInstalled,
    Available,
    UpToDate,
    UpdateAvailable,
    Unavailable
}

public sealed record AppStatus(
    CatalogEntry Entry,
    InstalledRecord? Installed,
    ReleaseCandidate? Latest,
    bool IsRunning,
    string? Problem)
{
    public AppState State => this switch
    {
        { Entry.Adopted: false } when Installed is null => AppState.NotAdopted,
        { Problem: not null } when Latest is null && Installed is null => AppState.Unavailable,
        { Installed: null, Latest: null } => AppState.NotInstalled,
        { Installed: null } => AppState.Available,
        { Latest: { } latest, Installed: { } installed } when latest.Version > installed.ParsedVersion => AppState.UpdateAvailable,
        _ => AppState.UpToDate
    };
}

/// <summary>The application service behind the interface. It owns no Windows types.</summary>
public sealed class MultitoolService
{
    private readonly MultitoolPaths paths;
    private readonly TransactionEngine engine;
    private readonly IReleaseProviderFactory providers;
    private readonly IProcessController processes;
    private readonly RegistryStore registry;
    private readonly JournalStore journals;
    private readonly CatalogLoader catalogLoader;
    private readonly ConcurrentDictionary<string, ReleaseCandidate?> latest = new();
    private readonly ConcurrentDictionary<string, string> problems = new();
    private readonly StartupEntries? startup;
    private readonly SettingsStore settings;
    private readonly InstallerRunner installers;
    private IReadOnlyList<CatalogEntry> catalog = [];

    public MultitoolService(MultitoolPaths paths, TransactionEngine engine, IReleaseProviderFactory providers, IProcessController processes, StartupEntries? startup = null, HttpClient? http = null)
    {
        this.paths = paths;
        this.engine = engine;
        this.providers = providers;
        this.processes = processes;
        this.startup = startup;
        registry = new RegistryStore(paths);
        journals = new JournalStore(paths);
        catalogLoader = new CatalogLoader(paths);
        settings = new SettingsStore(paths);
        Indexes = new SoftwareIndexes(paths, http);
        installers = new InstallerRunner(paths, providers, processes, engine.Architecture);
    }

    /// <summary>The indexes the Browse page searches.</summary>
    public SoftwareIndexes Indexes { get; }

    public MultitoolPaths Paths => paths;
    public bool SupportsStartup => startup is not null;
    public DateTimeOffset? LastChecked { get; private set; }

    /// <summary>Recovers interrupted operations, then loads the catalog. Returns messages worth showing the user.</summary>
    public IReadOnlyList<string> Start()
    {
        var messages = new List<string>(engine.Recover());
        var (entries, errors) = catalogLoader.Load();
        catalog = entries;
        messages.AddRange(errors);

        // Entries point at this Multitool executable; keep them right if it has moved since they were made.
        startup?.Refresh([StartupEntries.MultitoolKey, .. registry.Load().Apps.Select(app => app.Id)]);
        installers.CleanUp(TimeSpan.FromDays(1));
        return messages;
    }

    public IReadOnlyList<AppStatus> Inventory()
    {
        var installed = registry.Load().Apps.ToDictionary(app => app.Id);
        var records = installed.Values.ToList();
        var running = records.Zip(processes.AreRunning(records)).Where(pair => pair.Second).Select(pair => pair.First.Id).ToHashSet();
        return catalog
            .Select(entry =>
            {
                installed.TryGetValue(entry.Id, out var record);
                return new AppStatus(
                    entry,
                    record,
                    latest.GetValueOrDefault(entry.Id),
                    record is not null && running.Contains(entry.Id),
                    problems.GetValueOrDefault(entry.Id));
            })
            .ToList();
    }

    /// <summary>Asks each adopted entry's provider for its newest allowed release. A failing provider leaves the app usable.</summary>
    public Task CheckForUpdatesAsync(CancellationToken cancellationToken) =>
        CheckAsync(catalog.Where(entry => entry.Adopted), cancellationToken);

    /// <summary>Checks one application, such as one just added from an index.</summary>
    public Task CheckForUpdatesAsync(string appId, CancellationToken cancellationToken) =>
        CheckAsync([Find(appId)], cancellationToken);

    private async Task CheckAsync(IEnumerable<CatalogEntry> entries, CancellationToken cancellationToken)
    {
        await Parallel.ForEachAsync(entries.Where(entry => entry.Adopted), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken }, async (entry, token) =>
        {
            try
            {
                var releases = await providers.For(entry.Provider).ListReleasesAsync(entry.Provider, entry.Name, token).ConfigureAwait(false);
                var candidate = ReleaseSelector.SelectLatest(entry, releases, engine.Architecture);
                latest[entry.Id] = candidate;
                if (candidate is null)
                    problems[entry.Id] = "No release carries the expected artifact.";
                else
                    problems.TryRemove(entry.Id, out _);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                problems[entry.Id] = TransactionEngine.Describe(exception);
            }
        }).ConfigureAwait(false);
        LastChecked = DateTimeOffset.Now;
    }

    public Task<PreparedOperation> PrepareAsync(string appId, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var entry = Find(appId);
        var candidate = latest.GetValueOrDefault(appId)
            ?? throw new OperationFailedException("Check for updates first; no release is known for this application.", rolledBack: false);
        return engine.PrepareAsync(entry, candidate, progress, cancellationToken);
    }

    public Task<OperationJournal> ApplyAsync(PreparedOperation prepared, IProgress<string>? progress, CancellationToken cancellationToken) =>
        engine.ApplyAsync(prepared, progress, cancellationToken);

    public void Discard(PreparedOperation prepared) => engine.Discard(prepared);

    public Task<OperationJournal> RollBackAsync(string appId, CancellationToken cancellationToken) =>
        engine.RollBackToPreviousAsync(appId, cancellationToken);

    public async Task<OperationJournal> UninstallAsync(string appId, CancellationToken cancellationToken)
    {
        var journal = await engine.UninstallAsync(appId, cancellationToken).ConfigureAwait(false);
        startup?.Set(appId, enabled: false);
        return journal;
    }

    /// <summary>Whether Multitool (<see cref="StartupEntries.MultitoolKey"/>) or an installed application starts at sign-in.</summary>
    public bool StartsAtSignIn(string key) => startup?.IsEnabled(key) ?? false;

    public void SetStartsAtSignIn(string key, bool enabled)
    {
        if (startup is null)
            throw new OperationFailedException("Starting at sign-in is not supported here.", rolledBack: false);
        if (key != StartupEntries.MultitoolKey && registry.Find(key) is null)
            throw new OperationFailedException("Install the application before starting it at sign-in.", rolledBack: false);
        startup.Set(key, enabled);
    }

    public CatalogEntry? CatalogEntry(string appId) => catalog.FirstOrDefault(entry => entry.Id == appId);

    // ---- adding software ---------------------------------------------------------------------

    /// <summary>Reads a GitHub project's latest release and proposes how to manage it.</summary>
    public Task<DetectedApp> DetectGitHubAsync(string text, CancellationToken cancellationToken) =>
        GitHubDetector.DetectAsync(providers.For(new ProviderSpec { Kind = ProviderSpec.GitHub }), text, cancellationToken);

    /// <summary>Adds an application to the user catalog. User-added applications are adopted by the user's own choice.</summary>
    public CatalogEntry AddUserApp(CatalogEntry entry)
    {
        var adopted = entry with { Adopted = true };
        catalogLoader.SaveUserEntry(adopted);
        ReloadCatalog();
        return adopted;
    }

    public void RemoveUserApp(string appId)
    {
        if (registry.Find(appId) is not null)
            throw new OperationFailedException("Uninstall the application before removing it from the library.", rolledBack: false);
        if (!catalogLoader.RemoveUserEntry(appId))
            throw new OperationFailedException("Only applications you added can be removed.", rolledBack: false);
        ReloadCatalog();
    }

    /// <summary>The user catalog, created empty when missing, for editing sources by hand.</summary>
    public string EnsureUserCatalog()
    {
        if (!File.Exists(paths.UserCatalogFile))
            FileSystem.WriteJsonAtomic(paths.UserCatalogFile, new Catalog(), MultitoolJson.Default.Catalog);
        return paths.UserCatalogFile;
    }

    public IReadOnlyList<string> ReloadCatalog()
    {
        var (entries, errors) = catalogLoader.Load();
        catalog = entries;
        return errors;
    }

    // ---- indexes ------------------------------------------------------------------------------

    /// <summary>Adds an index app to the library; it installs and updates like any other.</summary>
    public CatalogEntry AddFromIndex(IndexItem item)
    {
        if (item.IsInstaller)
            throw new OperationFailedException($"{item.Name} is an installer; run it once or add it to the collection.", rolledBack: false);
        return AddUserApp(item.ToCatalogEntry());
    }

    public Task<PreparedInstaller> PrepareInstallerAsync(IndexItem item, IProgress<string>? progress, CancellationToken cancellationToken) =>
        installers.PrepareAsync(item, progress, cancellationToken);

    public int? RunInstaller(PreparedInstaller prepared) => installers.Run(prepared);

    public void DiscardInstaller(PreparedInstaller prepared) => installers.Discard(prepared);

    /// <summary>Adds any index item to a collection, which then keeps its newest download.</summary>
    public InstallerCollection AddToCollection(IndexItem item, string? folder = null) => AddToCollection(item.ToCollectionItem(), folder);

    public InstallerCollection AddToCollection(CollectionItem item, string? folder = null)
    {
        var collection = OnlyCollection(folder);
        if (!collection.IsAvailable)
            throw new OperationFailedException($"{collection.Root} is not connected.", rolledBack: false);
        collection.SaveItem(item);
        return collection;
    }

    public void RemoveFromCollection(string itemName, string folder)
    {
        var collection = OnlyCollection(folder);
        if (!collection.IsAvailable)
            throw new OperationFailedException($"{collection.Root} is not connected.", rolledBack: false);
        collection.RemoveItem(itemName);
    }

    // ---- installer collection ----------------------------------------------------------------

    /// <summary>The collection folders, in the order they were added.</summary>
    public IReadOnlyList<string> CollectionFolders()
    {
        var saved = settings.Load();
        return saved.CollectionFolders ?? (saved.CollectionFolder is { Length: > 0 } single ? [single] : []);
    }

    public IReadOnlyList<InstallerCollection> Collections() =>
        CollectionFolders().Select(folder => new InstallerCollection(folder, providers, engine.Architecture)).ToList();

    public InstallerCollection? Collection(string folder) =>
        Collections().FirstOrDefault(collection => collection.Root.Equals(Path.GetFullPath(folder), StringComparison.OrdinalIgnoreCase));

    /// <summary>Adds a folder as a collection, creating its layout and starting definitions when it is new.</summary>
    public InstallerCollection AddCollectionFolder(string folder)
    {
        var collection = new InstallerCollection(folder, providers, engine.Architecture);
        collection.Load();
        var folders = CollectionFolders().ToList();
        if (!folders.Any(existing => Path.GetFullPath(existing).Equals(collection.Root, StringComparison.OrdinalIgnoreCase)))
            folders.Add(collection.Root);
        settings.Save(settings.Load() with { CollectionFolders = folders, CollectionFolder = null });
        return collection;
    }

    /// <summary>Forgets a collection folder. Its files stay where they are, and adding it again picks them up.</summary>
    public void RemoveCollectionFolder(string folder)
    {
        var full = Path.GetFullPath(folder);
        var folders = CollectionFolders().Where(existing => !Path.GetFullPath(existing).Equals(full, StringComparison.OrdinalIgnoreCase)).ToList();
        settings.Save(settings.Load() with { CollectionFolders = folders, CollectionFolder = null });
    }

    /// <summary>The named collection, or the only one there is when none is named.</summary>
    public InstallerCollection OnlyCollection(string? folder)
    {
        if (folder is not null)
            return Collection(folder) ?? throw new OperationFailedException("That folder is no longer in Collections.", rolledBack: false);
        var collections = Collections();
        return collections.Count switch
        {
            0 => throw new OperationFailedException("Add a collection folder first, in Collections.", rolledBack: false),
            1 => collections[0],
            _ => throw new OperationFailedException("You have several collections; choose one in the item's details.", rolledBack: false)
        };
    }

    /// <summary>Opens a file or folder with whatever Windows associates with it, such as Explorer or an editor.</summary>
    public void Open(string path) => processes.Start(path, Directory.Exists(path) ? path : Path.GetDirectoryName(path)!);

    /// <summary>Opens an https page, such as a project's GitHub page, in the default browser.</summary>
    public void OpenAddress(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps)
            throw new OperationFailedException("Only https pages are opened.", rolledBack: false);
        processes.Start(address.ToString(), AppContext.BaseDirectory);
    }

    /// <summary>The page people read for a source: a GitHub project, a download page, or the local folder.</summary>
    public static string? SourcePage(ProviderSpec source) => source.Kind switch
    {
        ProviderSpec.GitHub => $"https://github.com/{source.Owner}/{source.Repository}",
        ProviderSpec.Local => source.Path,
        _ => source.Address
    };

    /// <summary>A catalog entry or index item as JSON, the way it would be written in a catalog or index file.</summary>
    public static string Template(CatalogEntry entry) => Templates.Write(entry, new CatalogEntry());

    public static string Template(IndexItem item) => Templates.Write(item, new IndexItem());

    /// <summary>Starts the active version and returns its process id when one can be reported.</summary>
    public int? Launch(string appId)
    {
        var record = registry.Find(appId) ?? throw new OperationFailedException("The application is not installed.", rolledBack: false);
        var pointer = TransactionEngine.ReadPointer(record.InstallDirectory)
            ?? throw new OperationFailedException("The active version pointer is missing. Repair the application.", rolledBack: false);
        var versionDirectory = Path.Combine(record.InstallDirectory, "versions", pointer.Version);
        var executable = Path.Combine([versionDirectory, .. pointer.EntryPoint.Split('/')]);
        if (!File.Exists(executable))
            throw new OperationFailedException("The application's files are missing. Repair the application.", rolledBack: false);
        return processes.Start(executable, versionDirectory);
    }

    public IReadOnlyList<OperationJournal> History() => journals.LoadAll();

    private CatalogEntry Find(string appId) =>
        catalog.FirstOrDefault(entry => entry.Id == appId)
        ?? throw new OperationFailedException("The application is not in the catalog.", rolledBack: false);
}

internal static class Templates
{
    // Readable output: notepad++ stays notepad++ rather than notepad++.
    public static readonly System.Text.Json.JsonSerializerOptions Options = new(MultitoolJson.Default.Options)
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>Writes only what differs from <paramref name="defaults"/>, so the template shows what was actually configured.</summary>
    public static string Write<T>(T value, T defaults)
    {
        var typeInfo = Options.GetTypeInfo(typeof(T));
        var written = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(value, typeInfo))!.AsObject();
        var plain = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(defaults, typeInfo))!.AsObject();
        foreach (var (name, node) in written.ToList())
        {
            if (name is not ("id" or "name") && System.Text.Json.Nodes.JsonNode.DeepEquals(node, plain[name]))
                written.Remove(name);
        }

        return written.ToJsonString(Options);
    }
}
