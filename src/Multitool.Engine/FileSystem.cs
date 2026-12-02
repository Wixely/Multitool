using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Multitool.Engine;

internal static class FileSystem
{
    /// <summary>Writes through a temporary file and renames it over the target so readers never see a partial file.</summary>
    public static void WriteJsonAtomic<T>(string path, T value, JsonTypeInfo<T> typeInfo)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        {
            JsonSerializer.Serialize(stream, value, typeInfo);
        }

        File.Move(temporary, path, overwrite: true);
    }

    public static void WriteAllTextAtomic(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, text);
        File.Move(temporary, path, overwrite: true);
    }

    public static T? ReadJson<T>(string path, JsonTypeInfo<T> typeInfo) where T : class
    {
        if (!File.Exists(path))
            return null;

        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize(stream, typeInfo);
    }

    public static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            if (IsReparsePoint(directory))
                continue;
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, directory)));
        }

        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            if (IsReparsePoint(file))
                continue;
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination, overwrite: true);
        }
    }

    /// <summary>Renames when possible and copies when the source and target are on different volumes.</summary>
    public static void MoveDirectory(string source, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        try
        {
            Directory.Move(source, target);
        }
        catch (IOException) when (!Directory.Exists(target))
        {
            CopyDirectory(source, target);
            DeleteDirectory(source);
        }
    }

    public static void DeleteDirectory(string? path)
    {
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
            return;

        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.Normal);

        Directory.Delete(path, recursive: true);
    }

    public static void TryDeleteDirectory(string? path)
    {
        try
        {
            DeleteDirectory(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // Config locations may be single files or whole folders; these helpers treat both alike.

    public static bool PathExists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>Copies a file or folder; does nothing when the source does not exist.</summary>
    public static void CopyPath(string source, string target)
    {
        if (Directory.Exists(source))
        {
            CopyDirectory(source, target);
        }
        else if (File.Exists(source))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(source, target, overwrite: true);
        }
    }

    public static void MovePath(string source, string target)
    {
        if (Directory.Exists(source))
            Directory.Move(source, target);
        else if (File.Exists(source))
            File.Move(source, target);
    }

    public static void DeletePath(string path)
    {
        if (Directory.Exists(path))
        {
            DeleteDirectory(path);
        }
        else if (File.Exists(path))
        {
            File.SetAttributes(path, FileAttributes.Normal);
            File.Delete(path);
        }
    }

    public static void TryDeletePath(string path)
    {
        try
        {
            DeletePath(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Makes <paramref name="target"/> an exact copy of <paramref name="source"/>, or removes it when the source is absent.</summary>
    public static void ReplacePath(string source, string target)
    {
        DeletePath(target);
        CopyPath(source, target);
    }

    public static bool IsWithin(string root, string candidate)
    {
        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        return Path.GetFullPath(candidate).StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsReparsePoint(string path) =>
        (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
}
