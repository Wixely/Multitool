using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Multitool.Core;
using Multitool.Engine;
using Xunit;

namespace Multitool.Tests;

/// <summary>An isolated Multitool layout with a local release folder and controllable platform fakes.</summary>
public sealed class EngineFixture : IDisposable
{
    public const string AppId = "wixely.example";
    public const string DefaultConfig = """{ "theme": "light", "size": 10 }""";

    private readonly List<LocalRelease> releases = [];

    public EngineFixture(bool executableArtifact = false)
    {
        Root = Path.Combine(Path.GetTempPath(), "multitool-tests", Guid.NewGuid().ToString("N"));
        ReleaseFolder = Path.Combine(Root, "releases");
        Directory.CreateDirectory(ReleaseFolder);
        Paths = MultitoolPaths.Isolated(Root);

        Entry = new CatalogEntry
        {
            Id = AppId,
            Name = "Example",
            Summary = "Test application",
            Provider = new ProviderSpec { Kind = ProviderSpec.Local, Path = ReleaseFolder },
            Artifact = executableArtifact ? "example-{tag}-{rid}.exe" : "Example-{version}-{rid}.zip",
            ConfigFiles = executableArtifact ? [] : ["Example.json"],
            ConfigLocations = ["local-app-data:Example/settings.json"],
            Health = new HealthPolicy { Mode = HealthMode.Process, TimeoutSeconds = 1 },
            Adopted = true
        };

        Engine = new TransactionEngine(Paths, new ReleaseProviderFactory(new HttpClient()), Health, Processes, "win-x64");
    }

    public string Root { get; }
    public string ReleaseFolder { get; }
    public MultitoolPaths Paths { get; }
    public CatalogEntry Entry { get; }
    public FakeHealth Health { get; } = new();
    public FakeProcesses Processes { get; } = new();
    public TransactionEngine Engine { get; }

    public string InstallDirectory => Path.Combine(Paths.ProgramsRoot, "Example");
    public string SettingsFile => Path.Combine(Paths.NamedRoots["local-app-data"], "Example", "settings.json");
    public InstalledRecord? Installed => new RegistryStore(Paths).Find(AppId);
    public ActivePointer? Pointer => TransactionEngine.ReadPointer(InstallDirectory);

    public string VersionDirectory(string version) => Path.Combine(InstallDirectory, "versions", version);

    /// <summary>Builds a plain release zip, as the Wixely release workflows do, and lists it in releases.json.</summary>
    public void Publish(string version, string config = DefaultConfig, string root = "", Action<ZipArchive>? extra = null, bool withExecutable = true, string? digestOverride = null)
    {
        var name = $"Example-{version}-win-x64.zip";
        var path = Path.Combine(ReleaseFolder, name);
        File.Delete(path);
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            if (withExecutable)
                WriteEntry(archive, root + "Example.exe", $"MZ binary {version}");
            WriteEntry(archive, root + "Example.json", config);
            WriteEntry(archive, root + "data/readme.txt", "bundled data");
            extra?.Invoke(archive);
        }

        List(version, name, digestOverride);
    }

    /// <summary>Publishes a bare executable, as Bantz, Kino, and portsnuffer do.</summary>
    public void PublishExecutable(string version, string content = "MZ binary")
    {
        var name = $"example-v{version}-win-x64.exe";
        File.WriteAllText(Path.Combine(ReleaseFolder, name), $"{content} {version}");
        List(version, name, null);
    }

    private void List(string version, string name, string? digestOverride)
    {
        var bytes = File.ReadAllBytes(Path.Combine(ReleaseFolder, name));
        releases.RemoveAll(release => release.Version == version);
        releases.Add(new LocalRelease
        {
            Version = "v" + version,
            Assets = [new LocalAsset { Name = name, Length = bytes.Length, Sha256 = digestOverride ?? Convert.ToHexStringLower(SHA256.HashData(bytes)) }]
        });
        File.WriteAllText(Path.Combine(ReleaseFolder, "releases.json"), JsonSerializer.Serialize(new LocalReleaseIndex { Releases = releases }, MultitoolJson.Default.LocalReleaseIndex));
    }

    public static void WriteEntry(ZipArchive archive, string name, string content)
    {
        using var writer = new StreamWriter(archive.CreateEntry(name).Open());
        writer.Write(content);
    }

    public async Task<ReleaseCandidate> LatestAsync()
    {
        var list = await new LocalFolderProvider().ListReleasesAsync(Entry.Provider, Entry.Name, CancellationToken.None);
        return ReleaseSelector.SelectLatest(Entry, list, "win-x64") ?? throw new InvalidOperationException("No release.");
    }

    public async Task<OperationJournal> InstallLatestAsync()
    {
        var prepared = await Engine.PrepareAsync(Entry, await LatestAsync(), null, CancellationToken.None);
        return await Engine.ApplyAsync(prepared, null, CancellationToken.None);
    }

    public void WriteSettings(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
        File.WriteAllText(SettingsFile, content);
    }

    public string? ReadSettings() => File.Exists(SettingsFile) ? File.ReadAllText(SettingsFile) : null;

    public void WriteActiveConfig(string json) => File.WriteAllText(Path.Combine(VersionDirectory(Pointer!.Version), "Example.json"), json);

    public JsonElement ReadConfig(string version) => JsonDocument.Parse(File.ReadAllText(Path.Combine(VersionDirectory(version), "Example.json"))).RootElement;

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

public sealed class FakeHealth : IHealthChecker
{
    public bool Healthy { get; set; } = true;
    public int Calls { get; private set; }
    public Action? DuringCheck { get; set; }

    public Task<HealthResult> CheckAsync(HealthPolicy policy, InstalledRecord started, CancellationToken cancellationToken)
    {
        Calls++;
        DuringCheck?.Invoke();
        return Task.FromResult(new HealthResult(Healthy, Healthy ? "ok" : $"{started.Name} exited within 1 seconds of starting."));
    }
}

public sealed class FakeProcesses : IProcessController
{
    public bool Running { get; set; }
    public bool RefuseExit { get; set; }
    public List<string> Started { get; } = [];

    public bool IsRunning(InstalledRecord record) => Running;

    public Task<bool> RequestExitAsync(InstalledRecord record, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (!RefuseExit)
            Running = false;
        return Task.FromResult(!Running);
    }

    public int? Start(string executable, string workingDirectory)
    {
        Assert.True(File.Exists(executable), "Only an installed executable may be started.");
        Started.Add(executable);
        Running = true;
        return 4242;
    }
}
