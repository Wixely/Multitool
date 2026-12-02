using System.Security.Cryptography;
using Multitool.Core;

namespace Multitool.Engine;

/// <summary>An index installer downloaded and verified, waiting for the user to run it.</summary>
public sealed record PreparedInstaller(IndexItem Item, ReleaseCandidate Candidate, string File, string Sha256, bool DigestPublished)
{
    public string FileName => Path.GetFileName(File);
}

/// <summary>
/// Runs an index installer once: download, verify, show the user, then start it through the Windows shell so
/// its own elevation prompt and setup screens take over. Multitool does not track what it installs.
/// </summary>
public sealed class InstallerRunner(MultitoolPaths paths, IReleaseProviderFactory providers, IProcessController processes, string runtime)
{
    /// <summary>Only setup programs are run; scripts and archives never are.</summary>
    public static readonly IReadOnlyList<string> RunnableExtensions = [".exe", ".msi"];

    private static readonly byte[] MsiHeader = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    public async Task<PreparedInstaller> PrepareAsync(IndexItem item, IProgress<string>? progress, CancellationToken cancellationToken)
    {
        if (!item.IsInstaller)
            throw new OperationFailedException($"{item.Name} is an app; install it into the library instead.", rolledBack: false);

        var provider = providers.For(item.Source);
        progress?.Report($"Finding the latest {item.Name}");
        var releases = await provider.ListReleasesAsync(item.Source, item.Name, cancellationToken).ConfigureAwait(false);
        var candidate = ReleaseSelector.SelectLatest(item.ToCollectionItem(), releases, runtime)
            ?? throw new OperationFailedException(item.Asset is null ? $"No download was found for {item.Name}." : $"No {item.Name} release has a download matching {item.Asset}.", rolledBack: false);
        if (!IsRunnable(candidate.Asset.Name))
            throw new OperationFailedException($"{candidate.Asset.Name} is not a setup program. Multitool only runs .exe and .msi installers; add it to the collection instead.", rolledBack: false);

        var published = await provider.ResolveDigestAsync(candidate.Asset, cancellationToken).ConfigureAwait(false);
        var folder = Path.Combine(paths.InstallerDirectory, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var file = Path.Combine(folder, candidate.Asset.Name);
            progress?.Report($"Downloading {item.Name} {candidate.Version}");
            var source = await provider.OpenAsync(candidate.Asset, cancellationToken).ConfigureAwait(false);
            var sha256 = await VerifiedDownload.DownloadAsync(source, file, candidate.Asset.Length, published, null, cancellationToken).ConfigureAwait(false);
            if (!HasSetupHeader(file))
                throw new PackageRejectedException($"{candidate.Asset.Name} is not a Windows program or installer package.");
            return new PreparedInstaller(item, candidate, file, sha256, published is not null);
        }
        catch
        {
            FileSystem.TryDeleteDirectory(folder);
            throw;
        }
    }

    /// <summary>Starts the installer, after checking it is still exactly the file that was verified.</summary>
    public int? Run(PreparedInstaller prepared)
    {
        if (!File.Exists(prepared.File) || !IsWithinInstallers(prepared.File))
            throw new OperationFailedException("The downloaded installer is missing. Run it again from Browse.", rolledBack: false);

        using (var stream = File.OpenRead(prepared.File))
        {
            if (!string.Equals(Convert.ToHexStringLower(SHA256.HashData(stream)), prepared.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new PackageRejectedException("The downloaded installer changed after it was verified, so it was not run.");
        }

        return processes.Start(prepared.File, Path.GetDirectoryName(prepared.File)!);
    }

    public void Discard(PreparedInstaller prepared)
    {
        if (IsWithinInstallers(prepared.File))
            FileSystem.TryDeleteDirectory(Path.GetDirectoryName(prepared.File));
    }

    /// <summary>Removes downloads from earlier runs; an installer may still be running from the newest ones.</summary>
    public void CleanUp(TimeSpan olderThan)
    {
        if (!Directory.Exists(paths.InstallerDirectory))
            return;
        foreach (var folder in new DirectoryInfo(paths.InstallerDirectory).GetDirectories().Where(folder => folder.LastWriteTimeUtc < DateTime.UtcNow - olderThan))
            FileSystem.TryDeleteDirectory(folder.FullName);
    }

    public static bool IsRunnable(string fileName) =>
        RunnableExtensions.Contains(Path.GetExtension(fileName), StringComparer.OrdinalIgnoreCase);

    private bool IsWithinInstallers(string file) => FileSystem.IsWithin(paths.InstallerDirectory, file);

    private static bool HasSetupHeader(string file)
    {
        using var stream = File.OpenRead(file);
        var header = new byte[8];
        var read = stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false);
        return Path.GetExtension(file).Equals(".msi", StringComparison.OrdinalIgnoreCase)
            ? read == 8 && header.SequenceEqual(MsiHeader)
            : read >= 2 && header[0] == (byte)'M' && header[1] == (byte)'Z';
    }
}
