namespace Multitool.Engine;

/// <summary>Per-user sign-in entries. The Windows host stores them in the current user's Run key.</summary>
public interface IStartupRegistry
{
    /// <summary>The command of an enabled entry, or null when it is absent or disabled in Task Manager.</summary>
    string? Read(string name);

    void Write(string name, string command);

    void Remove(string name);
}

/// <summary>Used where sign-in entries are not supported; nothing is ever enabled.</summary>
public sealed class NoStartupRegistry : IStartupRegistry
{
    public string? Read(string name) => null;

    public void Write(string name, string command) =>
        throw new PlatformNotSupportedException("Starting at sign-in is not supported on this platform.");

    public void Remove(string name)
    {
    }
}

/// <summary>
/// Owns Multitool's sign-in entries. Applications start through <c>Multitool --launch &lt;id&gt;</c> rather than
/// their own path, because the active version directory changes with every update and rollback.
/// </summary>
public sealed class StartupEntries(IStartupRegistry registry, string launcher, IReadOnlyList<string> launcherArguments)
{
    public const string MultitoolKey = "multitool";
    private const string Prefix = "Multitool";

    public bool IsEnabled(string key) => registry.Read(NameFor(key)) is not null;

    public void Set(string key, bool enabled)
    {
        if (enabled)
            registry.Write(NameFor(key), CommandFor(key));
        else
            registry.Remove(NameFor(key));
    }

    /// <summary>Rewrites enabled entries whose command no longer matches, for example after Multitool has moved.</summary>
    public void Refresh(IEnumerable<string> keys)
    {
        foreach (var key in keys)
        {
            if (registry.Read(NameFor(key)) is { } command && command != CommandFor(key))
                registry.Write(NameFor(key), CommandFor(key));
        }
    }

    public string CommandFor(string key)
    {
        var arguments = new List<string>();
        if (key != MultitoolKey)
            arguments.AddRange(["--launch", key]);
        arguments.Add("--minimized");
        arguments.AddRange(launcherArguments);
        return string.Join(' ', [Quote(launcher), .. arguments.Select(Quote)]);
    }

    private static string NameFor(string key) => key == MultitoolKey ? Prefix : $"{Prefix} {key}";

    private static string Quote(string value) =>
        value.Length > 0 && !value.Any(character => char.IsWhiteSpace(character) || character == '"')
            ? value
            : $"\"{value.Replace("\"", "\\\"", StringComparison.Ordinal)}\"";
}
