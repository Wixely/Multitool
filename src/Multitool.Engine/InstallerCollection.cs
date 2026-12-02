using System.Globalization;
using System.Text;
using System.Text.Json;
using Multitool.Core;

namespace Multitool.Engine;

public enum CollectionItemState
{
    /// <summary>Not checked against its source yet.</summary>
    Unchecked,
    Current,
    UpdateAvailable,
    NotCollected,
    Disabled,
    Failed
}

/// <summary>A collection folder at a glance, read without contacting any source or creating anything.</summary>
public sealed record CollectionFolderSummary(
    bool Available,
    int Items,
    int Enabled,
    int Collected,
    long LatestBytes,
    long ArchiveBytes,
    int KeepArchived,
    DateTimeOffset? UpdatedAt,
    IReadOnlyList<string> Problems);

public sealed record CollectionItemStatus(CollectionItem Item, CollectedFile? Current, ReleaseCandidate? Latest, CollectionItemState State, string? Problem);

/// <summary>
/// A folder that keeps the newest installer of every item in <c>Latest</c>, ready to run from a USB key,
/// and moves superseded ones to <c>Archive\&lt;item&gt;\&lt;version&gt;</c>. Nothing collected is ever run.
/// </summary>
public sealed class InstallerCollection(string root, IReleaseProviderFactory providers, string runtime)
{
    public const string DefinitionFileName = "collection.json";

    public string Root { get; } = Path.GetFullPath(root);
    public string LatestDirectory => Path.Combine(Root, "Latest");
    public string ArchiveDirectory => Path.Combine(Root, "Archive");
    public string DefinitionFile => Path.Combine(Root, DefinitionFileName);

    /// <summary>False when the folder is on a drive that is not connected, such as an unplugged USB key.</summary>
    public bool IsAvailable => Directory.Exists(Root);

    /// <summary>The folder's name, or the drive for a folder at a drive's root.</summary>
    public string Name => Path.GetFileName(Path.TrimEndingDirectorySeparator(Root)) is { Length: > 0 } name ? name : Path.TrimEndingDirectorySeparator(Root);
    private string MetaDirectory => Path.Combine(Root, ".multitool");
    private string StateFile => Path.Combine(MetaDirectory, "state.json");

    /// <summary>Reads the definitions, creating the folder layout and an empty collection.json on first use. What to collect is chosen in Browse.</summary>
    public (CollectionDefinition Definition, IReadOnlyList<string> Errors) Load()
    {
        Directory.CreateDirectory(LatestDirectory);
        Directory.CreateDirectory(ArchiveDirectory);
        var meta = Directory.CreateDirectory(MetaDirectory);
        meta.Attributes |= FileAttributes.Hidden;
        if (!File.Exists(DefinitionFile))
            FileSystem.WriteJsonAtomic(DefinitionFile, new CollectionDefinition(), MultitoolJson.Default.CollectionDefinition);

        try
        {
            var definition = FileSystem.ReadJson(DefinitionFile, MultitoolJson.Default.CollectionDefinition) ?? new CollectionDefinition();
            var errors = definition.Validate();
            var broken = definition.Items.Where(item => item.Validate().Any()).ToHashSet();
            return (definition with { Items = definition.Items.Where(item => !broken.Contains(item)).ToList() }, errors);
        }
        catch (JsonException exception)
        {
            return (new CollectionDefinition(), [$"{DefinitionFileName} could not be read: {exception.Message}"]);
        }
    }

