using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Multitool.Core;

namespace Multitool.Engine;

public enum HandInstallState
{
    /// <summary>Byte for byte the program a published release contains.</summary>
    Verified,

    /// <summary>The version is known, but the file is not the one that release published.</summary>
    Different,

    /// <summary>Its version could not be read, or no release of it is published.</summary>
    Unknown
}

/// <summary>A copy of a catalog application that was installed by hand, outside Multitool.</summary>
public sealed record HandInstall(CatalogEntry Entry, string Executable, string? Version, HandInstallState State, string Detail, ReleaseCandidate? Candidate)
{
    /// <summary>The folder the copy runs from; settings files beside it are carried into the managed install.</summary>
    public string Folder => Path.GetDirectoryName(Executable)!;
}

/// <summary>
/// Finds copies of catalog applications installed by hand and checks each against its published
/// release. A copy is identified by its file name, its version by the release it matches, the file's
/// version resource, or as a last resort by asking it with <c>--version</c>. Only a copy whose
/// executable is identical to a published release can be adopted.
/// </summary>
public sealed partial class HandInstallScanner(IReleaseProviderFactory providers, IProcessController processes, IProgramHost host, MultitoolPaths paths, string architecture)
{
    private const int MaxDepth = 3;
    private const int MaxEntries = 50_000;
    private static readonly TimeSpan VersionTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The usual places a downloaded portable application ends up.</summary>
    public static IReadOnlyList<string> DefaultRoots()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return new[]
        {
            Path.Combine(profile, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.Combine(profile, "Tools"),
            Path.Combine(profile, "Apps"),
            Path.Combine(local, "Programs")
        }.Where(path => path.Length > 0 && Directory.Exists(path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Looks in <paramref name="roots"/> and at running processes for copies of <paramref name="entries"/>.</summary>
    public async Task<IReadOnlyList<HandInstall>> ScanAsync(IReadOnlyList<CatalogEntry> entries, IReadOnlyList<string> roots, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        var found = new Dictionary<string, CatalogEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            foreach (var path in processes.ExecutablePaths(entry.ProcessNames.Count > 0 ? entry.ProcessNames : [Path.GetFileNameWithoutExtension(FileNames(entry)[0])]))
            {
                if (!IsManaged(path) && Matches(entry, Path.GetFileName(path)))
                    found.TryAdd(path, entry);
            }
        }

        var seen = 0;
        foreach (var root in roots)
        {
            progress?.Report($"Looking in {Path.GetFileName(root.TrimEnd('\\'))}");
            foreach (var file in Walk(root, 0))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (++seen > MaxEntries)
                    break;
                if (IsManaged(file))
                    continue;
                var name = Path.GetFileName(file);
                if (entries.FirstOrDefault(entry => Matches(entry, name)) is { } entry)
                    found.TryAdd(file, entry);
            }
        }

        var results = new List<HandInstall>();
        var releases = new Dictionary<string, IReadOnlyList<ReleaseInfo>?>(StringComparer.Ordinal);
        foreach (var (file, entry) in found)
        {
            progress?.Report($"Checking {entry.Name} at {Path.GetFileName(Path.GetDirectoryName(file))}");
            results.Add(await IdentifyAsync(entry, file, releases, cancellationToken).ConfigureAwait(false));
        }

        return results.OrderBy(result => result.Entry.Name, StringComparer.OrdinalIgnoreCase).ThenBy(result => result.State).ToList();
    }

    /// <summary>Identifies one file the user chose; null when it is not any catalog application's executable.</summary>
    public async Task<HandInstall?> IdentifyAsync(string file, IReadOnlyList<CatalogEntry> entries, CancellationToken cancellationToken)
    {
        var name = Path.GetFileName(file);
        return entries.FirstOrDefault(entry => Matches(entry, name)) is { } entry
            ? await IdentifyAsync(entry, file, new Dictionary<string, IReadOnlyList<ReleaseInfo>?>(StringComparer.Ordinal), cancellationToken).ConfigureAwait(false)
            : null;
    }

    private async Task<HandInstall> IdentifyAsync(CatalogEntry entry, string file, Dictionary<string, IReadOnlyList<ReleaseInfo>?> cache, CancellationToken cancellationToken)
    {
        if (!cache.TryGetValue(entry.Id, out var releases))
        {
            try
            {
                releases = await providers.For(entry.Provider).ListReleasesAsync(entry.Provider, entry.Name, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                releases = null;
            }

            cache[entry.Id] = releases;
        }

        if (releases is null)
            return new HandInstall(entry, file, null, HandInstallState.Unknown, "Its releases could not be read, so it cannot be checked.", null);

        string hash;
        try
        {
            hash = Sha256(file);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return new HandInstall(entry, file, null, HandInstallState.Unknown, "The file could not be read.", null);
        }

        // A bare executable is its release artifact, so its digest names the release without running anything.
        if (entry.IsExecutableArtifact)
        {
            foreach (var release in releases.OrderByDescending(release => release.Version))
            {
                if (ReleaseSelector.FindAsset(entry, release, architecture) is { } asset &&
                    await DigestAsync(entry, asset, cancellationToken).ConfigureAwait(false) is { } digest &&
                    digest.Equals(hash, StringComparison.OrdinalIgnoreCase))
                {
                    return new HandInstall(entry, file, release.Version.ToString(), HandInstallState.Verified,
                        $"Identical to the published {release.Tag} release.", new ReleaseCandidate(release, asset));
                }
            }
        }

        var (version, how) = await VersionOfAsync(file, cancellationToken).ConfigureAwait(false);
        if (version is null)
            return new HandInstall(entry, file, null, HandInstallState.Unknown, "Its version could not be read from the file, and it did not answer --version.", null);

        var match = releases.FirstOrDefault(release => release.Version.CompareTo(version) == 0);
        if (match is null || ReleaseSelector.FindAsset(entry, match, architecture) is not { } candidateAsset)
            return new HandInstall(entry, file, version.ToString(), HandInstallState.Unknown, $"Version {version} ({how}), but no published release of it carries a Windows download.", null);

        var candidate = new ReleaseCandidate(match, candidateAsset);
        if (entry.IsExecutableArtifact)
            return new HandInstall(entry, file, version.ToString(), HandInstallState.Different, $"Version {version} ({how}), but the file is not the one {match.Tag} published.", candidate);

        var published = await ExecutableHashInReleaseAsync(entry, candidate, cancellationToken).ConfigureAwait(false);
        return published switch
        {
            null => new HandInstall(entry, file, version.ToString(), HandInstallState.Unknown, $"Version {version} ({how}), but its release could not be downloaded to compare.", candidate),
            _ when published.Equals(hash, StringComparison.OrdinalIgnoreCase) => new HandInstall(entry, file, version.ToString(), HandInstallState.Verified, $"Version {version} ({how}); its program is identical to the published {match.Tag} release.", candidate),
            _ => new HandInstall(entry, file, version.ToString(), HandInstallState.Different, $"Version {version} ({how}), but its program is not the one {match.Tag} published.", candidate)
        };
    }

    /// <summary>The file's version resource first, which needs nothing run; then the program's own <c>--version</c>.</summary>
    private async Task<(ReleaseVersion? Version, string How)> VersionOfAsync(string file, CancellationToken cancellationToken)
    {
        var (_, version) = host.Inspect(file);
        if (ReleaseVersion.TryParse(version, out var fromResource) && fromResource.Number > new Version(0, 0))
            return (fromResource, "from the file");

        var printed = await host.ReadVersionAsync(file, VersionTimeout, cancellationToken).ConfigureAwait(false);
        foreach (Match candidate in VersionText().Matches(printed ?? ""))
        {
            if (ReleaseVersion.TryParse(candidate.Value, out var parsed))
                return (parsed, "from --version");
        }

        return (null, "");
    }

    /// <summary>Downloads the release, verified against its digest, and hashes the executable inside it.</summary>
    private async Task<string?> ExecutableHashInReleaseAsync(CatalogEntry entry, ReleaseCandidate candidate, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(paths.StagingDirectory, "adopt-" + Guid.NewGuid().ToString("N")[..12]);
        try
        {
            var provider = providers.For(entry.Provider);
            var digest = await provider.ResolveDigestAsync(candidate.Asset, cancellationToken).ConfigureAwait(false);
            if (digest is null && !entry.Provider.IsWeb)
                return null;

            Directory.CreateDirectory(directory);
            var artifact = Path.Combine(directory, "artifact" + Path.GetExtension(candidate.Asset.Name).ToLowerInvariant());
            var source = await provider.OpenAsync(candidate.Asset, cancellationToken).ConfigureAwait(false);
            await VerifiedDownload.DownloadAsync(source, artifact, candidate.Asset.Length, digest, null, cancellationToken).ConfigureAwait(false);

            var layout = PackageInspector.Inspect(artifact, entry, candidate.Release, architecture);
            using var archive = ZipFile.OpenRead(artifact);
            var executable = archive.GetEntry(layout.Root + layout.Executable);
            if (executable is null)
                return null;
            await using var stream = executable.Open();
            return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
        finally
        {
            FileSystem.TryDeleteDirectory(directory);
        }
    }

    private async Task<string?> DigestAsync(CatalogEntry entry, ReleaseAsset asset, CancellationToken cancellationToken)
    {
        if (asset.Sha256 is not null)
            return asset.Sha256;
        try
        {
            return await providers.For(entry.Provider).ResolveDigestAsync(asset, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>The executable and, for a bare .exe release, the downloaded file name, with version parts as wildcards.</summary>
    internal List<string> FileNames(CatalogEntry entry)
    {
        var names = new List<string> { Expand(entry.Executable, entry).Split('/')[^1] };
        if (entry.IsExecutableArtifact)
            names.Add(Expand(entry.Artifact, entry));
        return names;
    }

    internal bool Matches(CatalogEntry entry, string fileName) =>
        FileNames(entry).Any(pattern => Glob.IsPattern(pattern) ? Glob.Matches(pattern, fileName) : pattern.Equals(fileName, StringComparison.OrdinalIgnoreCase));

    private string Expand(string pattern, CatalogEntry entry)
    {
        var separator = architecture.IndexOf('-');
        return pattern
            .Replace("{name}", entry.Name, StringComparison.Ordinal)
            .Replace("{tag}", "*", StringComparison.Ordinal)
            .Replace("{version}", "*", StringComparison.Ordinal)
            .Replace("{rid}", architecture, StringComparison.Ordinal)
            .Replace("{os}", separator > 0 ? architecture[..separator] : architecture, StringComparison.Ordinal)
            .Replace("{arch}", separator > 0 ? architecture[(separator + 1)..] : architecture, StringComparison.Ordinal);
    }

    private bool IsManaged(string path) =>
        FileSystem.IsWithin(paths.ProgramsRoot, path) || FileSystem.IsWithin(paths.DataRoot, path);

    private IEnumerable<string> Walk(string directory, int depth)
    {
        IEnumerable<string> files;
        IEnumerable<string> directories;
        try
        {
            files = Directory.EnumerateFiles(directory, "*.exe").ToList();
            directories = depth < MaxDepth
                ? Directory.EnumerateDirectories(directory).Where(child => (File.GetAttributes(child) & (FileAttributes.ReparsePoint | FileAttributes.System)) == 0).ToList()
                : [];
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        foreach (var file in files)
            yield return file;
        foreach (var child in directories)
        {
            if (IsManaged(child))
                continue;
            foreach (var file in Walk(child, depth + 1))
                yield return file;
        }
    }

    private static string Sha256(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    [GeneratedRegex(@"\bv?\d+(\.\d+){1,3}(-[0-9A-Za-z.-]+)?\b")]
    private static partial Regex VersionText();
}
