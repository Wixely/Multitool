namespace Multitool.Core;

/// <summary>
/// Rules for the forward-slash relative paths used by manifests and archives.
/// </summary>
public static class RelativePath
{
    private static readonly string[] ReservedNames =
    [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    ];

    /// <summary>
    /// True when <paramref name="path"/> is a non-empty relative path that cannot leave its root,
    /// name a drive, share, stream, or environment variable, or use a Windows reserved device name.
    /// </summary>
    public static bool IsSafe(string? path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 400)
            return false;

        if (path[0] == '/' || path.Contains('\\') || path.Contains(':') || path.Contains('%') || path.Contains('\0'))
            return false;

        foreach (var segment in path.Split('/'))
        {
            if (!IsSafeSegment(segment))
                return false;
        }

        return true;
    }

    public static bool IsSafeSegment(string segment)
    {
        if (segment.Length == 0 || segment is "." or "..")
            return false;

        if (segment.EndsWith('.') || segment.EndsWith(' ') || segment.StartsWith(' '))
            return false;

        if (segment.Any(character => character < 32 || "<>\"|?*:\\/%".Contains(character)))
            return false;

        var stem = segment.Split('.')[0];
        return !ReservedNames.Contains(stem, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Converts a validated archive entry name to a safe relative path, or null when it is unsafe.</summary>
    public static string? NormalizeArchiveEntry(string entryName)
    {
        var name = entryName.Replace('\\', '/');
        if (name.EndsWith('/'))
            name = name.TrimEnd('/');

        return IsSafe(name) ? name : null;
    }
}
