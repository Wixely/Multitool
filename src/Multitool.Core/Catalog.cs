using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Multitool.Core;

public enum ReleaseChannel
{
    Stable,
    Prerelease
}

/// <summary>
/// Where the latest release comes from. This is Multitool's configuration layer: declarative, never a
/// script. Providers supply metadata and bytes only; every trust decision stays in the engine.
/// </summary>
public sealed record ProviderSpec
{
    /// <summary>GitHub Releases: <see cref="Owner"/>/<see cref="Repository"/>, with the asset chosen by a pattern.</summary>
    public const string GitHub = "github";

    /// <summary>A folder holding <c>releases.json</c>; for development and tests.</summary>
    public const string Local = "local";

    /// <summary>A fixed download link, such as <c>https://download.sysinternals.com/files/SysinternalsSuite.zip</c>.</summary>
    public const string Url = "url";

    /// <summary>A web page: <see cref="Select"/> (a CSS selector) finds the download link on <see cref="Address"/>.</summary>
    public const string Html = "html";

    /// <summary>A JSON API: <see cref="DownloadPath"/> and <see cref="VersionPath"/> pick values out of the response.</summary>
    public const string Json = "json";

    public string Kind { get; set; } = GitHub;
    public string? Owner { get; set; }
    public string? Repository { get; set; }

    /// <summary>The local provider's folder.</summary>
    public string? Path { get; set; }

    /// <summary>The download link (url), the page (html), or the endpoint (json).</summary>
    [JsonPropertyName("url")]
    public string? Address { get; set; }

    /// <summary>html: the CSS selector for candidate elements. Defaults to every link.</summary>
    public string? Select { get; set; }

    /// <summary>html: the attribute holding the download link. Defaults to <c>href</c>.</summary>
    public string? Attribute { get; set; }

    /// <summary>html: a regular expression the absolute download link must match; the first match wins.</summary>
    public string? Match { get; set; }

    /// <summary>
    /// A regular expression with a <c>version</c> group, tried on the download link and then on the link's
    /// text. Without one, the server's Last-Modified date becomes the version, such as <c>2026.11.5</c>.
    /// </summary>
    public string? Version { get; set; }

    /// <summary>json: the path to the download link, such as <c>IDS[0].downloadInfo.DownloadURL</c>.</summary>
    public string? DownloadPath { get; set; }

    /// <summary>json: the path to the version, such as <c>IDS[0].downloadInfo.Version</c>.</summary>
    public string? VersionPath { get; set; }

    [JsonIgnore]
    public bool IsWeb => Kind is Url or Html or Json;

    public string Describe() => Kind switch
    {
        GitHub => $"GitHub {Owner}/{Repository}",
        Local => "Local release folder",
        Url or Html or Json when Uri.TryCreate(Address, UriKind.Absolute, out var uri) => uri.Host,
        _ => Kind
    };

