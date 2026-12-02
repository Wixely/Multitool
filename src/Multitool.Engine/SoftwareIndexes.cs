using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Multitool.Core;

namespace Multitool.Engine;

/// <summary>One index as last read: from its address, from the local copy, or from the copy built into Multitool.</summary>
public sealed record IndexSource(string Url, SoftwareIndex? Listing, IReadOnlyList<IndexItem> Items, IReadOnlyList<string> Problems, string Origin)
{
    public bool IsDefault => SoftwareIndexes.Defaults.Contains(Url);
    public string Name => Listing?.Name is { Length: > 0 } name ? name : SoftwareIndexes.Describe(Url);
}

/// <summary>
/// The indexes Multitool searches. The Wixely listings ship inside Multitool and are refreshed from
/// the repository; anyone can publish another, and the user adds it by its GitHub address.
/// </summary>
public sealed partial class SoftwareIndexes(MultitoolPaths paths, HttpClient? http)
{
    public const string Repository = "https://raw.githubusercontent.com/Wixely/Multitool/main/indexes/";
    private const int ListingLimit = 2 * 1024 * 1024;

    public static readonly IReadOnlyList<string> Defaults = [Repository + "apps.json", Repository + "installers.json"];

    /// <summary>The listings a repository publishes when it is added as owner/name.</summary>
    public static readonly IReadOnlyList<string> ConventionalFiles = ["indexes/apps.json", "indexes/installers.json"];

    private readonly SettingsStore settings = new(paths);

    private string CacheDirectory => Path.Combine(paths.DataRoot, "indexes");

    public IReadOnlyList<string> Urls() => settings.Load().Indexes ?? [.. Defaults];

    /// <summary>The listings as last fetched, without touching the network.</summary>
    public IReadOnlyList<IndexSource> Cached() => Urls().Select(url => FromCopy(url, problem: null)).ToList();

    /// <summary>Fetches every listing, keeping the last good copy of any that cannot be reached.</summary>
    public async Task<IReadOnlyList<IndexSource>> RefreshAsync(CancellationToken cancellationToken)
    {
        var urls = Urls();
        var results = new IndexSource[urls.Count];
        await Parallel.ForEachAsync(Enumerable.Range(0, urls.Count), cancellationToken, async (index, token) =>
        {
            var url = urls[index];
            try
            {
                var (listing, json) = await FetchAsync(url, token).ConfigureAwait(false);
                Directory.CreateDirectory(CacheDirectory);
                FileSystem.WriteAllTextAtomic(CacheFile(url), json);
                results[index] = Source(url, listing, "fetched");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                results[index] = FromCopy(url, Problem(exception));
            }
        }).ConfigureAwait(false);
        return results;
    }

    /// <summary>
    /// Adds the listings at <paramref name="text"/>: a GitHub file address, a raw https address, or a repository
    /// as owner/name, which adds whichever of <see cref="ConventionalFiles"/> it publishes. Returns the added addresses.
    /// </summary>
    public async Task<IReadOnlyList<string>> AddAsync(string text, CancellationToken cancellationToken)
    {
        var candidates = Normalize(text);
        if (candidates.Count == 0)
            throw new InvalidOperationException("Enter an index file's https address, its GitHub address, or a repository as owner/name.");

        var added = new List<string>();
        var problems = new List<string>();
        foreach (var url in candidates)
        {
            try
            {
                var (_, json) = await FetchAsync(url, cancellationToken).ConfigureAwait(false);
                Directory.CreateDirectory(CacheDirectory);
                FileSystem.WriteAllTextAtomic(CacheFile(url), json);
                added.Add(url);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                problems.Add(Problem(exception));
            }
        }

        if (added.Count == 0)
            throw new InvalidOperationException(problems.Count == 1 ? problems[0] : $"No index was found at {text.Trim()}.");

        var current = Urls().ToList();
        current.AddRange(added.Where(url => !current.Contains(url)));
        settings.Save(settings.Load() with { Indexes = current });
        return added;
    }

    public void Remove(string url)
    {
        var current = Urls().ToList();
        if (current.Remove(url))
            settings.Save(settings.Load() with { Indexes = current });
        if (File.Exists(CacheFile(url)))
            File.Delete(CacheFile(url));
    }

    /// <summary>Puts the default Wixely listings back, keeping any the user added.</summary>
    public void RestoreDefaults()
    {
        var current = Urls().ToList();
        settings.Save(settings.Load() with { Indexes = [.. Defaults.Where(url => !current.Contains(url)), .. current] });
    }

    [GeneratedRegex(@"^https://github\.com/(?<owner>[A-Za-z0-9._-]+)/(?<repo>[A-Za-z0-9._-]+)/(?:blob|raw)/(?<path>.+)$", RegexOptions.IgnoreCase)]
    private static partial Regex GitHubFile();

