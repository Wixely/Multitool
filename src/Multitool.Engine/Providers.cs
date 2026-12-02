using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Multitool.Core;

namespace Multitool.Engine;

/// <summary>A provider supplies release metadata and bytes. Trust decisions stay in the engine.</summary>
public interface IReleaseProvider
{
    /// <summary>Lists the source's releases. <paramref name="label"/> names the app or item in error messages.</summary>
    Task<IReadOnlyList<ReleaseInfo>> ListReleasesAsync(ProviderSpec source, string label, CancellationToken cancellationToken);

    /// <summary>Returns the asset's declared SHA-256, fetching a sidecar checksum when the listing has none.</summary>
    Task<string?> ResolveDigestAsync(ReleaseAsset asset, CancellationToken cancellationToken);

    Task<Stream> OpenAsync(ReleaseAsset asset, CancellationToken cancellationToken);
}

public interface IReleaseProviderFactory
{
    IReleaseProvider For(ProviderSpec source);
}

public sealed class ReleaseProviderFactory(HttpClient http) : IReleaseProviderFactory
{
    private readonly GitHubReleaseProvider gitHub = new(http);
    private readonly LocalFolderProvider local = new();
    private readonly WebSourceProvider web = new(http);

    public IReleaseProvider For(ProviderSpec source) => source.Kind switch
    {
        ProviderSpec.GitHub => gitHub,
        ProviderSpec.Local => local,
        ProviderSpec.Url or ProviderSpec.Html or ProviderSpec.Json => web,
        _ => throw new InvalidOperationException($"Unknown source kind '{source.Kind}'.")
    };
}

public sealed class GitHubReleaseProvider(HttpClient http) : IReleaseProvider
{
    private const int ChecksumLimit = 64 * 1024;

    public async Task<IReadOnlyList<ReleaseInfo>> ListReleasesAsync(ProviderSpec source, string label, CancellationToken cancellationToken)
    {
        var project = $"https://github.com/{source.Owner}/{source.Repository}/releases/";
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{source.Owner}/{source.Repository}/releases?per_page=30");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new ProviderException($"GitHub answered {(int)response.StatusCode} for {label}.");

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var document = await JsonDocument.ParseAsync(body, cancellationToken: cancellationToken).ConfigureAwait(false);

        var releases = new List<ReleaseInfo>();
        foreach (var element in document.RootElement.EnumerateArray())
        {
            if (element.GetProperty("draft").GetBoolean())
                continue;

            // The response must belong to the configured project.
            var htmlUrl = element.GetProperty("html_url").GetString() ?? "";
            if (!htmlUrl.StartsWith(project, StringComparison.OrdinalIgnoreCase))
                continue;

            var tag = element.GetProperty("tag_name").GetString() ?? "";
            if (!ReleaseVersion.TryParse(tag, out var version))
                continue;

            var assets = new List<(string Name, long Size, string? Digest, Uri Uri)>();
            foreach (var asset in element.GetProperty("assets").EnumerateArray())
            {
                var url = asset.GetProperty("browser_download_url").GetString() ?? "";
                if (!url.StartsWith(project + "download/", StringComparison.OrdinalIgnoreCase))
                    continue;

                var digest = asset.TryGetProperty("digest", out var digestElement) && digestElement.ValueKind == JsonValueKind.String
                    ? ParseDigest(digestElement.GetString())
                    : null;
                assets.Add((asset.GetProperty("name").GetString() ?? "", asset.GetProperty("size").GetInt64(), digest, new Uri(url)));
            }

            // When GitHub has no digest for an asset, fall back to "<asset>.sha256" or a release-wide SHA256SUMS file.
            var sums = assets.FirstOrDefault(asset => asset.Name is "SHA256SUMS" or "SHA256SUMS.txt").Uri;
            var resolved = assets
                .Where(asset => !asset.Name.EndsWith(".sha256", StringComparison.OrdinalIgnoreCase) && asset.Name is not ("SHA256SUMS" or "SHA256SUMS.txt"))
                .Select(asset => new ReleaseAsset(
                    asset.Name,
                    asset.Size,
                    asset.Digest,
                    asset.Uri,
                    assets.FirstOrDefault(sidecar => sidecar.Name.Equals(asset.Name + ".sha256", StringComparison.OrdinalIgnoreCase)).Uri ?? sums))
                .ToList();

            releases.Add(new ReleaseInfo(tag, version, element.GetProperty("prerelease").GetBoolean(), resolved));
        }

        return releases;
    }

