using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Multitool.Core;

public static class IndexItemKind
{
    /// <summary>A portable application Multitool installs, updates, and launches from the library.</summary>
    public const string App = "app";

    /// <summary>A setup program run once, such as a graphics driver. Multitool downloads and verifies it, then hands over.</summary>
    public const string Installer = "installer";
}

/// <summary>
/// An index: a JSON file of software anyone can publish, such as <c>indexes/apps.json</c> in a GitHub
/// repository. Like the catalog it is declarative configuration, never a script.
/// </summary>
public sealed record SoftwareIndex
{
    public int Schema { get; set; } = 1;
    public string Name { get; set; } = "";
    public string? Description { get; set; }

    /// <summary>The kind of every item that does not name its own: <c>app</c> or <c>installer</c>.</summary>
    public string Kind { get; set; } = IndexItemKind.App;

    public List<IndexItem> Items { get; set; } = [];

    /// <summary>Problems with the listing as a whole. Items are checked one by one, so one bad item does not hide the rest.</summary>
    public IEnumerable<string> Problems()
    {
        if (Schema != 1)
            yield return $"Unsupported index schema {Schema}.";
        if (string.IsNullOrWhiteSpace(Name))
            yield return "The index has no name.";
        if (Kind is not (IndexItemKind.App or IndexItemKind.Installer))
            yield return $"Index kind '{Kind}' must be '{IndexItemKind.App}' or '{IndexItemKind.Installer}'.";
    }

    /// <summary>The listing's valid items with their kind and index filled in, and the problems of the rest.</summary>
    public (IReadOnlyList<IndexItem> Items, IReadOnlyList<string> Problems) Resolve(string indexUrl)
    {
        var valid = new List<IndexItem>();
        var problems = new List<string>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in Items)
        {
            var resolved = item with { Kind = item.Kind ?? Kind, IndexName = Name, IndexUrl = indexUrl };
            var itemProblems = resolved.Validate().ToList();
            if (!ids.Add(item.Id))
                itemProblems.Add($"{item.Id}: the id is used more than once.");
            if (itemProblems.Count == 0)
                valid.Add(resolved);
            else
                problems.AddRange(itemProblems.Select(problem => $"{Name}: {problem}"));
        }

        return (valid, problems);
    }
}

/// <summary>One piece of software in an index.</summary>
public sealed partial record IndexItem
{
    /// <summary>Lower-case letters, digits, and dashes, such as <c>sysinternals-suite</c>. Unique within its listing.</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Publisher { get; set; }
    public string Summary { get; set; } = "";
    public string? Homepage { get; set; }
    public List<string> Tags { get; set; } = [];

    /// <summary><c>app</c> or <c>installer</c>; defaults to the listing's kind.</summary>
    public string? Kind { get; set; }

    public ProviderSpec Source { get; set; } = new();

    /// <summary>github: the release asset, with <c>*</c>, <c>{version}</c>, <c>{tag}</c>, and <c>{rid}</c>.</summary>
    public string? Asset { get; set; }

    /// <summary>Apps: the program to launch inside the download, found at any depth; <c>*</c> allowed.</summary>
    public string? Executable { get; set; }

    /// <summary>Apps: the program asks Windows for administrator rights when it starts.</summary>
    public bool Elevated { get; set; }

    /// <summary>Anything the user should know first, such as which graphics cards a driver is for.</summary>
    public string? Notes { get; set; }

    /// <summary>The listing's name; set when the listing is read.</summary>
    [JsonIgnore]
    public string IndexName { get; set; } = "";

    /// <summary>Where the listing came from; set when the listing is read.</summary>
    [JsonIgnore]
    public string IndexUrl { get; set; } = "";

    [JsonIgnore]
    public bool IsInstaller => Kind == IndexItemKind.Installer;

    /// <summary>The library id an app gets when it is installed from an index, such as <c>index.sysinternals-suite</c>.</summary>
    [JsonIgnore]
    public string CatalogId => "index." + Id;

    [GeneratedRegex("^[a-z0-9][a-z0-9-]*$")]
    private static partial Regex IdPattern();

    public IEnumerable<string> Validate()
    {
        if (Id.Length > 60 || !IdPattern().IsMatch(Id))
            yield return $"Index item id '{Id}' must be lower-case letters, digits, and dashes.";
        if (!RelativePath.IsSafeSegment(Name))
            yield return $"{Id}: the name must also be a valid folder name.";
        if (Kind is not (IndexItemKind.App or IndexItemKind.Installer))
            yield return $"{Id}: kind '{Kind}' must be '{IndexItemKind.App}' or '{IndexItemKind.Installer}'.";
        if (Homepage is not null && (!Uri.TryCreate(Homepage, UriKind.Absolute, out var homepage) || homepage.Scheme != Uri.UriSchemeHttps))
            yield return $"{Id}: the homepage must be an https address.";
        foreach (var problem in ToCollectionItem().Validate())
            yield return problem;

        if (Kind == IndexItemKind.App)
        {
            if (string.IsNullOrWhiteSpace(Executable))
                yield return $"{Id}: apps need an executable to launch.";
            else
                foreach (var problem in ToCatalogEntry().Validate())
                    yield return problem;
        }
    }

    /// <summary>Whether every word of <paramref name="query"/> appears in the name, publisher, summary, tags, or id.</summary>
    public bool Matches(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;

        var text = string.Join(' ', [Id, Name, Publisher ?? "", Summary, .. Tags]);
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .All(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The library entry for an app. The user chose it from an index, so it is adopted.</summary>
    public CatalogEntry ToCatalogEntry()
    {
        var entry = new CatalogEntry
        {
            Id = CatalogId,
            Name = Name,
            Summary = Summary,
            Provider = Source,
            Executable = Executable ?? "{name}.exe",
            Elevated = Elevated,
            Adopted = true
        };

        // Web sources name their own download, so only GitHub-style sources need an artifact pattern.
        if (Asset is not null)
            entry.Artifact = Asset;
        return entry;
    }

    public CollectionItem ToCollectionItem() => new()
    {
        Name = Name,
        Source = Source,
        Asset = Asset,
        Notes = Notes
    };
}
