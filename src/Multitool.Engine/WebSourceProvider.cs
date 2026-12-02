using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using AngleSharp.Html.Parser;
using Multitool.Core;

namespace Multitool.Engine;

/// <summary>
/// Resolves the latest download from a fixed link, a web page with a CSS selector, or a JSON API.
/// Such sources rarely publish a checksum, so the engine computes one on download and says so.
/// </summary>
public sealed class WebSourceProvider(HttpClient http) : IReleaseProvider
{
    private const int PageLimit = 4 * 1024 * 1024;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);

    public async Task<IReadOnlyList<ReleaseInfo>> ListReleasesAsync(ProviderSpec source, string label, CancellationToken cancellationToken)
    {
        var address = new Uri(source.Address ?? throw new ProviderException($"{label} has no url."));
        var (download, text, version) = source.Kind switch
        {
            ProviderSpec.Url => (address, (string?)null, (string?)null),
            ProviderSpec.Html => await FromPageAsync(source, address, label, cancellationToken).ConfigureAwait(false),
            ProviderSpec.Json => await FromJsonAsync(source, address, label, cancellationToken).ConfigureAwait(false),
            _ => throw new ProviderException($"{label}: {source.Kind} is not a web source.")
        };

        if (download.Scheme != Uri.UriSchemeHttps)
            throw new ProviderException($"{label}: the download link is not https.");

        // One HEAD request gives the final link after redirects, the length, and the Last-Modified date.
        var head = await HeadAsync(download, cancellationToken).ConfigureAwait(false);

        // The link that was found is named for people; a CDN it redirects to often is not (GitHub's is a GUID).
        version ??= Capture(source.Version, Uri.UnescapeDataString(download.ToString())) ?? Capture(source.Version, Uri.UnescapeDataString(head.FinalUri.ToString())) ?? Capture(source.Version, text);
        version ??= head.LastModified is { } modified ? modified.UtcDateTime.ToString("yyyy.M.d", CultureInfo.InvariantCulture) : null;
        if (version is null || !ReleaseVersion.TryParse(version, out var parsed))
            throw new ProviderException($"{label}: no version could be found. Add a version pattern with a (?<version>...) group.");

        var name = new[] { FileNameOf(download), head.DispositionName, FileNameOf(head.FinalUri) }
            .FirstOrDefault(candidate => candidate is not null && Path.HasExtension(candidate) && RelativePath.IsSafeSegment(candidate))
            ?? throw new ProviderException($"{label}: the download has no usable file name.");

        return [new ReleaseInfo(version, parsed, false, [new ReleaseAsset(name, head.Length ?? 0, null, download)])];
    }

    public Task<string?> ResolveDigestAsync(ReleaseAsset asset, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    public async Task<Stream> OpenAsync(ReleaseAsset asset, CancellationToken cancellationToken)
    {
        if (asset.DownloadUri.Scheme != Uri.UriSchemeHttps)
            throw new ProviderException("Downloads must use HTTPS.");

        var response = await http.GetAsync(asset.DownloadUri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode || response.RequestMessage?.RequestUri?.Scheme != Uri.UriSchemeHttps)
        {
            response.Dispose();
            throw new ProviderException($"The download failed with status {(int)response.StatusCode}.");
        }

        return await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<(Uri, string?, string?)> FromPageAsync(ProviderSpec source, Uri page, string label, CancellationToken cancellationToken)
    {
        var html = await GetTextAsync(page, label, cancellationToken).ConfigureAwait(false);
        using var document = await new HtmlParser().ParseDocumentAsync(html, cancellationToken).ConfigureAwait(false);
        var attribute = source.Attribute ?? "href";
        var match = source.Match is { } pattern ? new Regex(pattern, RegexOptions.IgnoreCase, RegexTimeout) : null;

        foreach (var element in document.QuerySelectorAll(source.Select ?? "a[href]"))
        {
            if (element.GetAttribute(attribute) is not { Length: > 0 } value || !Uri.TryCreate(page, value.Trim(), out var link))
                continue;
            if (link.Scheme is not ("https" or "http") || (match is not null && !match.IsMatch(link.ToString())))
                continue;

            var text = element.TextContent.Trim();
            return (link, text, null);
        }

        throw new ProviderException($"{label}: nothing on the page matched '{source.Select ?? "a[href]"}'{(match is null ? "" : $" and '{source.Match}'")}.");
    }

    private async Task<(Uri, string?, string?)> FromJsonAsync(ProviderSpec source, Uri endpoint, string label, CancellationToken cancellationToken)
    {
        var json = await GetTextAsync(endpoint, label, cancellationToken).ConfigureAwait(false);
        using var document = JsonDocument.Parse(json);
        var link = Select(document.RootElement, source.DownloadPath!) is { ValueKind: JsonValueKind.String } found
            ? found.GetString()
            : throw new ProviderException($"{label}: the response has no text at '{source.DownloadPath}'.");
        if (!Uri.TryCreate(endpoint, link, out var download))
            throw new ProviderException($"{label}: '{link}' is not a download link.");

        var version = source.VersionPath is { } path && Select(document.RootElement, path) is { } value
            ? value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText()
            : null;
        return (download, null, Capture(source.Version, version) ?? version);
    }

    /// <summary>Follows a path such as <c>IDS[0].downloadInfo.DownloadURL</c>.</summary>
    internal static JsonElement? Select(JsonElement root, string path)
    {
        var current = root;
        foreach (Match part in Regex.Matches(path, @"([^.\[\]]+)|\[(\d+)\]", RegexOptions.None, RegexTimeout))
        {
            if (part.Groups[2].Success)
            {
                var index = int.Parse(part.Groups[2].Value, CultureInfo.InvariantCulture);
                if (current.ValueKind != JsonValueKind.Array || index >= current.GetArrayLength())
                    return null;
                current = current[index];
            }
            else if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(part.Groups[1].Value, out current))
            {
                return null;
            }
        }

        return current;
    }

    internal static string? Capture(string? pattern, string? text)
    {
        if (pattern is null || text is null)
            return null;
        var match = Regex.Match(text, pattern, RegexOptions.IgnoreCase, RegexTimeout);
        return match.Success && match.Groups["version"].Success ? match.Groups["version"].Value : null;
    }

    private async Task<string> GetTextAsync(Uri address, string label, CancellationToken cancellationToken)
    {
        using var response = await http.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new ProviderException($"{label}: {address.Host} answered {(int)response.StatusCode}.");

        await using var body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[PageLimit];
        var length = await body.ReadAtLeastAsync(buffer, PageLimit, throwOnEndOfStream: false, cancellationToken).ConfigureAwait(false);
        return System.Text.Encoding.UTF8.GetString(buffer, 0, length);
    }

    private static string? FileNameOf(Uri address) => Path.GetFileName(Uri.UnescapeDataString(address.AbsolutePath)) is { Length: > 0 } name ? name : null;

    private async Task<(Uri FinalUri, long? Length, DateTimeOffset? LastModified, string? DispositionName)> HeadAsync(Uri download, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Head, download);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return (download, null, null, null);

        var disposition = response.Content.Headers.ContentDisposition;
        var dispositionName = (disposition?.FileNameStar ?? disposition?.FileName)?.Trim('"');
        return (response.RequestMessage?.RequestUri ?? download, response.Content.Headers.ContentLength, response.Content.Headers.LastModified, dispositionName);
    }
}
