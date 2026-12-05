using System.Text.RegularExpressions;

namespace Multitool.Engine;

/// <summary>
/// Removes what diagnostics must not carry: the user and machine names, full local paths, credentials,
/// and URL query strings. Known folders become their environment variable, so a report still says
/// where something lives without saying whose machine it is.
/// </summary>
public sealed partial class Redactor
{
    private readonly List<(string From, string To)> roots;
    private readonly string[] names;

    public Redactor(IReadOnlyDictionary<string, string> roots, IEnumerable<string> names)
    {
        // Longest first, so %LOCALAPPDATA% wins over %USERPROFILE% for a path under both. Each folder is
        // also matched as JSON writes it, with its backslashes doubled.
        this.roots = roots
            .Where(root => root.Key.Length > 3)
            .SelectMany(root => new[] { (root.Key, root.Value), (root.Key.Replace(@"\", @"\\", StringComparison.Ordinal), root.Value.Replace(@"\", @"\\", StringComparison.Ordinal)) })
            .Select(root => (Path.TrimEndingDirectorySeparator(root.Item1), root.Item2))
            .DistinctBy(root => root.Item1, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(root => root.Item1.Length)
            .ToList();
        this.names = names.Where(name => name.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>The current user's folders, user name, and machine name.</summary>
    public static Redactor ForCurrentUser(MultitoolPaths paths)
    {
        var roots = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path, string name)
        {
            if (!string.IsNullOrEmpty(path))
                roots.TryAdd(path, name);
        }

        Add(paths.DataRoot, "%MULTITOOL_DATA%");
        Add(paths.ProgramsRoot, "%MULTITOOL_PROGRAMS%");
        Add(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "%LOCALAPPDATA%");
        Add(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "%APPDATA%");
        Add(Path.TrimEndingDirectorySeparator(Path.GetTempPath()), "%TEMP%");
        Add(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "%USERPROFILE%");
        return new Redactor(roots, [Environment.UserName, Environment.MachineName]);
    }

    /// <summary>Redacts <paramref name="text"/>. Running it twice changes nothing more, which is the second pass an export relies on.</summary>
    public string Apply(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        foreach (var (from, to) in roots)
            text = text.Replace(from, to, StringComparison.OrdinalIgnoreCase);

        text = GitHubToken().Replace(text, "<token>");
        text = BearerToken().Replace(text, "Bearer <token>");
        text = SecretSetting().Replace(text, match => $"{match.Groups["key"].Value}{match.Groups["separator"].Value}<redacted>");
        text = UrlCredentials().Replace(text, "${scheme}://");
        text = UrlQuery().Replace(text, "${address}?<redacted>");

        // Any other absolute path keeps only its last part, which is enough to say which file it was.
        text = DrivePath().Replace(text, match => "<path>" + match.Groups["separator"].Value + match.Groups["leaf"].Value);
        text = SharePath().Replace(text, match => "<share>" + match.Groups["separator"].Value + match.Groups["leaf"].Value);

        foreach (var name in names)
            text = Regex.Replace(text, $@"(?<![A-Za-z0-9]){Regex.Escape(name)}(?![A-Za-z0-9])", "<name>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
        return text;
    }

    /// <summary>True when the text still holds the user or machine name; an export refuses to write such a file.</summary>
    public bool Leaks(string text) =>
        names.Any(name => Regex.IsMatch(text, $@"(?<![A-Za-z0-9]){Regex.Escape(name)}(?![A-Za-z0-9])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));

    [GeneratedRegex(@"\b(gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,})\b")]
    private static partial Regex GitHubToken();

    [GeneratedRegex(@"\bBearer\s+[A-Za-z0-9._~+/=-]{8,}", RegexOptions.IgnoreCase)]
    private static partial Regex BearerToken();

    [GeneratedRegex(@"(?<key>\b(?:password|passwd|secret|token|api[_-]?key|access[_-]?key)""?)(?<separator>\s*[:=]\s*""?)[^\s"",;}]+", RegexOptions.IgnoreCase)]
    private static partial Regex SecretSetting();

    [GeneratedRegex(@"(?<scheme>https?)://[^/\s:@""]+(:[^/\s@""]*)?@", RegexOptions.IgnoreCase)]
    private static partial Regex UrlCredentials();

    [GeneratedRegex(@"(?<address>https?://[^\s""?#]+)[?#][^\s""]*", RegexOptions.IgnoreCase)]
    private static partial Regex UrlQuery();

    // C:\folder\...\leaf, as written or as JSON escapes it.
    [GeneratedRegex(@"\b[A-Za-z]:(?<separator>\\\\|\\|/)(?:[^\\/:*?""<>|\r\n]+(?:\\\\|\\|/))*(?<leaf>[^\\/:*?""<>|\r\n]+)")]
    private static partial Regex DrivePath();

    // \\server\share\...\leaf, starting where a path can start, so a JSON-escaped "\\folder" inside a longer path is not mistaken for one.
    [GeneratedRegex(@"(?<![^\s""'(=:,\[])(?:\\\\\\\\|\\\\)(?!\\)[^\\/:*?""<>|\s]+(?<separator>\\\\|\\)(?:[^\\/:*?""<>|\r\n]+(?:\\\\|\\))*(?<leaf>[^\\/:*?""<>|\r\n]+)")]
    private static partial Regex SharePath();
}
