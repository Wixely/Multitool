using Multitool.Core;
using Multitool.Engine;
using Xunit;

namespace Multitool.Tests;

public sealed class TransactionEngineTests
{
    [Fact]
    public async Task Install_commits_registry_pointer_and_cleans_staging()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");

        var journal = await fixture.InstallLatestAsync();

        Assert.Equal(JournalState.Committed, journal.State);
        Assert.Equal(OperationKind.Install, journal.Kind);
        Assert.Equal("1.0.0", fixture.Installed?.Version);
        Assert.Equal(["Example"], fixture.Installed?.ProcessNames);
        Assert.Equal(new ActivePointer("1.0.0", "Example.exe"), fixture.Pointer);
        Assert.True(File.Exists(Path.Combine(fixture.VersionDirectory("1.0.0"), "Example.exe")));
        Assert.True(File.Exists(Path.Combine(fixture.VersionDirectory("1.0.0"), "data", "readme.txt")));
        Assert.False(Directory.Exists(journal.StagingDirectory));
        Assert.False(Directory.Exists(fixture.Paths.ExtractStagingFor(journal.OperationId)));
        Assert.Equal(0, fixture.Health.Calls);
    }

    [Fact]
    public async Task Install_records_where_the_package_came_from()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");

        await fixture.InstallLatestAsync();

        var installed = fixture.Installed!;
        Assert.Equal(Path.Combine(fixture.ReleaseFolder, "Example-1.0.0-win-x64.zip"), installed.DownloadedFrom);
        Assert.Equal(64, installed.PackageSha256?.Length);
        Assert.True(installed.DigestPublished);
    }

    [Fact]
    public async Task Update_carries_settings_keeping_user_values_and_new_defaults()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");
        await fixture.InstallLatestAsync();
        fixture.WriteActiveConfig("""{ "theme": "dark", "size": 10, "custom": 7 }""");
        fixture.WriteSettings("user-settings");
        fixture.Publish("2.0.0", config: """{ "theme": "light", "size": 12, "added": true }""");

        var journal = await fixture.InstallLatestAsync();

        var carried = fixture.ReadConfig("2.0.0");
        Assert.Equal("dark", carried.GetProperty("theme").GetString());
        Assert.Equal(10, carried.GetProperty("size").GetInt32());
        Assert.True(carried.GetProperty("added").GetBoolean());
        Assert.Equal(7, carried.GetProperty("custom").GetInt32());
        Assert.Equal("dark", fixture.ReadConfig("1.0.0").GetProperty("theme").GetString());

        Assert.Equal(OperationKind.Update, journal.Kind);
        Assert.Equal("2.0.0", fixture.Installed?.Version);
        Assert.Equal("1.0.0", fixture.Installed?.PreviousVersion);
        Assert.Equal("user-settings", File.ReadAllText(Path.Combine(journal.BackupDirectory!, "0")));
    }

    [Fact]
    public async Task Failed_health_check_restores_previous_version_and_settings()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");
        await fixture.InstallLatestAsync();
        fixture.WriteSettings("user-settings");
        fixture.Publish("2.0.0");
        fixture.Processes.Running = true;
        fixture.Health.Healthy = false;
        fixture.Health.DuringCheck = () => fixture.WriteSettings("rewritten by 2.0.0");

        var error = await Assert.ThrowsAsync<OperationFailedException>(fixture.InstallLatestAsync);

        Assert.True(error.RolledBack);
        Assert.Contains("restored", error.Message);
        Assert.Equal("1.0.0", fixture.Pointer?.Version);
        Assert.Equal("1.0.0", fixture.Installed?.Version);
        Assert.Equal("user-settings", fixture.ReadSettings());
        Assert.False(Directory.Exists(fixture.VersionDirectory("2.0.0")));
        Assert.Equal(2, fixture.Processes.Started.Count);
        Assert.Contains(Path.Combine("versions", "1.0.0"), fixture.Processes.Started[^1]);
    }

    [Fact]
    public async Task Running_app_is_restarted_on_the_new_version_and_health_checked()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");
        await fixture.InstallLatestAsync();
        fixture.Publish("1.1.0");
        fixture.Processes.Running = true;

        await fixture.InstallLatestAsync();

        Assert.Single(fixture.Processes.Started);
        Assert.Contains(Path.Combine("versions", "1.1.0"), fixture.Processes.Started[0]);
        Assert.Equal(1, fixture.Health.Calls);
    }

    [Fact]
    public async Task Executable_in_a_nested_folder_defines_the_package_root()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0", root: "Example-1.0.0/");

        await fixture.InstallLatestAsync();

        Assert.True(File.Exists(Path.Combine(fixture.VersionDirectory("1.0.0"), "Example.exe")));
        Assert.True(File.Exists(Path.Combine(fixture.VersionDirectory("1.0.0"), "data", "readme.txt")));
        Assert.False(Directory.Exists(Path.Combine(fixture.VersionDirectory("1.0.0"), "Example-1.0.0")));
    }

    [Fact]
    public async Task Bare_executable_release_is_installed_under_the_catalog_name()
    {
        using var fixture = new EngineFixture(executableArtifact: true);
        fixture.PublishExecutable("1.0.0");

        await fixture.InstallLatestAsync();

        Assert.Equal("MZ binary 1.0.0", File.ReadAllText(Path.Combine(fixture.VersionDirectory("1.0.0"), "Example.exe")));
        Assert.Equal(["Example"], fixture.Installed?.ProcessNames);
    }

    [Fact]
    public async Task Bare_release_that_is_not_a_program_is_rejected()
    {
        using var fixture = new EngineFixture(executableArtifact: true);
        fixture.PublishExecutable("1.0.0", content: "<html>not found</html>");

        var error = await Assert.ThrowsAsync<OperationFailedException>(fixture.InstallLatestAsync);

        Assert.Contains("not a Windows program", error.Message);
    }

    [Fact]
    public async Task Package_without_the_catalog_executable_is_rejected()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0", withExecutable: false);

        var error = await Assert.ThrowsAsync<OperationFailedException>(fixture.InstallLatestAsync);

        Assert.Contains("does not contain Example.exe", error.Message);
        Assert.False(Directory.Exists(fixture.InstallDirectory));
    }

    [Fact]
    public async Task Ambiguous_executables_are_rejected()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0", withExecutable: false, extra: archive =>
        {
            EngineFixture.WriteEntry(archive, "a/Example.exe", "MZ");
            EngineFixture.WriteEntry(archive, "b/Example.exe", "MZ");
        });

        var error = await Assert.ThrowsAsync<OperationFailedException>(fixture.InstallLatestAsync);

        Assert.Contains("more than one", error.Message);
    }

    [Fact]
    public async Task Digest_mismatch_is_rejected_before_anything_runs()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0", digestOverride: new string('a', 64));

        var error = await Assert.ThrowsAsync<OperationFailedException>(fixture.InstallLatestAsync);

        Assert.Contains("SHA-256", error.Message);
        Assert.Empty(fixture.Processes.Started);
        Assert.False(Directory.Exists(fixture.InstallDirectory));
    }

    [Fact]
    public async Task Discarding_a_prepared_release_leaves_nothing_behind()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");

        var prepared = await fixture.Engine.PrepareAsync(fixture.Entry, await fixture.LatestAsync(), null, CancellationToken.None);
        fixture.Engine.Discard(prepared);

        Assert.Equal(JournalState.Aborted, prepared.Journal.State);
        Assert.False(Directory.Exists(prepared.ExtractDirectory));
        Assert.False(Directory.Exists(fixture.InstallDirectory));
        Assert.Empty(fixture.Processes.Started);
    }

    [Theory]
    [InlineData("../escape.txt")]
    [InlineData("/rooted.txt")]
    [InlineData("C:/drive.txt")]
    [InlineData("data/../../escape.txt")]
    [InlineData("stream.txt:hidden")]
    public async Task Unsafe_archive_paths_are_rejected(string entryName)
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0", extra: archive => EngineFixture.WriteEntry(archive, entryName, "x"));

        var error = await Assert.ThrowsAsync<OperationFailedException>(fixture.InstallLatestAsync);

        Assert.Contains("unsafe path", error.Message);
        Assert.False(File.Exists(Path.Combine(fixture.Paths.ProgramsRoot, "escape.txt")));
    }

    [Fact]
    public async Task Running_app_that_refuses_to_close_blocks_the_update()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");
        await fixture.InstallLatestAsync();
        fixture.Publish("1.1.0");
        fixture.Processes.Running = true;
        fixture.Processes.RefuseExit = true;

        var error = await Assert.ThrowsAsync<OperationFailedException>(fixture.InstallLatestAsync);

        Assert.Contains("still running", error.Message);
        Assert.Equal("1.0.0", fixture.Pointer?.Version);
    }

    [Fact]
    public async Task Installed_record_carries_the_catalog_exit_command()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");
        var entry = fixture.Entry with { ExitArguments = ["--exit"] };

        var prepared = await fixture.Engine.PrepareAsync(entry, await fixture.LatestAsync(), null, CancellationToken.None);
        await fixture.Engine.ApplyAsync(prepared, null, CancellationToken.None);

        Assert.Equal(["--exit"], fixture.Installed?.ExitArguments);
    }

    [Fact]
    public async Task Elevated_app_that_is_running_must_be_closed_by_the_user()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");
        var entry = fixture.Entry with { Elevated = true };
        var first = await fixture.Engine.PrepareAsync(entry, await fixture.LatestAsync(), null, CancellationToken.None);
        await fixture.Engine.ApplyAsync(first, null, CancellationToken.None);
        fixture.Publish("1.1.0");
        fixture.Processes.Running = true;
        fixture.Processes.RefuseExit = true;

        var prepared = await fixture.Engine.PrepareAsync(entry, await fixture.LatestAsync(), null, CancellationToken.None);
        var error = await Assert.ThrowsAsync<OperationFailedException>(() => fixture.Engine.ApplyAsync(prepared, null, CancellationToken.None));

        Assert.Contains("runs as administrator", error.Message);
        Assert.Equal("1.0.0", fixture.Pointer?.Version);
    }

    [Fact]
    public async Task Rollback_to_previous_restores_version_and_settings_backup()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");
        await fixture.InstallLatestAsync();
        fixture.WriteSettings("settings for 1.0.0");
        fixture.Publish("2.0.0");
        await fixture.InstallLatestAsync();
        fixture.WriteSettings("settings rewritten by 2.0.0");

        var journal = await fixture.Engine.RollBackToPreviousAsync(EngineFixture.AppId, CancellationToken.None);

        Assert.Equal(JournalState.Committed, journal.State);
        Assert.Equal("1.0.0", fixture.Installed?.Version);
        Assert.Null(fixture.Installed?.PreviousVersion);
        Assert.Equal("1.0.0", fixture.Pointer?.Version);
        Assert.Equal("settings for 1.0.0", fixture.ReadSettings());
        Assert.False(Directory.Exists(fixture.VersionDirectory("2.0.0")));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(fixture.SettingsFile)!, "*.multitool-*"));
    }

    [Fact]
    public async Task Uninstall_removes_files_and_keeps_settings()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");
        await fixture.InstallLatestAsync();
        fixture.WriteSettings("user-settings");

        await fixture.Engine.UninstallAsync(EngineFixture.AppId, CancellationToken.None);

        Assert.Null(fixture.Installed);
        Assert.False(Directory.Exists(fixture.InstallDirectory));
        Assert.Equal("user-settings", fixture.ReadSettings());
    }

    [Fact]
    public async Task Recovery_rolls_back_an_operation_interrupted_after_the_switch()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");
        await fixture.InstallLatestAsync();
        fixture.WriteSettings("user-settings");
        fixture.Publish("2.0.0");
        fixture.Processes.Running = true;

        // Capture the disk at the moment of the health check, as a crash would leave it.
        fixture.Health.DuringCheck = () =>
        {
            fixture.WriteSettings("rewritten by 2.0.0");
            SnapshotDisk(fixture, "crash");
        };
        fixture.Health.Healthy = false;
        await Assert.ThrowsAsync<OperationFailedException>(fixture.InstallLatestAsync);

        RestoreDisk(fixture, "crash");
        Assert.Equal("2.0.0", fixture.Pointer?.Version);
        Assert.Equal("rewritten by 2.0.0", fixture.ReadSettings());

        var messages = fixture.Engine.Recover();

        Assert.Contains("Rolled back", Assert.Single(messages));
        Assert.Equal("1.0.0", fixture.Pointer?.Version);
        Assert.Equal("user-settings", fixture.ReadSettings());
        Assert.False(Directory.Exists(fixture.VersionDirectory("2.0.0")));
        Assert.Empty(fixture.Engine.Recover());
    }

    [Fact]
    public async Task Recovery_finishes_an_operation_that_committed_before_the_crash()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");
        var journal = await fixture.InstallLatestAsync();

        var journalFile = Path.Combine(fixture.Paths.JournalDirectory, journal.OperationId + ".json");
        File.WriteAllText(journalFile, File.ReadAllText(journalFile).Replace("\"Committed\"", "\"Switched\""));

        var messages = fixture.Engine.Recover();

        Assert.Contains("Finished", Assert.Single(messages));
        Assert.Equal("1.0.0", fixture.Pointer?.Version);
        Assert.Equal("1.0.0", fixture.Installed?.Version);
    }

    [Fact]
    public async Task Downgrade_is_refused_before_download()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("2.0.0");
        await fixture.InstallLatestAsync();
        var older = new ReleaseCandidate(
            new ReleaseInfo("v1.0.0", ReleaseVersion.Parse("1.0.0"), false, []),
            new ReleaseAsset("Example-1.0.0-win-x64.zip", 1, new string('a', 64), new Uri(Path.Combine(fixture.ReleaseFolder, "missing.zip"))));

        var error = await Assert.ThrowsAsync<OperationFailedException>(() => fixture.Engine.PrepareAsync(fixture.Entry, older, null, CancellationToken.None));

        Assert.Contains("Downgrades", error.Message);
    }

    [Fact]
    public async Task Unadopted_entries_are_locked()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");

        var error = await Assert.ThrowsAsync<OperationFailedException>(async () =>
            await fixture.Engine.PrepareAsync(fixture.Entry with { Adopted = false }, await fixture.LatestAsync(), null, CancellationToken.None));

        Assert.Contains("adoption", error.Message);
    }

    private static void SnapshotDisk(EngineFixture fixture, string name)
    {
        var target = Path.Combine(fixture.Root, "snapshots", name);
        foreach (var folder in new[] { "data", "programs", "local" })
            CopyTree(Path.Combine(fixture.Root, folder), Path.Combine(target, folder));
    }

    private static void RestoreDisk(EngineFixture fixture, string name)
    {
        var source = Path.Combine(fixture.Root, "snapshots", name);
        foreach (var folder in new[] { "data", "programs", "local" })
        {
            var live = Path.Combine(fixture.Root, folder);
            if (Directory.Exists(live))
                Directory.Delete(live, recursive: true);
            CopyTree(Path.Combine(source, folder), live);
        }
    }

    private static void CopyTree(string source, string target)
    {
        if (!Directory.Exists(source))
            return;
        Directory.CreateDirectory(target);

        // The operation lock is held exclusively mid-transaction and disappears when the process dies.
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories).Where(path => Path.GetFileName(path) != "operation.lock"))
        {
            var destination = Path.Combine(target, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(file, destination);
        }

        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, directory)));
    }
}