    /// <summary>Problems with this source, each prefixed with <paramref name="label"/>.</summary>
    public IEnumerable<string> Problems(string label)
    {
        switch (Kind)
        {
            case GitHub when !IsGitHubName(Owner) || !IsGitHubName(Repository):
                yield return $"{label}: GitHub sources need an owner and repository.";
                break;
            case Local when string.IsNullOrWhiteSpace(Path) || !System.IO.Path.IsPathFullyQualified(Path):
                yield return $"{label}: local sources need an absolute folder path.";
                break;
            case Url or Html or Json when !Uri.TryCreate(Address, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps:
                yield return $"{label}: {Kind} sources need an https url.";
                break;
            case Json when string.IsNullOrWhiteSpace(DownloadPath):
                yield return $"{label}: json sources need a downloadPath.";
                break;
            case not (GitHub or Local or Url or Html or Json):
                yield return $"{label}: unknown source kind '{Kind}'.";
                break;
        }

        foreach (var (name, pattern) in new[] { ("match", Match), ("version", Version) })
        {
            if (pattern is null)
                continue;
            string? problem = null;
            try
            {
                var regex = new Regex(pattern, RegexOptions.None, TimeSpan.FromSeconds(1));
                if (name == "version" && !regex.GetGroupNames().Contains("version"))
                    problem = $"{label}: the version pattern needs a (?<version>...) group.";
            }
            catch (ArgumentException)
            {
                problem = $"{label}: the {name} pattern is not a valid regular expression.";
            }

            if (problem is not null)
                yield return problem;
        }
    }

    public static bool IsGitHubName(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 100 &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.') &&
        value is not ("." or "..");
}

/// <summary>File-name patterns: <c>*</c> matches any run of characters and <c>?</c> one character, ignoring case.</summary>
public static class Glob
{
    public static bool IsPattern(string value) => value.Contains('*') || value.Contains('?');

    public static bool Matches(string pattern, string name) =>
        Regex.IsMatch(name, "^" + Regex.Escape(pattern).Replace(@"\*", ".*", StringComparison.Ordinal).Replace(@"\?", ".", StringComparison.Ordinal) + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
}

/// <summary>How an application is put out of the way when it starts at sign-in.</summary>
public static class MinimizeMode
{
    /// <summary>Minimise the main window to the taskbar.</summary>
    public const string Taskbar = "taskbar";

    /// <summary>Hide the main window; the application's tray icon brings it back.</summary>
    public const string Tray = "tray";
}

public static class HealthMode
{
    /// <summary>No check after the switch.</summary>
    public const string None = "none";

    /// <summary>The restarted application must still be running when the timeout ends.</summary>
    public const string Process = "process";

    /// <summary>A loopback URL must answer 2xx before the timeout ends.</summary>
    public const string Http = "http";
}

public sealed record HealthPolicy
{
    public string Mode { get; set; } = HealthMode.Process;
    public string? Url { get; set; }
    public int TimeoutSeconds { get; set; } = 8;
}

/// <summary>
/// Everything Multitool knows about one application. Applications ship no descriptor of their own:
/// identity, packaging, processes, configuration, and health are declared here, as MCPHub does for its servers.
/// </summary>
public sealed partial record CatalogEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Summary { get; set; } = "";
    public ProviderSpec Provider { get; set; } = new();
    public ReleaseChannel Channel { get; set; } = ReleaseChannel.Stable;

    /// <summary>
    /// The release asset file name. Tokens: <c>{name}</c>, <c>{tag}</c> (as published, e.g. v1.2.0),
    /// <c>{version}</c> (without a leading v), <c>{rid}</c> (win-x64), <c>{os}</c> (win), <c>{arch}</c> (x64).
    /// A <c>.zip</c> is extracted; a bare <c>.exe</c> is installed as <see cref="Executable"/>.
    /// </summary>
    public string Artifact { get; set; } = "{name}-{rid}-{tag}.zip";

    /// <summary>The executable inside the package, found at any depth, or the name a bare .exe is installed as. Same tokens.</summary>
    public string Executable { get; set; } = "{name}.exe";

    /// <summary>Image names of the application's processes. Defaults to the executable's name.</summary>
    public List<string> ProcessNames { get; set; } = [];

    /// <summary>
    /// Arguments that make the installed executable ask its running instance to quit, such as
    /// <c>--exit</c>. Tray applications hide instead of closing, so this is tried before the window is asked to close.
    /// </summary>
    public List<string> ExitArguments { get; set; } = [];

    /// <summary>The application runs as administrator. Multitool cannot see, close, or restart it; opening it shows the Windows elevation prompt.</summary>
    public bool Elevated { get; set; }

    /// <summary>
    /// How the application is minimised when it starts at sign-in: <c>taskbar</c>, or <c>tray</c> for
    /// applications whose tray icon restores a hidden window.
    /// </summary>
    public string StartMinimized { get; set; } = MinimizeMode.Taskbar;

    /// <summary>Settings files beside the executable, carried into each new version. JSON files are merged with the new defaults.</summary>
    public List<string> ConfigFiles { get; set; } = [];

    /// <summary>Settings files or folders outside the install directory, such as <c>local-app-data:Shade/settings.json</c>. Backed up and restored on rollback.</summary>
    public List<string> ConfigLocations { get; set; } = [];

    public HealthPolicy Health { get; set; } = new();

    /// <summary>Folder name under the Wixely programs root.</summary>
    public string? InstallFolder { get; set; }

    /// <summary>False until clean install, update, rollback, and config retention have been checked on Windows.</summary>
    public bool Adopted { get; set; }

    /// <summary>Set by the loader: "built-in" or "user".</summary>
    [JsonIgnore]
    public string Source { get; set; } = "built-in";

    [JsonIgnore]
    public string Folder => string.IsNullOrWhiteSpace(InstallFolder) ? Name : InstallFolder;

    [JsonIgnore]
    public bool IsExecutableArtifact => Artifact.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    public string ArtifactNameFor(ReleaseInfo release, string runtime) => Expand(Artifact, release, runtime);

    /// <summary>Whether a release asset is this entry's artifact. Patterns may use <c>*</c> where names carry extra version parts.</summary>
    public bool MatchesArtifact(string assetName, ReleaseInfo release, string runtime)
    {
        var expected = ArtifactNameFor(release, runtime);
        return Glob.IsPattern(expected)
            ? Glob.Matches(expected, assetName)
            : string.Equals(expected, assetName, StringComparison.OrdinalIgnoreCase);
    }

    public string ExecutableFor(ReleaseInfo release, string runtime) => Expand(Executable, release, runtime);

    /// <summary>The process names to look for, given the executable actually installed.</summary>
    public List<string> ProcessNamesFor(string executable) =>
        ProcessNames.Count > 0 ? [.. ProcessNames] : [System.IO.Path.GetFileNameWithoutExtension(executable.Split('/')[^1])];

    private string Expand(string pattern, ReleaseInfo release, string runtime)
    {
        var separator = runtime.IndexOf('-');
        return pattern
            .Replace("{name}", Name, StringComparison.Ordinal)
            .Replace("{tag}", release.Tag, StringComparison.Ordinal)
            .Replace("{version}", release.Version.ToString(), StringComparison.Ordinal)
            .Replace("{rid}", runtime, StringComparison.Ordinal)
            .Replace("{os}", separator > 0 ? runtime[..separator] : runtime, StringComparison.Ordinal)
            .Replace("{arch}", separator > 0 ? runtime[(separator + 1)..] : runtime, StringComparison.Ordinal);
    }

    [GeneratedRegex("^[a-z0-9]+(\\.[a-z0-9][a-z0-9-]*)+$")]
    private static partial Regex IdPattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]*$")]
    private static partial Regex ProcessNamePattern();

    [GeneratedRegex("^-{1,2}[A-Za-z0-9][A-Za-z0-9-]*$")]
    private static partial Regex ArgumentPattern();

    public static bool IsValidId(string? id) => id is not null && id.Length <= 100 && IdPattern().IsMatch(id);

    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (!IsValidId(Id))
            errors.Add($"Catalog id '{Id}' is not a valid application id.");
        if (string.IsNullOrWhiteSpace(Name))
            errors.Add($"{Id}: a name is required.");
        if (!RelativePath.IsSafeSegment(Folder))
            errors.Add($"{Id}: the install folder must be a single safe folder name.");

        var sample = new ReleaseInfo("v1.0.0", ReleaseVersion.Parse("1.0.0"), false, []);

        // Web sources name their own download; the artifact pattern only chooses among a release's assets.
        if (!Provider.IsWeb)
        {
            if (!(Artifact.Contains("{version}", StringComparison.Ordinal) || Artifact.Contains("{tag}", StringComparison.Ordinal) || Glob.IsPattern(Artifact)) ||
                !RelativePath.IsSafeSegment(WithoutWildcards(ArtifactNameFor(sample, "win-x64"))))
                errors.Add($"{Id}: the artifact must be a file name containing {{version}}, {{tag}}, or a * wildcard.");
            if (!Artifact.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) && !IsExecutableArtifact)
                errors.Add($"{Id}: the artifact must be a .zip or .exe.");
        }

