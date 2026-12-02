namespace Multitool.Core;

/// <summary>
/// The definitions in an installer collection's <c>collection.json</c>. They live in the collection
/// folder itself, so a USB key carries what it collects and any Multitool can bring it up to date.
/// </summary>
public sealed record CollectionDefinition
{
    public int Schema { get; set; } = 1;

    /// <summary>How many superseded versions of each item stay in <c>Archive</c>.</summary>
    public int KeepArchived { get; set; } = 3;

    public List<CollectionItem> Items { get; set; } = [];

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (Schema != 1)
            errors.Add($"Unsupported collection schema {Schema}.");
        if (KeepArchived is < 0 or > 100)
            errors.Add("keepArchived must be between 0 and 100.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Items)
        {
            errors.AddRange(item.Validate());
            if (!names.Add(item.Name))
                errors.Add($"{item.Name}: the name is used more than once.");
        }

        return errors;
    }
}

/// <summary>One installer or download to keep current, such as the Sysinternals Suite or a graphics driver.</summary>
public sealed record CollectionItem
{
    /// <summary>The item's name; also its folder name under <c>Archive</c>.</summary>
    public string Name { get; set; } = "";

    public ProviderSpec Source { get; set; } = new();

    /// <summary>github: the release asset to collect, with <c>*</c>, <c>{version}</c>, <c>{tag}</c> and <c>{rid}</c>.</summary>
    public string? Asset { get; set; }

    /// <summary>Optional name for the file in <c>Latest</c>; tokens <c>{name}</c> and <c>{version}</c>. Defaults to the download's own name.</summary>
    public string? FileName { get; set; }

    public bool Enabled { get; set; } = true;

    /// <summary>Free text for whoever edits the file, such as which graphics card the ids are for.</summary>
    public string? Notes { get; set; }

    public IEnumerable<string> Validate()
    {
        if (!RelativePath.IsSafeSegment(Name))
            yield return $"Collection item '{Name}' needs a name that is a valid folder name.";
        foreach (var problem in Source.Problems(Name))
            yield return problem;
        if (Source.Kind == ProviderSpec.GitHub && string.IsNullOrWhiteSpace(Asset))
            yield return $"{Name}: GitHub items need an asset pattern, such as PowerToysUserSetup-*-x64.exe.";
        if (FileName is { } file && !RelativePath.IsSafeSegment(file.Replace("{name}", "n", StringComparison.Ordinal).Replace("{version}", "v", StringComparison.Ordinal)))
            yield return $"{Name}: fileName must be a plain file name.";
    }

    /// <summary>The release asset this item wants, for sources that publish several.</summary>
    public bool MatchesAsset(string assetName, ReleaseInfo release, string runtime)
    {
        if (Source.IsWeb || string.IsNullOrWhiteSpace(Asset))
            return true;

        var expected = Asset
            .Replace("{tag}", release.Tag, StringComparison.Ordinal)
            .Replace("{version}", release.Version.ToString(), StringComparison.Ordinal)
            .Replace("{rid}", runtime, StringComparison.Ordinal);
        return Glob.IsPattern(expected)
            ? Glob.Matches(expected, assetName)
            : string.Equals(expected, assetName, StringComparison.OrdinalIgnoreCase);
    }

    public string LatestFileName(string downloadName, string version) =>
        FileName is { Length: > 0 } pattern
            ? pattern.Replace("{name}", Name, StringComparison.Ordinal).Replace("{version}", version, StringComparison.Ordinal)
            : downloadName;
}

/// <summary>What a collection folder holds now, kept in <c>.multitool/state.json</c>.</summary>
public sealed record CollectionState
{
    public int Schema { get; set; } = 1;
    public Dictionary<string, CollectedFile> Items { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>When an update last finished.</summary>
    public DateTimeOffset? UpdatedAt { get; set; }
}

public sealed record CollectedFile
{
    public string Version { get; set; } = "";
    public string FileName { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Length { get; set; }
    public string Source { get; set; } = "";

    /// <summary>True when the source published a checksum that the download matched; false when Multitool only computed one.</summary>
    public bool DigestPublished { get; set; }

    public DateTimeOffset CollectedAt { get; set; }
}
