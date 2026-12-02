using System.Text.RegularExpressions;
using Multitool.Core;

namespace Multitool.Engine;

/// <summary>What detection proposes for a GitHub project; the user can adjust it before adding.</summary>
public sealed record DetectedApp(
    string Owner,
    string Repository,
    string Name,
    string Tag,
    string Asset,
    string Artifact,
    string Executable,
    bool IsInstaller,
    IReadOnlyList<string> OtherAssets);

/// <summary>
/// Turns "owner/repo" into a catalog entry by reading the latest release and recognising common Windows
/// release formats: a portable zip, a bare executable, or an installer.
/// </summary>
public static partial class GitHubDetector
{
    [GeneratedRegex(@"^(?:(?:https?://)?(?:www\.)?github\.com/)?(?<owner>[A-Za-z0-9._-]+)/(?<repo>[A-Za-z0-9._-]+?)(?:\.git)?/?(?:/.*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex RepositoryPattern();

    [GeneratedRegex(@"linux|macos|darwin|osx|\.dmg$|\.deb$|\.rpm$|\.apk$|\.appimage$|\.tar\.|\.tgz$|arm64|aarch64|armv7|i386|i686|x86(?!_64)|32-?bit|win32(?!-x64)|symbols|debug|\.pdb|source|\.sig$|\.asc$|\.sha\d*$|sha256sums|checksums|\.blockmap$|\.yml$|\.json$|\.txt$", RegexOptions.IgnoreCase)]
    private static partial Regex Unsuitable();

    [GeneratedRegex(@"setup|install|\.msi$", RegexOptions.IgnoreCase)]
    private static partial Regex Installer();

    public static bool TryParse(string? text, out string owner, out string repository)
    {
        var match = RepositoryPattern().Match(text?.Trim() ?? "");
        owner = match.Groups["owner"].Value;
        repository = match.Groups["repo"].Value;
        return match.Success && ProviderSpec.IsGitHubName(owner) && ProviderSpec.IsGitHubName(repository);
    }

    public static async Task<DetectedApp> DetectAsync(IReleaseProvider gitHub, string text, CancellationToken cancellationToken)
    {
        if (!TryParse(text, out var owner, out var repository))
            throw new ProviderException("Enter a GitHub repository as owner/name or its github.com address.");

        var source = new ProviderSpec { Kind = ProviderSpec.GitHub, Owner = owner, Repository = repository };
        var releases = await gitHub.ListReleasesAsync(source, $"{owner}/{repository}", cancellationToken).ConfigureAwait(false);
        var release = releases
            .Where(item => !item.IsPrerelease && !item.Version.IsPrerelease && item.Assets.Count > 0)
            .OrderByDescending(item => item.Version)
            .FirstOrDefault()
            ?? throw new ProviderException($"{owner}/{repository} has no stable release with downloads.");

        var ranked = release.Assets
            .Where(asset => (asset.Name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ||
                             asset.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                             asset.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)) &&
                            !Unsuitable().IsMatch(asset.Name))
            .OrderByDescending(asset => Score(asset.Name, repository))
            .ThenBy(asset => asset.Name.Length) // the plain build before its -aot, -lite or -debug variants
            .ToList();
        var chosen = ranked.FirstOrDefault()
            ?? throw new ProviderException($"The latest {repository} release has no Windows download Multitool recognises.");

        var installer = Installer().IsMatch(chosen.Name);
        var name = repository;
        return new DetectedApp(
            owner,
            repository,
            name,
            release.Tag,
            chosen.Name,
            PatternFor(chosen.Name, release),
            // Most projects name their program after the repository; the user can correct it before adding.
            "{name}.exe",
            installer,
            ranked.Skip(1).Select(asset => asset.Name).ToList());
    }

    /// <summary>Replaces the release's version in an asset name with a token, or a wildcard when the name carries more.</summary>
    public static string PatternFor(string assetName, ReleaseInfo release)
    {
        var version = release.Version.ToString();
        if (assetName.Contains(release.Tag, StringComparison.Ordinal) && release.Tag != version)
            return assetName.Replace(release.Tag, "{tag}", StringComparison.Ordinal);

        // A name such as PowerToysUserSetup-0.102.3101.0-x64.exe extends the tag's version, so a wildcard covers it.
        var extended = new Regex(Regex.Escape(version) + @"(?:\.\d+)+");
        if (extended.IsMatch(assetName))
            return extended.Replace(assetName, "*", 1);
        if (assetName.Contains(version, StringComparison.Ordinal))
            return assetName.Replace(version, "{version}", StringComparison.Ordinal);

        // Some projects drop the dots: 7-Zip 26.06 ships 7z2606-x64.exe.
        var compact = release.Tag.TrimStart('v', 'V').Replace(".", "", StringComparison.Ordinal);
        if (compact.Length > 1 && assetName.Contains(compact, StringComparison.Ordinal))
            return assetName.Replace(compact, "*", StringComparison.Ordinal);

        // No recognisable version: keep any digits-and-dots run variable so the next release still matches.
        return Regex.Replace(assetName, @"\d+(?:\.\d+)+", "*");
    }

    private static int Score(string name, string repository)
    {
        // The project's own program carries its name; side downloads (policy templates, plugins) do not.
        var score = Squash(name).Contains(Squash(repository), StringComparison.Ordinal) ? 4 : 0;
        if (Regex.IsMatch(name, "msvc", RegexOptions.IgnoreCase)) score += 1;
        if (Regex.IsMatch(name, "win", RegexOptions.IgnoreCase)) score += 2;
        if (Regex.IsMatch(name, "x64|amd64|x86_64|win64", RegexOptions.IgnoreCase)) score += 2;
        if (Regex.IsMatch(name, "portable", RegexOptions.IgnoreCase)) score += 2;
        if (Regex.IsMatch(name, "self-?contained", RegexOptions.IgnoreCase)) score += 1;
        if (Regex.IsMatch(name, "user-?setup|usersetup", RegexOptions.IgnoreCase)) score += 1;

        // Multitool manages portable apps; installers are still found, but ranked after them.
        if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) score += 3;
        else if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !Installer().IsMatch(name)) score += 2;
        if (Installer().IsMatch(name)) score -= 3;
        return score;
    }

    private static string Squash(string value) => new(value.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
}
