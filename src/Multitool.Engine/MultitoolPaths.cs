namespace Multitool.Engine;

/// <summary>Where Multitool keeps state and where managed applications are installed.</summary>
public sealed class MultitoolPaths
{
    public MultitoolPaths(string dataRoot, string programsRoot, IReadOnlyDictionary<string, string> namedRoots, string? startMenuDirectory = null)
    {
        DataRoot = dataRoot;
        ProgramsRoot = programsRoot;
        NamedRoots = namedRoots;
        StartMenuDirectory = startMenuDirectory ?? Path.Combine(dataRoot, "start-menu");
    }

    /// <summary>Where Start menu shortcuts go: the user's Start menu Programs folder, or a folder of a trial data root.</summary>
    public string StartMenuDirectory { get; }

    /// <summary>%LOCALAPPDATA%\Wixely\Multitool</summary>
    public string DataRoot { get; }

    /// <summary>%LOCALAPPDATA%\Programs\Wixely</summary>
    public string ProgramsRoot { get; }

    /// <summary>Resolution for manifest config roots such as local-app-data.</summary>
    public IReadOnlyDictionary<string, string> NamedRoots { get; }

    public string RegistryFile => Path.Combine(DataRoot, "registry.json");
    public string UserCatalogFile => Path.Combine(DataRoot, "catalog.json");
    public string SettingsFile => Path.Combine(DataRoot, "settings.json");
    public string LockFile => Path.Combine(DataRoot, "operation.lock");
    public string JournalDirectory => Path.Combine(DataRoot, "journal");
    public string StagingDirectory => Path.Combine(DataRoot, "staging");
    public string BackupDirectory => Path.Combine(DataRoot, "backups");
    /// <summary>Index installers downloaded for a single run.</summary>
    public string InstallerDirectory => Path.Combine(DataRoot, "installers");
    public string LogFile => Path.Combine(DataRoot, "multitool.log");

    /// <summary>Extraction staging beside the install directories so the version switch is a same-volume rename.</summary>
    public string ExtractStagingFor(string operationId) => Path.Combine(ProgramsRoot, ".staging", operationId);

    public static MultitoolPaths ForCurrentUser()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return new MultitoolPaths(
            Path.Combine(local, "Wixely", "Multitool"),
            Path.Combine(local, "Programs", "Wixely"),
            new Dictionary<string, string> { ["local-app-data"] = local, ["roaming-app-data"] = roaming },
            Environment.GetFolderPath(Environment.SpecialFolder.Programs));
    }

    /// <summary>Where a released Multitool keeps itself: beside the applications it manages.</summary>
    public string MultitoolHome => Path.Combine(ProgramsRoot, "Multitool");

    /// <summary>A self-contained layout under one folder, for tests and isolated review runs.</summary>
    public static MultitoolPaths Isolated(string root) => new(
        Path.Combine(root, "data"),
        Path.Combine(root, "programs"),
        new Dictionary<string, string>
        {
            ["local-app-data"] = Path.Combine(root, "local"),
            ["roaming-app-data"] = Path.Combine(root, "roaming")
        },
        Path.Combine(root, "start-menu"));
}