    /// <summary>Turns what the user typed into the listing addresses to fetch.</summary>
    public static IReadOnlyList<string> Normalize(string? text)
    {
        var value = text?.Trim() ?? "";
        if (value.Length == 0)
            return [];

        if (GitHubFile().Match(value) is { Success: true } file)
            return [$"https://raw.githubusercontent.com/{file.Groups["owner"].Value}/{file.Groups["repo"].Value}/{file.Groups["path"].Value}"];

        if (Uri.TryCreate(value, UriKind.Absolute, out var address) && address.Scheme == Uri.UriSchemeHttps &&
            !address.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            return [address.ToString()];

        // A repository: HEAD follows its default branch.
        if (GitHubDetector.TryParse(value, out var owner, out var repository))
            return ConventionalFiles.Select(path => $"https://raw.githubusercontent.com/{owner}/{repository}/HEAD/{path}").ToList();

        return [];
    }

    /// <summary>A short label for an address, such as Wixely/Multitool indexes/apps.json.</summary>
    public static string Describe(string url) => DescribeAddress(url);

    /// <summary>The page to read an index on: its GitHub file page for raw GitHub addresses, otherwise the address itself.</summary>
    public static string ViewAddress(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out var address) && address.Host.Equals("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase))
        {
            var parts = address.AbsolutePath.Trim('/').Split('/');
            if (parts.Length >= 4)
                return $"https://github.com/{parts[0]}/{parts[1]}/blob/{parts[2]}/{string.Join('/', parts[3..])}";
        }

        return url;
    }

    private static string DescribeAddress(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address))
            return url;
        if (address.Host.Equals("raw.githubusercontent.com", StringComparison.OrdinalIgnoreCase))
        {
            var parts = address.AbsolutePath.Trim('/').Split('/');
            if (parts.Length >= 4)
                return $"{parts[0]}/{parts[1]} {string.Join('/', parts[3..])}";
        }

        return address.Host + address.AbsolutePath;
    }

    private async Task<(SoftwareIndex Listing, string Json)> FetchAsync(string url, CancellationToken cancellationToken)
    {
        if (http is null)
            throw new ProviderException("Multitool is offline.");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme != Uri.UriSchemeHttps)
            throw new ProviderException($"{url} is not an https address.");

        using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new ProviderException($"{Describe(url)}: {address.Host} answered {(int)response.StatusCode}.");

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[ListingLimit + 1];
        var length = await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        if (length > ListingLimit)
            throw new ProviderException($"{Describe(url)} is larger than an index may be.");

        var json = Encoding.UTF8.GetString(buffer, 0, length);
        var listing = Parse(json, url);
        return (listing, json);
    }

    private static SoftwareIndex Parse(string json, string url)
    {
        SoftwareIndex? listing;
        try
        {
            listing = JsonSerializer.Deserialize(json, MultitoolJson.Default.SoftwareIndex);
        }
        catch (JsonException exception)
        {
            throw new ProviderException($"{Describe(url)} is not an index: {exception.Message}");
        }

        if (listing is null)
            throw new ProviderException($"{Describe(url)} is not an index.");
        if (listing.Problems().FirstOrDefault() is { } problem)
            throw new ProviderException($"{Describe(url)}: {problem}");
        return listing;
    }

    private IndexSource FromCopy(string url, string? problem)
    {
        var problems = problem is null ? new List<string>() : [problem];
        try
        {
            if (File.Exists(CacheFile(url)))
                return Source(url, Parse(File.ReadAllText(CacheFile(url)), url), "saved copy", problems);
            if (BuiltIn(url) is { } json)
                return Source(url, Parse(json, url), "built in", problems);
        }
        catch (ProviderException exception)
        {
            problems.Add(exception.Message);
        }

        if (problems.Count == 0)
            problems.Add($"{Describe(url)} has not been fetched yet.");
        return new IndexSource(url, null, [], problems, "unavailable");
    }

    private static IndexSource Source(string url, SoftwareIndex listing, string origin, IReadOnlyList<string>? earlier = null)
    {
        var (items, problems) = listing.Resolve(url);
        return new IndexSource(url, listing, items, [.. earlier ?? [], .. problems], origin);
    }

    /// <summary>The copy of a default listing compiled into Multitool from the repository's indexes folder.</summary>
    private static string? BuiltIn(string url)
    {
        if (!Defaults.Contains(url))
            return null;
        using var stream = typeof(SoftwareIndexes).Assembly.GetManifestResourceStream("Multitool.Engine.indexes." + url[Repository.Length..]);
        if (stream is null)
            return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private string CacheFile(string url) =>
        Path.Combine(CacheDirectory, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url)))[..16] + ".json");

    private static string Problem(Exception exception) => exception switch
    {
        ProviderException or InvalidOperationException => exception.Message,
        HttpRequestException => "The index could not be reached.",
        TaskCanceledException => "The index did not answer in time.",
        _ => exception.Message
    };
}
