using System.Text.Json;
using Multitool.Core;

namespace Multitool.Engine;

public sealed class SettingsStore(MultitoolPaths paths)
{
    public MultitoolSettings Load()
    {
        try
        {
            return FileSystem.ReadJson(paths.SettingsFile, MultitoolJson.Default.MultitoolSettings) ?? new MultitoolSettings();
        }
        catch (JsonException)
        {
            return new MultitoolSettings();
        }
    }

    public void Save(MultitoolSettings settings) => FileSystem.WriteJsonAtomic(paths.SettingsFile, settings, MultitoolJson.Default.MultitoolSettings);
}

public sealed class RegistryStore(MultitoolPaths paths)
{
    public InstalledRegistry Load() =>
        FileSystem.ReadJson(paths.RegistryFile, MultitoolJson.Default.InstalledRegistry) ?? new InstalledRegistry();

    public InstalledRecord? Find(string id) => Load().Apps.FirstOrDefault(app => app.Id == id);

    public void Upsert(InstalledRecord record)
    {
        var registry = Load();
        registry.Apps.RemoveAll(app => app.Id == record.Id);
        registry.Apps.Add(record);
        registry.Apps.Sort((left, right) => string.CompareOrdinal(left.Id, right.Id));
        FileSystem.WriteJsonAtomic(paths.RegistryFile, registry, MultitoolJson.Default.InstalledRegistry);
    }

    public void Remove(string id)
    {
        var registry = Load();
        if (registry.Apps.RemoveAll(app => app.Id == id) > 0)
            FileSystem.WriteJsonAtomic(paths.RegistryFile, registry, MultitoolJson.Default.InstalledRegistry);
    }
}

public sealed class JournalStore(MultitoolPaths paths)
{
    public void Save(OperationJournal journal) =>
        FileSystem.WriteJsonAtomic(PathFor(journal.OperationId), journal, MultitoolJson.Default.OperationJournal);

    public IReadOnlyList<OperationJournal> LoadAll()
    {
        if (!Directory.Exists(paths.JournalDirectory))
            return [];

        var journals = new List<OperationJournal>();
        foreach (var file in Directory.EnumerateFiles(paths.JournalDirectory, "*.json"))
        {
            try
            {
                if (FileSystem.ReadJson(file, MultitoolJson.Default.OperationJournal) is { } journal)
                    journals.Add(journal);
            }
            catch (JsonException)
            {
                // A torn journal cannot exist because writes are atomic; anything unreadable is not ours.
            }
        }

        return journals.OrderByDescending(journal => journal.StartedAt).ToList();
    }

    private string PathFor(string operationId) => Path.Combine(paths.JournalDirectory, operationId + ".json");
}

/// <summary>A machine-local lock held while install directories or config change.</summary>
public sealed class OperationLock : IDisposable
{
    private readonly FileStream stream;

    private OperationLock(FileStream stream) => this.stream = stream;

    public static OperationLock Acquire(MultitoolPaths paths)
    {
        Directory.CreateDirectory(paths.DataRoot);
        try
        {
            return new OperationLock(new FileStream(paths.LockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose));
        }
        catch (IOException)
        {
            throw new InvalidOperationException("Another Multitool operation is already changing applications.");
        }
    }

    public void Dispose() => stream.Dispose();
}

public sealed class CatalogLoader(MultitoolPaths paths)
{
    /// <summary>Loads the built-in catalog, then lets the user's catalog add or replace entries.</summary>
    public (IReadOnlyList<CatalogEntry> Entries, IReadOnlyList<string> Errors) Load()
    {
        var errors = new List<string>();
        var entries = new Dictionary<string, CatalogEntry>(StringComparer.Ordinal);

        using (var stream = typeof(CatalogLoader).Assembly.GetManifestResourceStream("Multitool.Engine.catalog.json")!)
        {
            var builtIn = JsonSerializer.Deserialize(stream, MultitoolJson.Default.Catalog) ?? new Catalog();
            foreach (var entry in builtIn.Apps)
                entries[entry.Id] = entry with { Source = "built-in" };
        }

        try
        {
            var user = FileSystem.ReadJson(paths.UserCatalogFile, MultitoolJson.Default.Catalog);
            foreach (var entry in user?.Apps ?? [])
                entries[entry.Id] = entry with { Source = "user" };
        }
        catch (JsonException exception)
        {
            errors.Add($"The user catalog could not be read: {exception.Message}");
        }

        var valid = new List<CatalogEntry>();
        foreach (var entry in entries.Values)
        {
            var problems = entry.Validate();
            if (problems.Count == 0)
                valid.Add(entry);
            else
                errors.AddRange(problems);
        }

        return (valid.OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase).ToList(), errors);
    }

    /// <summary>Adds or replaces an entry in the user catalog, keeping every other entry as written.</summary>
    public void SaveUserEntry(CatalogEntry entry)
    {
        var problems = entry.Validate();
        if (problems.Count > 0)
            throw new InvalidOperationException(string.Join(" ", problems));

        var user = FileSystem.ReadJson(paths.UserCatalogFile, MultitoolJson.Default.Catalog) ?? new Catalog();
        user.Apps.RemoveAll(existing => existing.Id == entry.Id);
        user.Apps.Add(entry);
        FileSystem.WriteJsonAtomic(paths.UserCatalogFile, user, MultitoolJson.Default.Catalog);
    }

    public bool RemoveUserEntry(string id)
    {
        var user = FileSystem.ReadJson(paths.UserCatalogFile, MultitoolJson.Default.Catalog);
        if (user is null || user.Apps.RemoveAll(existing => existing.Id == id) == 0)
            return false;
        FileSystem.WriteJsonAtomic(paths.UserCatalogFile, user, MultitoolJson.Default.Catalog);
        return true;
    }
}
