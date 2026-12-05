using Multitool.Core;

namespace Multitool.Engine;

/// <summary>One Start menu shortcut, as the Windows host writes it.</summary>
public sealed record ShortcutSpec(string Path, string Target, string WorkingDirectory, string Description);

/// <summary>Writes and removes <c>.lnk</c> files. The Windows host implements it with the shell's own link object.</summary>
public interface IShortcutStore
{
    bool Exists(string path);

    void Write(ShortcutSpec shortcut);

    void Delete(string path);
}

/// <summary>Used where shortcuts are not supported; nothing is ever written.</summary>
public sealed class NoShortcutStore : IShortcutStore
{
    public bool Exists(string path) => false;

    public void Write(ShortcutSpec shortcut) =>
        throw new PlatformNotSupportedException("Start menu shortcuts are not supported on this platform.");

    public void Delete(string path)
    {
    }
}

/// <summary>Something that should have a Start menu shortcut: an installed application, or Multitool itself.</summary>
public sealed record ShortcutTarget(string Key, string Name, string Executable, string Description);

/// <summary>
/// Keeps a Start menu shortcut for each installed application, pointing straight at its active version.
/// Every install, update, rollback, and uninstall rewrites them, as does every start, so a shortcut
/// never points at a version Multitool has removed. Only shortcuts Multitool made are ever changed.
/// </summary>
public sealed class StartMenuShortcuts(IShortcutStore store, MultitoolPaths paths)
{
    public const string MultitoolKey = "multitool";

    private string RecordFile => Path.Combine(paths.DataRoot, "shortcuts.json");

    /// <summary>The shortcut Multitool made for <paramref name="key"/>, if it has one.</summary>
    public string? PathFor(string key) => Load().Shortcuts.TryGetValue(key, out var owned) ? owned.Path : null;

    /// <summary>Makes the Start menu match <paramref name="wanted"/>. Returns problems worth showing, such as a name already taken.</summary>
    public IReadOnlyList<string> Refresh(IReadOnlyList<ShortcutTarget> wanted)
    {
        var record = Load();
        var problems = new List<string>();
        var keys = wanted.Select(target => target.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var (key, owned) in record.Shortcuts.ToList())
        {
            if (keys.Contains(key))
                continue;
            Remove(owned.Path, problems);
            record.Shortcuts.Remove(key);
        }

        foreach (var target in wanted)
        {
            record.Shortcuts.TryGetValue(target.Key, out var owned);
            if (owned is not null && owned.Target.Equals(target.Executable, StringComparison.OrdinalIgnoreCase) && store.Exists(owned.Path))
                continue;

            var path = owned?.Path ?? FreePath(target.Name);
            if (path is null)
            {
                problems.Add($"The Start menu already has shortcuts named {target.Name}, so Multitool left them alone.");
                continue;
            }

            try
            {
                store.Write(new ShortcutSpec(path, target.Executable, Path.GetDirectoryName(target.Executable)!, target.Description));
                record.Shortcuts[target.Key] = new OwnedShortcut(path, target.Executable);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
            {
                problems.Add($"The Start menu shortcut for {target.Name} could not be written.");
            }
        }

        FileSystem.WriteJsonAtomic(RecordFile, record, MultitoolJson.Default.ShortcutRecord);
        return problems;
    }

    /// <summary>A file name nobody else is using: the application's name, or the name marked as Multitool's.</summary>
    private string? FreePath(string name)
    {
        var safe = string.Concat(name.Select(character => Path.GetInvalidFileNameChars().Contains(character) ? '_' : character)).Trim().TrimEnd('.');
        if (safe.Length == 0)
            safe = "Application";

        foreach (var candidate in new[] { safe, $"{safe} (Multitool)" })
        {
            var path = Path.Combine(paths.StartMenuDirectory, candidate + ".lnk");
            if (!store.Exists(path))
                return path;
        }

        return null;
    }

    private void Remove(string path, List<string> problems)
    {
        try
        {
            store.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            problems.Add($"{Path.GetFileNameWithoutExtension(path)} could not be removed from the Start menu.");
        }
    }

    private ShortcutRecord Load()
    {
        try
        {
            var record = FileSystem.ReadJson(RecordFile, MultitoolJson.Default.ShortcutRecord) ?? new ShortcutRecord();

            // Comparison is not serialised; give a loaded record the same case-insensitive keys a new one has.
            return record with { Shortcuts = new Dictionary<string, OwnedShortcut>(record.Shortcuts, StringComparer.OrdinalIgnoreCase) };
        }
        catch (System.Text.Json.JsonException)
        {
            return new ShortcutRecord();
        }
    }
}
