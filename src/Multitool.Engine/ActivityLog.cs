using System.Globalization;

namespace Multitool.Engine;

/// <summary>
/// A short, redacted record of what Multitool did: starts, checks, operations and their outcomes. It
/// carries application ids, versions, step names and results, never settings or file contents, and
/// is what a diagnostic export reads alongside the journals.
/// </summary>
public sealed class ActivityLog(MultitoolPaths paths, Redactor redactor, Func<DateTimeOffset>? clock = null)
{
    private const long Limit = 512 * 1024;
    private readonly Lock gate = new();
    private readonly Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.Now);

    public string FilePath => paths.LogFile;

    public void Write(string message)
    {
        var line = $"{now().ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)} {redactor.Apply(message).ReplaceLineEndings(" ")}{Environment.NewLine}";
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(paths.DataRoot);

                // One older file is kept, so the log never grows past twice the limit.
                if (File.Exists(paths.LogFile) && new FileInfo(paths.LogFile).Length > Limit)
                    File.Move(paths.LogFile, paths.LogFile + ".1", overwrite: true);
                File.AppendAllText(paths.LogFile, line);
            }
            catch (IOException)
            {
                // The log is a convenience; a locked or full disk must not fail the operation it describes.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