        var executable = WithoutWildcards(ExecutableFor(sample, "win-x64"));
        if (!RelativePath.IsSafe(executable) || !executable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || (IsExecutableArtifact && executable.Contains('/')))
            errors.Add($"{Id}: the executable must be a relative .exe path or pattern (a plain file name for .exe artifacts).");

        foreach (var argument in ExitArguments.Where(argument => !ArgumentPattern().IsMatch(argument)))
            errors.Add($"{Id}: exit argument '{argument}' must be a plain option such as --exit.");

        if (StartMinimized is not (MinimizeMode.Taskbar or MinimizeMode.Tray))
            errors.Add($"{Id}: startMinimized must be '{MinimizeMode.Taskbar}' or '{MinimizeMode.Tray}'.");

        foreach (var name in ProcessNames.Where(name => !ProcessNamePattern().IsMatch(name) || name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)))
            errors.Add($"{Id}: process name '{name}' must be a bare image name without .exe.");

        foreach (var file in ConfigFiles.Where(file => !RelativePath.IsSafe(file)))
            errors.Add($"{Id}: config file '{file}' must be a relative path inside the install folder.");

        foreach (var location in ConfigLocations.Where(location => !NamedLocation.TryParse(location, out _)))
            errors.Add($"{Id}: config location '{location}' must use a named root and a contained relative path.");

        if (Health.Mode is not (HealthMode.None or HealthMode.Process or HealthMode.Http))
            errors.Add($"{Id}: unknown health mode '{Health.Mode}'.");
        if (Health.TimeoutSeconds is < 1 or > 300)
            errors.Add($"{Id}: the health timeout must be between 1 and 300 seconds.");
        if (Health.Mode == HealthMode.Http && !IsLoopbackUrl(Health.Url))
            errors.Add($"{Id}: an http health check needs a loopback URL.");

        errors.AddRange(Provider.Problems(Id));
        return errors;
    }

    private static bool IsLoopbackUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) &&
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) &&
        uri.IsLoopback;

    private static string WithoutWildcards(string value) => value.Replace('*', 'x').Replace('?', 'x');
}

