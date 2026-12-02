namespace Multitool.Core;

/// <summary>A semantic version; prerelease suffixes sort before the matching release.</summary>
public sealed record ReleaseVersion(Version Number, string? Prerelease) : IComparable<ReleaseVersion>
{
    public bool IsPrerelease => Prerelease is not null;

    public static bool TryParse(string? text, out ReleaseVersion version)
    {
        version = new ReleaseVersion(new Version(0, 0), null);
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var value = text.Trim();
        if (value[0] is 'v' or 'V')
            value = value[1..];

        var plus = value.IndexOf('+');
        if (plus >= 0)
            value = value[..plus];

        string? prerelease = null;
        var dash = value.IndexOf('-');
        if (dash >= 0)
        {
            prerelease = value[(dash + 1)..];
            value = value[..dash];
            if (prerelease.Length == 0)
                return false;
        }

        if (!value.Contains('.'))
            value += ".0";

        if (value.Any(character => !char.IsAsciiDigit(character) && character != '.') || !Version.TryParse(value, out var number))
            return false;

        version = new ReleaseVersion(number, prerelease);
        return true;
    }

    public static ReleaseVersion Parse(string text) =>
        TryParse(text, out var version) ? version : throw new FormatException($"'{text}' is not a semantic version.");

    public int CompareTo(ReleaseVersion? other)
    {
        if (other is null)
            return 1;

        var numbers = Number.CompareTo(other.Number);
        if (numbers != 0)
            return numbers;

        if (Prerelease is null)
            return other.Prerelease is null ? 0 : 1;

        return other.Prerelease is null ? -1 : string.CompareOrdinal(Prerelease, other.Prerelease);
    }

    public static bool operator <(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) < 0;
    public static bool operator >(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) > 0;
    public static bool operator <=(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) <= 0;
    public static bool operator >=(ReleaseVersion left, ReleaseVersion right) => left.CompareTo(right) >= 0;

    public override string ToString() => Prerelease is null ? Number.ToString() : $"{Number}-{Prerelease}";
}

public sealed record ReleaseAsset(string Name, long Length, string? Sha256, Uri DownloadUri, Uri? ChecksumUri = null);

public sealed record ReleaseInfo(string Tag, ReleaseVersion Version, bool IsPrerelease, IReadOnlyList<ReleaseAsset> Assets);

public sealed record ReleaseCandidate(ReleaseInfo Release, ReleaseAsset Asset)
{
    public ReleaseVersion Version => Release.Version;
}

public static class ReleaseSelector
{
    /// <summary>Picks the newest release allowed by the entry's channel that carries the expected artifact.</summary>
    public static ReleaseCandidate? SelectLatest(CatalogEntry entry, IEnumerable<ReleaseInfo> releases, string architecture)
    {
        return releases
            .Where(release => entry.Channel == ReleaseChannel.Prerelease || (!release.IsPrerelease && !release.Version.IsPrerelease))
            .OrderByDescending(release => release.Version)
            .Select(release => FindAsset(entry, release, architecture) is { } asset ? new ReleaseCandidate(release, asset) : null)
            .FirstOrDefault(candidate => candidate is not null);
    }

    /// <summary>The newest stable release carrying the download a collection item or index item wants.</summary>
    public static ReleaseCandidate? SelectLatest(CollectionItem item, IEnumerable<ReleaseInfo> releases, string architecture) =>
        releases
            .Where(release => !release.IsPrerelease && !release.Version.IsPrerelease)
            .OrderByDescending(release => release.Version)
            .Select(release => release.Assets.FirstOrDefault(asset => item.MatchesAsset(asset.Name, release, architecture)) is { } asset ? new ReleaseCandidate(release, asset) : null)
            .FirstOrDefault(candidate => candidate is not null);

    public static ReleaseAsset? FindAsset(CatalogEntry entry, ReleaseInfo release, string architecture)
    {
        // A web source resolves to exactly the one download it found.
        if (entry.Provider.IsWeb)
            return release.Assets.Count == 1 ? release.Assets[0] : null;

        return release.Assets.FirstOrDefault(asset => entry.MatchesArtifact(asset.Name, release, architecture));
    }
}