    /// <summary>Adds or replaces an item in collection.json, keeping every other item as written.</summary>
    public void SaveItem(CollectionItem item)
    {
        var problems = item.Validate().ToList();
        if (problems.Count > 0)
            throw new InvalidOperationException(string.Join(" ", problems));

        Load();
        var definition = FileSystem.ReadJson(DefinitionFile, MultitoolJson.Default.CollectionDefinition) ?? new CollectionDefinition();
        var index = definition.Items.FindIndex(existing => existing.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
            definition.Items[index] = item;
        else
            definition.Items.Add(item);
        FileSystem.WriteJsonAtomic(DefinitionFile, definition, MultitoolJson.Default.CollectionDefinition);
    }

    /// <summary>Counts and sizes for the Collections page. Never creates the folder, so an unplugged key stays unplugged.</summary>
    public CollectionFolderSummary Summarize()
    {
        if (!IsAvailable)
            return new CollectionFolderSummary(false, 0, 0, 0, 0, 0, 0, null, []);

        var (definition, errors) = Load();
        var state = State();
        var collected = definition.Items.Count(item => Held(state, item) is not null);
        return new CollectionFolderSummary(true, definition.Items.Count, definition.Items.Count(item => item.Enabled), collected,
            SizeOf(LatestDirectory), SizeOf(ArchiveDirectory), definition.KeepArchived, state.UpdatedAt, errors);
    }

    /// <summary>How many superseded versions of each item stay in Archive. Fewer prunes on the next update.</summary>
    public void SetKeepArchived(int keep)
    {
        if (keep is < 0 or > 100)
            throw new InvalidOperationException("Keep between 0 and 100 earlier versions.");
        Load();
        var definition = FileSystem.ReadJson(DefinitionFile, MultitoolJson.Default.CollectionDefinition) ?? new CollectionDefinition();
        FileSystem.WriteJsonAtomic(DefinitionFile, definition with { KeepArchived = keep }, MultitoolJson.Default.CollectionDefinition);
    }

    public bool Contains(string itemName)
    {
        if (!IsAvailable)
            return false;
        var (definition, _) = Load();
        return definition.Items.Any(item => item.Name.Equals(itemName, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The item's current download, if this folder holds one.</summary>
    public CollectedFile? Held(string itemName) =>
        IsAvailable && State().Items.TryGetValue(itemName, out var held) && File.Exists(Path.Combine(LatestDirectory, held.FileName)) ? held : null;

    /// <summary>Stops collecting an item. Its file in Latest moves to Archive, so nothing collected is deleted.</summary>
    public bool RemoveItem(string itemName)
    {
        using var _ = AcquireLock();
        Load();
        var definition = FileSystem.ReadJson(DefinitionFile, MultitoolJson.Default.CollectionDefinition) ?? new CollectionDefinition();
        var removed = definition.Items.RemoveAll(item => item.Name.Equals(itemName, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed)
            FileSystem.WriteJsonAtomic(DefinitionFile, definition, MultitoolJson.Default.CollectionDefinition);

        var state = State();
        if (state.Items.Remove(itemName, out var held))
        {
            var latest = Path.Combine(LatestDirectory, held.FileName);
            if (File.Exists(latest))
            {
                var archive = Path.Combine(ArchiveDirectory, itemName, Safe(held.Version));
                Directory.CreateDirectory(archive);
                File.Move(latest, Path.Combine(archive, held.FileName), overwrite: true);
            }

            FileSystem.WriteJsonAtomic(StateFile, state, MultitoolJson.Default.CollectionState);
            WriteContents(definition);
        }

        return removed;
    }

    private static long SizeOf(string folder) =>
        Directory.Exists(folder) ? new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(file => file.Length) : 0;

    public CollectionState State() => FileSystem.ReadJson(StateFile, MultitoolJson.Default.CollectionState) ?? new CollectionState();

    /// <summary>What is held now, without contacting any source.</summary>
    public IReadOnlyList<CollectionItemStatus> Status()
    {
        var (definition, _) = Load();
        var state = State();
        return definition.Items.Select(item =>
        {
            var current = Held(state, item);
            var status = !item.Enabled ? CollectionItemState.Disabled : current is null ? CollectionItemState.NotCollected : CollectionItemState.Unchecked;
            return new CollectionItemStatus(item, current, null, status, null);
        }).ToList();
    }

    /// <summary>Asks every enabled item's source for its latest download.</summary>
    public async Task<IReadOnlyList<CollectionItemStatus>> CheckAsync(CancellationToken cancellationToken)
    {
        var (definition, _) = Load();
        var state = State();
        var results = new CollectionItemStatus[definition.Items.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, definition.Items.Count), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken }, async (index, token) =>
        {
            var item = definition.Items[index];
            results[index] = item.Enabled
                ? await ResolveAsync(item, Held(state, item), token).ConfigureAwait(false)
                : new CollectionItemStatus(item, Held(state, item), null, CollectionItemState.Disabled, null);
        }).ConfigureAwait(false);
        return results;
    }

    /// <summary>Brings every enabled item up to date: new downloads go to Latest and what they replace goes to Archive.</summary>
    public async Task<IReadOnlyList<CollectionItemStatus>> UpdateAsync(IProgress<string>? progress, CancellationToken cancellationToken)
    {
        using var _ = AcquireLock();
        var (definition, _) = Load();
        var results = new List<CollectionItemStatus>();
        foreach (var item in definition.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var state = State();
            var current = Held(state, item);
            if (!item.Enabled)
            {
                results.Add(new CollectionItemStatus(item, current, null, CollectionItemState.Disabled, null));
                continue;
            }

            progress?.Report($"Checking {item.Name}");
            var status = await ResolveAsync(item, current, cancellationToken).ConfigureAwait(false);
            if (status.State is CollectionItemState.UpdateAvailable or CollectionItemState.NotCollected && status.Latest is { } latest)
            {
                try
                {
                    progress?.Report($"Downloading {item.Name} {latest.Version}");
                    var collected = await CollectAsync(item, latest, definition.KeepArchived, cancellationToken).ConfigureAwait(false);
                    status = status with { Current = collected, State = CollectionItemState.Current };
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    status = status with { State = CollectionItemState.Failed, Problem = TransactionEngine.Describe(exception) };
                }
            }

            results.Add(status);
        }

        var finished = State();
        finished.UpdatedAt = DateTimeOffset.UtcNow;
        FileSystem.WriteJsonAtomic(StateFile, finished, MultitoolJson.Default.CollectionState);
        WriteContents(definition);
        return results;
    }

    private async Task<CollectionItemStatus> ResolveAsync(CollectionItem item, CollectedFile? current, CancellationToken cancellationToken)
    {
        try
        {
            var releases = await providers.For(item.Source).ListReleasesAsync(item.Source, item.Name, cancellationToken).ConfigureAwait(false);
            var latest = ReleaseSelector.SelectLatest(item, releases, runtime);
            if (latest is null)
                return new CollectionItemStatus(item, current, null, CollectionItemState.Failed, item.Asset is null ? "No download was found." : $"No release has a download matching {item.Asset}.");

            var state = current is null ? CollectionItemState.NotCollected
                : current.Version == latest.Version.ToString() ? CollectionItemState.Current
                : CollectionItemState.UpdateAvailable;
            return new CollectionItemStatus(item, current, latest, state, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return new CollectionItemStatus(item, current, null, CollectionItemState.Failed, TransactionEngine.Describe(exception));
        }
    }

    private async Task<CollectedFile> CollectAsync(CollectionItem item, ReleaseCandidate latest, int keepArchived, CancellationToken cancellationToken)
    {
        var provider = providers.For(item.Source);
        var published = await provider.ResolveDigestAsync(latest.Asset, cancellationToken).ConfigureAwait(false);
        var staging = Path.Combine(MetaDirectory, "downloads", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var download = Path.Combine(staging, latest.Asset.Name);
            var source = await provider.OpenAsync(latest.Asset, cancellationToken).ConfigureAwait(false);
            var sha256 = await VerifiedDownload.DownloadAsync(source, download, latest.Asset.Length, published, null, cancellationToken).ConfigureAwait(false);

            var state = State();
            var current = Held(state, item);
            var version = latest.Version.ToString();

            // The same bytes under a new version label (a page that re-dated an unchanged file) are not archived twice.
            if (current is not null && current.Sha256 == sha256 && File.Exists(Path.Combine(LatestDirectory, current.FileName)))
            {
                var relabelled = current with { Version = version, CollectedAt = DateTimeOffset.UtcNow };
                Save(state, item, relabelled);
                return relabelled;
            }

            if (current is not null && File.Exists(Path.Combine(LatestDirectory, current.FileName)))
            {
                var archive = Path.Combine(ArchiveDirectory, item.Name, Safe(current.Version));
                Directory.CreateDirectory(archive);
                File.Move(Path.Combine(LatestDirectory, current.FileName), Path.Combine(archive, current.FileName), overwrite: true);
            }

            var fileName = UniqueLatestName(state, item, item.LatestFileName(latest.Asset.Name, version));
            File.Move(download, Path.Combine(LatestDirectory, fileName), overwrite: true);

            var collected = new CollectedFile
            {
                Version = version,
                FileName = fileName,
                Sha256 = sha256,
                Length = new FileInfo(Path.Combine(LatestDirectory, fileName)).Length,
                Source = latest.Asset.DownloadUri.ToString(),
                DigestPublished = published is not null,
                CollectedAt = DateTimeOffset.UtcNow
            };
            Save(state, item, collected);
            Prune(item, keepArchived);
            return collected;
        }
        finally
        {
            FileSystem.TryDeleteDirectory(staging);
        }
    }

    /// <summary>Two items whose downloads share a name both stay in Latest: the later one is prefixed with its item name.</summary>
    private static string UniqueLatestName(CollectionState state, CollectionItem item, string fileName) =>
        state.Items.Any(other => !other.Key.Equals(item.Name, StringComparison.OrdinalIgnoreCase) && other.Value.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase))
            ? $"{item.Name} - {fileName}"
            : fileName;

    private void Prune(CollectionItem item, int keepArchived)
    {
        var folder = Path.Combine(ArchiveDirectory, item.Name);
        if (!Directory.Exists(folder))
            return;
        foreach (var stale in new DirectoryInfo(folder).GetDirectories().OrderByDescending(directory => directory.LastWriteTimeUtc).Skip(keepArchived))
            FileSystem.TryDeleteDirectory(stale.FullName);
    }

    private void Save(CollectionState state, CollectionItem item, CollectedFile collected)
    {
        state.Items[item.Name] = collected;
        FileSystem.WriteJsonAtomic(StateFile, state, MultitoolJson.Default.CollectionState);
    }

    private CollectedFile? Held(CollectionState state, CollectionItem item) =>
        state.Items.TryGetValue(item.Name, out var held) && File.Exists(Path.Combine(LatestDirectory, held.FileName)) ? held : null;

    /// <summary>A plain-text index beside Latest, readable on any PC the key is plugged into.</summary>
    private void WriteContents(CollectionDefinition definition)
    {
        var state = State();
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.InvariantCulture, $"Installer collection, updated {DateTimeOffset.Now:yyyy-MM-dd HH:mm} by Multitool.");
        text.AppendLine("Latest holds the newest download of each item; Archive holds the ones they replaced.");
        text.AppendLine();
        foreach (var item in definition.Items.Where(item => state.Items.ContainsKey(item.Name)))
        {
            var held = state.Items[item.Name];
            text.AppendLine(CultureInfo.InvariantCulture, $"{item.Name} {held.Version}");
            text.AppendLine(CultureInfo.InvariantCulture, $"  Latest\\{held.FileName}");
            text.AppendLine(CultureInfo.InvariantCulture, $"  SHA-256 {held.Sha256}{(held.DigestPublished ? " (matched the published checksum)" : " (computed on download)")}");
            text.AppendLine(CultureInfo.InvariantCulture, $"  From {held.Source}");
        }

        File.WriteAllText(Path.Combine(Root, "CONTENTS.txt"), text.ToString());
    }

    private OperationLockHandle AcquireLock()
    {
        Directory.CreateDirectory(MetaDirectory);
        try
        {
            return new OperationLockHandle(new FileStream(Path.Combine(MetaDirectory, "update.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose));
        }
        catch (IOException)
        {
            throw new InvalidOperationException("This collection is already being updated.");
        }
    }

    private static string Safe(string version) => RelativePath.IsSafeSegment(version) ? version : string.Concat(version.Select(character => char.IsLetterOrDigit(character) || character is '.' or '-' ? character : '_'));

    private sealed class OperationLockHandle(FileStream stream) : IDisposable
    {
        public void Dispose() => stream.Dispose();
    }
}
