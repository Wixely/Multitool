using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using Multitool.Core;

namespace Multitool.Engine;

/// <summary>What the export summarises besides the files it reads.</summary>
public sealed record DiagnosticsContext(
    string Version,
    string Architecture,
    IReadOnlyList<AppStatus> Apps,
    IReadOnlyList<IndexSource> Indexes,
    int CollectionFolders,
    MultitoolSettings Settings,
    DateTimeOffset? LastChecked);

/// <summary>The written file, what went into it, and anything left out because it could not be cleaned.</summary>
public sealed record DiagnosticsReport(string Path, IReadOnlyList<string> Included, IReadOnlyList<string> LeftOut);

/// <summary>
/// Writes a zip that someone helping with a problem can read: what Multitool is managing and what it
/// did, from its state files, journals, and activity log. Every file goes through the redactor twice,
/// and a file that still names the user or the machine is left out rather than written. Application
/// settings and the contents of managed files are never read.
/// </summary>
public sealed class DiagnosticsExporter(MultitoolPaths paths, Redactor redactor)
{
    private const int JournalLimit = 50;

    public DiagnosticsReport Export(string destination, DiagnosticsContext context)
    {
        var files = new List<(string Name, string Text)>
        {
            ("summary.txt", Summary(context)),
            ("apps.txt", Apps(context.Apps))
        };

        foreach (var name in new[] { "settings.json", "registry.json", "catalog.json", "shortcuts.json", "multitool.log", "multitool.log.1" })
            AddFile(files, Path.Combine(paths.DataRoot, name), name);

        if (Directory.Exists(paths.JournalDirectory))
        {
            foreach (var journal in Directory.EnumerateFiles(paths.JournalDirectory, "*.json").OrderByDescending(Path.GetFileName, StringComparer.Ordinal).Take(JournalLimit))
                AddFile(files, journal, "journal/" + Path.GetFileName(journal));
        }

        var updates = Path.Combine(paths.DataRoot, "self-update");
        if (Directory.Exists(updates))
        {
            foreach (var directory in Directory.EnumerateDirectories(updates))
                AddFile(files, Path.Combine(directory, "journal.json"), $"self-update/{Path.GetFileName(directory)}.json");
        }

        var included = new List<string>();
        var leftOut = new List<string>();
        var temporary = destination + ".partial";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        using (var archive = ZipFile.Open(temporary, ZipArchiveMode.Create))
        {
            foreach (var (name, text) in files)
            {
                // The second pass is the guarantee: whatever the first missed, the leak check catches.
                var clean = redactor.Apply(redactor.Apply(text));
                if (redactor.Leaks(clean))
                {
                    leftOut.Add(name);
                    continue;
                }

                var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
                using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
                writer.Write(clean);
                included.Add(name);
            }

            if (leftOut.Count > 0)
            {
                using var writer = new StreamWriter(archive.CreateEntry("left-out.txt").Open(), new UTF8Encoding(false));
                writer.WriteLine("These files still named this user or computer after redaction, so they were not included:");
                foreach (var name in leftOut)
                    writer.WriteLine(name);
            }
        }

        File.Move(temporary, destination, overwrite: true);
        return new DiagnosticsReport(destination, included, leftOut);
    }

    private static void AddFile(List<(string, string)> files, string path, string name)
    {
        try
        {
            if (File.Exists(path))
                files.Add((name, File.ReadAllText(path)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            files.Add((name + ".unreadable.txt", $"Could not be read: {exception.GetType().Name}"));
        }
    }

    private static string Summary(DiagnosticsContext context)
    {
        var text = new StringBuilder();
        void Line(string label, object? value) => text.AppendLine(CultureInfo.InvariantCulture, $"{label,-22}{value}");

        Line("Multitool", context.Version);
        Line("Exported", DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture));
        Line("Windows", RuntimeInformation.OSDescription);
        Line("Architecture", context.Architecture);
        Line(".NET", RuntimeInformation.FrameworkDescription);
        Line("Catalog entries", context.Apps.Count);
        Line("Installed", context.Apps.Count(app => app.Installed is not null));
        Line("Updates ready", context.Apps.Count(app => app.State == AppState.UpdateAvailable));
        Line("Last checked", context.LastChecked?.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture) ?? "not this session");
        Line("Background checks", context.Settings.CheckHours == 0 ? "off" : $"every {context.Settings.CheckHours} hours");
        Line("Notifications", context.Settings.Notifies ? "on" : "off");
        Line("Collection folders", context.CollectionFolders);
        text.AppendLine();
        text.AppendLine("Indexes");
        foreach (var index in context.Indexes)
            text.AppendLine(CultureInfo.InvariantCulture, $"  {index.Name}: {index.Url} · {index.Items.Count} items · {index.Origin}{(index.Problems.Count > 0 ? " · " + string.Join(" ", index.Problems) : "")}");
        return text.ToString();
    }

    private static string Apps(IReadOnlyList<AppStatus> apps)
    {
        var text = new StringBuilder();
        foreach (var app in apps)
        {
            text.AppendLine(CultureInfo.InvariantCulture, $"{app.Entry.Id} ({app.Entry.Name}, {app.Entry.Source})");
            text.AppendLine(CultureInfo.InvariantCulture, $"  source     {app.Entry.Provider.Describe()}");
            text.AppendLine(CultureInfo.InvariantCulture, $"  state      {app.State}{(app.IsRunning ? ", running" : "")}");
            if (app.Installed is { } installed)
                text.AppendLine(CultureInfo.InvariantCulture, $"  installed  {installed.Version}{(installed.PreviousVersion is { } previous ? $", {previous} kept for rollback" : "")}");
            if (app.Latest is { } latest)
                text.AppendLine(CultureInfo.InvariantCulture, $"  latest     {latest.Version} {latest.Asset.Name}");
            if (app.Problem is { } problem)
                text.AppendLine(CultureInfo.InvariantCulture, $"  problem    {problem}");
        }

        return text.ToString();
    }
}
