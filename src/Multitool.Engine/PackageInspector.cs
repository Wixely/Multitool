using System.IO.Compression;
using Multitool.Core;

namespace Multitool.Engine;

public sealed class PackageRejectedException(string message) : Exception(message);

/// <summary>
/// Where the application sits in a release artifact. <see cref="Root"/> is the archive folder holding the
/// executable (empty at the top level); everything under it becomes the version directory.
/// </summary>
public sealed record PackageLayout(string Root, string Executable);

/// <summary>Validates an artifact's paths, locates its executable by catalog convention, and extracts it without escaping its root.</summary>
public static class PackageInspector
{
    public const int MaxEntries = 20_000;
    public const long MaxExpandedBytes = 4L * 1024 * 1024 * 1024;

    // Unix file-type bits stored in the high word of a zip entry's external attributes.
    private const int UnixTypeMask = 0xF000;
    private const int UnixSymlink = 0xA000;

    public static PackageLayout Inspect(string artifactPath, CatalogEntry entry, ReleaseInfo release, string runtime)
    {
        var executable = entry.ExecutableFor(release, runtime);

        if (!IsZip(artifactPath))
        {
            if (!HasExecutableHeader(artifactPath))
                throw new PackageRejectedException(entry.IsExecutableArtifact || entry.Provider.IsWeb
                    ? "The release executable is not a Windows program."
                    : "The release artifact is not a valid zip archive.");

            // A bare executable is installed under the catalog's name; a wildcard keeps its own name.
            return new PackageLayout("", Glob.IsPattern(executable) || executable.Contains('/') ? executable.Split('/')[^1].Replace("*", entry.Name, StringComparison.Ordinal).Replace("?", "", StringComparison.Ordinal) : executable);
        }

        using var archive = OpenZip(artifactPath);
        var names = ValidateEntries(archive);

        // Like MCPHub, the executable may sit at any depth; the shallowest match defines the package root.
        var matches = names
            .Where(name => executable.Contains('/')
                ? Glob.Matches("*" + executable, "/" + name) || Glob.Matches(executable, name)
                : Glob.Matches(executable, name.Split('/')[^1]))
            .GroupBy(name => name.Count(character => character == '/') - executable.Count(character => character == '/'))
            .OrderBy(group => group.Key)
            .FirstOrDefault()?.ToList();

        if (matches is null)
            throw new PackageRejectedException($"The package does not contain {executable}.");
        if (matches.Count > 1)
            throw new PackageRejectedException($"The package contains more than one {executable} at the same depth.");

        var found = matches[0];
        var executableName = executable.Contains('/') ? string.Join('/', found.Split('/')[^executable.Split('/').Length..]) : found.Split('/')[^1];
        var root = found[..^executableName.Length];
        using (var stream = archive.Entries.First(zipEntry => RelativePath.NormalizeArchiveEntry(zipEntry.FullName) == found).Open())
        {
            if (!HasExecutableHeader(stream))
                throw new PackageRejectedException($"{executableName} in the package is not a Windows program.");
        }

        return new PackageLayout(root, found[root.Length..]);
    }

    public static void Extract(string artifactPath, PackageLayout layout, string targetDirectory)
    {
        Directory.CreateDirectory(targetDirectory);

        if (layout.Root.Length == 0 && !IsZip(artifactPath))
        {
            File.Copy(artifactPath, Path.Combine(targetDirectory, layout.Executable));
            return;
        }

        using var archive = OpenZip(artifactPath);
        ValidateEntries(archive);

        foreach (var zipEntry in archive.Entries)
        {
            var relative = RelativePath.NormalizeArchiveEntry(zipEntry.FullName)!;
            if (!relative.StartsWith(layout.Root, StringComparison.OrdinalIgnoreCase) || relative.Length == layout.Root.Length)
                continue;

            relative = relative[layout.Root.Length..];
            var destination = Path.GetFullPath(Path.Combine([targetDirectory, .. relative.Split('/')]));
            if (!FileSystem.IsWithin(targetDirectory, destination))
                throw new PackageRejectedException($"The archive entry {zipEntry.FullName} escapes the install directory.");

            if (zipEntry.FullName.EndsWith('/') || zipEntry.FullName.EndsWith('\\'))
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            using var input = zipEntry.Open();
            using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write);
            CopyBounded(input, output, zipEntry.Length);
        }
    }

    private static ZipArchive OpenZip(string path)
    {
        try
        {
            return ZipFile.OpenRead(path);
        }
        catch (InvalidDataException)
        {
            throw new PackageRejectedException("The release artifact is not a valid zip archive.");
        }
    }

    private static bool IsZip(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[2];
        return stream.Read(header) == 2 && header[0] == (byte)'P' && header[1] == (byte)'K';
    }

    private static bool HasExecutableHeader(string path)
    {
        using var stream = File.OpenRead(path);
        return HasExecutableHeader(stream);
    }

    private static bool HasExecutableHeader(Stream stream)
    {
        Span<byte> header = stackalloc byte[2];
        return stream.ReadAtLeast(header, 2, throwOnEndOfStream: false) == 2 && header[0] == (byte)'M' && header[1] == (byte)'Z';
    }

    private static HashSet<string> ValidateEntries(ZipArchive archive)
    {
        if (archive.Entries.Count > MaxEntries)
            throw new PackageRejectedException("The package has too many entries.");

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long expanded = 0;
        foreach (var zipEntry in archive.Entries)
        {
            var relative = RelativePath.NormalizeArchiveEntry(zipEntry.FullName)
                ?? throw new PackageRejectedException($"The archive entry '{zipEntry.FullName}' has an unsafe path.");

            if (((zipEntry.ExternalAttributes >> 16) & UnixTypeMask) == UnixSymlink)
                throw new PackageRejectedException($"The archive entry '{zipEntry.FullName}' is a link.");

            if (!names.Add(relative))
                throw new PackageRejectedException($"The archive entry '{zipEntry.FullName}' appears more than once.");

            expanded += zipEntry.Length;
            if (expanded > MaxExpandedBytes)
                throw new PackageRejectedException("The package expands beyond the size limit.");
        }

        return names;
    }

    private static void CopyBounded(Stream input, Stream output, long declaredLength)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = input.Read(buffer)) > 0)
        {
            total += read;
            if (total > declaredLength)
                throw new PackageRejectedException("An archive entry expands beyond its declared size.");
            output.Write(buffer, 0, read);
        }
    }
}
