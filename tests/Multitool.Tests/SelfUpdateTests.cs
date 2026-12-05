using System.Security.Cryptography;
using System.Text.Json;
using Multitool.Core;
using Multitool.Engine;
using Xunit;

namespace Multitool.Tests;

public sealed class SelfUpdateTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "multitool-tests", Guid.NewGuid().ToString("N"));
    private readonly MultitoolPaths paths;
    private readonly string releases;
    private readonly string installed;
    private readonly FakeProgramHost host = new();

    public SelfUpdateTests()
    {
        paths = MultitoolPaths.Isolated(root);
        releases = Path.Combine(root, "releases");
        installed = Path.Combine(root, "home", "Multitool.exe");
        Directory.CreateDirectory(releases);
        Directory.CreateDirectory(Path.GetDirectoryName(installed)!);
        File.WriteAllText(installed, "MZ Multitool 0.1.0");
        Directory.CreateDirectory(paths.DataRoot);
        File.WriteAllText(paths.SettingsFile, """{ "checkEveryHours": 6 }""");
    }

    [Fact]
    public async Task A_development_build_never_updates_itself()
    {
        Publish("0.2.0");
        var updater = Updater(isRelease: false);

        await updater.CheckAsync(CancellationToken.None);

        Assert.False(updater.UpdateAvailable);
        var error = await Assert.ThrowsAsync<OperationFailedException>(() => updater.PrepareAsync(null, CancellationToken.None));
        Assert.Contains("development build", error.Message);
    }

    [Fact]
    public async Task Update_swaps_the_executable_checks_startup_and_reopens_it()
    {
        Publish("0.2.0");
        var updater = Updater();
        await updater.CheckAsync(CancellationToken.None);
        Assert.True(updater.UpdateAvailable);

        var prepared = await updater.PrepareAsync(null, CancellationToken.None);
        Assert.Equal("MZ Multitool 0.1.0", File.ReadAllText(installed));

        updater.Confirm(prepared);
        Assert.Equal([prepared.Journal.Staged], host.Started.Select(start => start.Executable));
        Assert.Equal([SelfUpdater.ApplyRole, JournalPath(prepared), "--data-root", root], host.Started[0].Arguments);

        var code = await updater.ApplyAsync(JournalPath(prepared), prepared.Journal.Staged, CancellationToken.None);

        Assert.Equal(0, code);
        Assert.Equal("MZ Multitool 0.2.0", File.ReadAllText(installed));
        Assert.Equal(SelfUpdateState.Committed, Journal(prepared).State);
        Assert.Equal(installed, host.Started[^1].Executable);
        Assert.Contains("Multitool was updated to 0.2.0.", Updater(version: "0.2.0").Recover());
    }

    [Fact]
    public async Task A_new_version_that_does_not_start_is_replaced_by_the_old_one()
    {
        Publish("0.2.0");
        host.StartupSucceeds = false;
        var updater = Updater();
        await updater.CheckAsync(CancellationToken.None);
        var prepared = await updater.PrepareAsync(null, CancellationToken.None);
        updater.Confirm(prepared);

        // The new version starts and rewrites Multitool's settings before failing; they come back too.
        host.DuringStartup = () => File.WriteAllText(paths.SettingsFile, "{ }");
        var code = await updater.ApplyAsync(JournalPath(prepared), prepared.Journal.Staged, CancellationToken.None);

        Assert.Equal(3, code);
        Assert.Equal("MZ Multitool 0.1.0", File.ReadAllText(installed));
        Assert.Contains("checkEveryHours", File.ReadAllText(paths.SettingsFile));
        Assert.Equal(SelfUpdateState.RolledBack, Journal(prepared).State);
        Assert.Equal(installed, host.Started[^1].Executable);
        Assert.Contains(Updater().Recover(), message => message.StartsWith("Multitool 0.2.0 could not be installed, so 0.1.0 was kept.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_download_that_is_not_the_published_version_is_rejected()
    {
        Publish("0.2.0");
        host.ReportedVersion = "0.1.9";
        var updater = Updater();
        await updater.CheckAsync(CancellationToken.None);

        var error = await Assert.ThrowsAsync<OperationFailedException>(() => updater.PrepareAsync(null, CancellationToken.None));

        Assert.Contains("not 0.2.0", error.Message);
        Assert.Empty(host.Started);
        Assert.Equal("MZ Multitool 0.1.0", File.ReadAllText(installed));
    }

    [Fact]
    public async Task A_tampered_download_never_runs()
    {
        Publish("0.2.0", digestOverride: new string('0', 64));
        var updater = Updater();
        await updater.CheckAsync(CancellationToken.None);

        await Assert.ThrowsAsync<OperationFailedException>(() => updater.PrepareAsync(null, CancellationToken.None));

        Assert.Empty(host.Started);
        Assert.Empty(Directory.EnumerateFiles(updater.Root, "Multitool.exe", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_crash_after_the_swap_commits_when_the_new_version_is_the_one_running()
    {
        Publish("0.2.0");
        var updater = Updater();
        await updater.CheckAsync(CancellationToken.None);
        var prepared = await updater.PrepareAsync(null, CancellationToken.None);
        updater.Confirm(prepared);

        // The apply role swapped the file and died before recording the startup check.
        var journal = Journal(prepared);
        File.Copy(journal.Staged, installed, overwrite: true);
        journal.State = SelfUpdateState.Replaced;
        File.WriteAllText(JournalPath(prepared), JsonSerializer.Serialize(journal, MultitoolJson.Default.SelfUpdateJournal));

        var messages = Updater(version: "0.2.0").Recover();

        Assert.Contains("Multitool was updated to 0.2.0.", messages);
        Assert.Equal(SelfUpdateState.Committed, Journal(prepared).State);
    }

    [Fact]
    public async Task A_crash_before_the_swap_keeps_the_old_version()
    {
        Publish("0.2.0");
        var updater = Updater();
        await updater.CheckAsync(CancellationToken.None);
        var prepared = await updater.PrepareAsync(null, CancellationToken.None);
        updater.Confirm(prepared);
        var journal = Journal(prepared);
        journal.State = SelfUpdateState.Applying;
        File.WriteAllText(JournalPath(prepared), JsonSerializer.Serialize(journal, MultitoolJson.Default.SelfUpdateJournal));

        Updater().Recover();

        Assert.Equal(SelfUpdateState.RolledBack, Journal(prepared).State);
        Assert.Equal("MZ Multitool 0.1.0", File.ReadAllText(installed));
    }

    [Fact]
    public async Task An_unconfirmed_download_is_discarded_at_the_next_start()
    {
        Publish("0.2.0");
        var updater = Updater();
        await updater.CheckAsync(CancellationToken.None);
        var prepared = await updater.PrepareAsync(null, CancellationToken.None);

        Assert.Empty(Updater().Recover());

        Assert.Equal(SelfUpdateState.Aborted, Journal(prepared).State);
        Assert.False(File.Exists(prepared.Journal.Staged));
    }

    [Fact]
    public async Task The_apply_role_refuses_a_journal_from_another_data_root()
    {
        Publish("0.2.0");
        var updater = Updater();
        await updater.CheckAsync(CancellationToken.None);
        var prepared = await updater.PrepareAsync(null, CancellationToken.None);
        updater.Confirm(prepared);
        var elsewhere = new SelfUpdater(MultitoolPaths.Isolated(Path.Combine(root, "other")), new LocalFactory(releases), new MultitoolIdentity("0.1.0", installed, true, []), host, "win-x64");

        Assert.Equal(2, await elsewhere.ApplyAsync(JournalPath(prepared), prepared.Journal.Staged, CancellationToken.None));
        Assert.Equal("MZ Multitool 0.1.0", File.ReadAllText(installed));
    }

    private SelfUpdater Updater(bool isRelease = true, string version = "0.1.0") =>
        new(paths, new LocalFactory(releases), new MultitoolIdentity(version, installed, isRelease, ["--data-root", root]), host, "win-x64");

    private void Publish(string version, string? digestOverride = null)
    {
        var name = $"multitool-v{version}-win-x64.exe";
        var file = Path.Combine(releases, name);
        File.WriteAllText(file, $"MZ Multitool {version}");
        host.ReportedVersion = version;
        var bytes = File.ReadAllBytes(file);
        var index = new LocalReleaseIndex
        {
            Releases = [new LocalRelease { Version = "v" + version, Assets = [new LocalAsset { Name = name, Length = bytes.Length, Sha256 = digestOverride ?? Convert.ToHexStringLower(SHA256.HashData(bytes)) }] }]
        };
        File.WriteAllText(Path.Combine(releases, "releases.json"), JsonSerializer.Serialize(index, MultitoolJson.Default.LocalReleaseIndex));
    }

    private string JournalPath(PreparedSelfUpdate prepared) => Path.Combine(paths.DataRoot, "self-update", prepared.Journal.OperationId, "journal.json");

    private SelfUpdateJournal Journal(PreparedSelfUpdate prepared) =>
        JsonSerializer.Deserialize(File.ReadAllText(JournalPath(prepared)), MultitoolJson.Default.SelfUpdateJournal)!;

    public void Dispose()
    {
        try
        {
            Directory.Delete(root, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>Serves every source from one local release folder, whatever it names.</summary>
internal sealed class LocalFactory(string folder) : IReleaseProviderFactory
{
    private readonly LocalFolderProvider local = new();

    public IReleaseProvider For(ProviderSpec source) => new Redirect(local, folder);

    private sealed class Redirect(LocalFolderProvider inner, string folder) : IReleaseProvider
    {
        public Task<IReadOnlyList<ReleaseInfo>> ListReleasesAsync(ProviderSpec source, string label, CancellationToken cancellationToken) =>
            inner.ListReleasesAsync(new ProviderSpec { Kind = ProviderSpec.Local, Path = folder }, label, cancellationToken);

        public Task<string?> ResolveDigestAsync(ReleaseAsset asset, CancellationToken cancellationToken) => inner.ResolveDigestAsync(asset, cancellationToken);

        public Task<Stream> OpenAsync(ReleaseAsset asset, CancellationToken cancellationToken) => inner.OpenAsync(asset, cancellationToken);
    }
}

/// <summary>Plays the part of the processes the update roles start, without starting any.</summary>
internal sealed class FakeProgramHost : IProgramHost
{
    public List<(string Executable, IReadOnlyList<string> Arguments)> Started { get; } = [];
    public bool StartupSucceeds { get; set; } = true;
    public string? ReportedVersion { get; set; }
    public Action? DuringStartup { get; set; }
    public Dictionary<string, string> Versions { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> PrintedVersions { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Task<bool> WaitForExitAsync(int processId, TimeSpan timeout, CancellationToken cancellationToken) => Task.FromResult(true);

    public Task<int?> RunAsync(string executable, IReadOnlyList<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        DuringStartup?.Invoke();
        if (arguments is [SelfUpdater.VerifyRole, var result, ..] && StartupSucceeds)
        {
            // The executable reports the version written into it.
            File.WriteAllText(result, "ok " + File.ReadAllText(executable)["MZ Multitool ".Length..]);
            return Task.FromResult<int?>(0);
        }

        return Task.FromResult<int?>(1);
    }

    public void Start(string executable, IReadOnlyList<string> arguments) => Started.Add((executable, arguments));

    public (string? Product, string? Version) Inspect(string executable) =>
        Versions.TryGetValue(Path.GetFileName(executable), out var version) ? ("Example", version) : ("Multitool", ReportedVersion);

    public bool IsRunning(string executable) => false;

    public Task<string?> ReadVersionAsync(string executable, TimeSpan timeout, CancellationToken cancellationToken) =>
        Task.FromResult(PrintedVersions.TryGetValue(Path.GetFileName(executable), out var printed) ? printed : null);
}