public sealed record Catalog
{
    public int Schema { get; set; } = 1;
    public List<CatalogEntry> Apps { get; set; } = [];
}

/// <summary>A settings file or folder such as <c>local-app-data:Shade/settings.json</c>.</summary>
public sealed record NamedLocation(string Root, string Path)
{
    public static readonly IReadOnlyList<string> NamedRoots = ["local-app-data", "roaming-app-data"];

    public override string ToString() => $"{Root}:{Path}";

    public static bool TryParse(string? value, out NamedLocation location)
    {
        location = new NamedLocation("", "");
        if (value is null)
            return false;

        var separator = value.IndexOf(':');
        if (separator <= 0)
            return false;

        var root = value[..separator];
        var path = value[(separator + 1)..];
        if (!NamedRoots.Contains(root) || !RelativePath.IsSafe(path))
            return false;

        // Config must never overlap installed binaries or Multitool's own state.
        if (root == "local-app-data" && (IsUnder(path, "Programs") || IsUnder(path, "Wixely/Multitool")))
            return false;

        location = new NamedLocation(root, path);
        return true;
    }

    /// <summary>Resolves against the supplied named roots, for example local-app-data to %LOCALAPPDATA%.</summary>
    public string Resolve(IReadOnlyDictionary<string, string> roots)
    {
        if (!roots.TryGetValue(Root, out var basePath))
            throw new InvalidOperationException($"The named root '{Root}' is not available.");

        return System.IO.Path.Combine([basePath, .. Path.Split('/')]);
    }

    private static bool IsUnder(string path, string prefix) =>
        path.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
        path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase);
}