    public async Task<string?> ResolveDigestAsync(ReleaseAsset asset, CancellationToken cancellationToken)
    {
        if (asset.Sha256 is not null || asset.ChecksumUri is null)
            return asset.Sha256;

        using var response = await http.GetAsync(asset.ChecksumUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return null;

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[ChecksumLimit];
        var length = await stream.ReadAtLeastAsync(buffer, ChecksumLimit, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        return ParseChecksumFile(System.Text.Encoding.ASCII.GetString(buffer, 0, length), asset.Name);
    }

    /// <summary>Reads <c>sha256sum</c> output: "&lt;hex&gt;  &lt;name&gt;" lines, or a single bare digest.</summary>
    internal static string? ParseChecksumFile(string text, string assetName)
    {
        var lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var line in lines)
        {
            var parts = line.Split([' ', '\t'], 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1].Trim().TrimStart('*').Equals(assetName, StringComparison.OrdinalIgnoreCase))
                return ParseDigest(parts[0]);
        }

        return lines.Length == 1 && !lines[0].Contains(' ') ? ParseDigest(lines[0]) : null;
    }

    public async Task<Stream> OpenAsync(ReleaseAsset asset, CancellationToken cancellationToken)
    {
        if (asset.DownloadUri.Scheme != Uri.UriSchemeHttps)
            throw new ProviderException("Release downloads must use HTTPS.");

        var response = await http.GetAsync(asset.DownloadUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            response.Dispose();
            throw new ProviderException($"The download failed with status {(int)response.StatusCode}.");
        }

        return await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
    }

    internal static string? ParseDigest(string? value)
    {
        if (value is null)
            return null;

        var hex = value.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? value[7..] : value;
        return hex.Length == 64 && hex.All(Uri.IsHexDigit) ? hex.ToLowerInvariant() : null;
    }
}

/// <summary>Reads releases from a folder containing <c>releases.json</c> and the artifacts it names.</summary>
public sealed class LocalFolderProvider : IReleaseProvider
{
    public Task<IReadOnlyList<ReleaseInfo>> ListReleasesAsync(ProviderSpec source, string label, CancellationToken cancellationToken)
    {
        var folder = source.Path ?? throw new ProviderException("The local provider has no folder.");
        var index = FileSystem.ReadJson(Path.Combine(folder, "releases.json"), MultitoolJson.Default.LocalReleaseIndex)
            ?? throw new ProviderException($"No releases.json was found for {label}.");

        IReadOnlyList<ReleaseInfo> releases = index.Releases
            .Where(release => ReleaseVersion.TryParse(release.Version, out _))
            .Select(release => new ReleaseInfo(
                release.Version,
                ReleaseVersion.Parse(release.Version),
                release.Prerelease,
                release.Assets
                    .Where(asset => RelativePath.IsSafeSegment(asset.Name))
                    .Select(asset => new ReleaseAsset(asset.Name, asset.Length, GitHubReleaseProvider.ParseDigest(asset.Sha256), new Uri(Path.Combine(folder, asset.Name))))
                    .ToList()))
            .ToList();
        return Task.FromResult(releases);
    }

    public Task<string?> ResolveDigestAsync(ReleaseAsset asset, CancellationToken cancellationToken) => Task.FromResult(asset.Sha256);

    public Task<Stream> OpenAsync(ReleaseAsset asset, CancellationToken cancellationToken) =>
        Task.FromResult<Stream>(File.OpenRead(asset.DownloadUri.LocalPath));
}

public sealed class ProviderException(string message) : Exception(message);

/// <summary>
/// Streams an asset to disk while enforcing its declared length and SHA-256. A source that declares neither
/// (a plain download link) is bounded by <see cref="UndeclaredLimit"/>, and the computed SHA-256 is returned.
/// </summary>
public static class VerifiedDownload
{
    public const long UndeclaredLimit = 8L * 1024 * 1024 * 1024;

    public static async Task<string> DownloadAsync(Stream source, string destination, long expectedLength, string? expectedSha256, IProgress<long>? progress, CancellationToken cancellationToken)
    {
        var limit = expectedLength > 0 ? expectedLength : UndeclaredLimit;
        var temporary = destination + ".partial";
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = 0;

        await using (source)
        await using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                total += read;
                if (total > limit)
                    throw new PackageRejectedException(expectedLength > 0 ? "The download is larger than the release declares." : "The download is larger than Multitool accepts.");

                hash.AppendData(buffer, 0, read);
                await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                progress?.Report(total);
            }
        }

        if (expectedLength > 0 && total != expectedLength)
        {
            File.Delete(temporary);
            throw new PackageRejectedException("The download length does not match the release.");
        }

        var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
        if (expectedSha256 is not null && !string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(temporary);
            throw new PackageRejectedException("The download SHA-256 does not match the release.");
        }

        File.Move(temporary, destination, overwrite: true);
        return actual;
    }
}
