using System.IO.Compression;
using System.Text.Json;
using Multitool.Core;
using Multitool.Engine;
using Xunit;

namespace Multitool.Tests;

public sealed class HandInstallTests
{
    [Fact]
    public async Task A_copy_identical_to_its_release_is_verified_from_its_version_resource()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");
        var host = new FakeProgramHost();
        host.Versions["Example.exe"] = "1.0.0";
        var folder = Copy(fixture, "Example.exe", "MZ binary 1.0.0");

        var found = Assert.Single(await Scanner(fixture, host).ScanAsync([fixture.Entry], [folder], null, CancellationToken.None));

        Assert.Equal(HandInstallState.Verified, found.State);
        Assert.Equal("1.0.0", found.Version);
        Assert.NotNull(found.Candidate);
    }

    [Fact]
    public async Task A_modified_copy_cannot_be_adopted()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");
        var host = new FakeProgramHost();
        host.Versions["Example.exe"] = "1.0.0";
        var folder = Copy(fixture, "Example.exe", "MZ binary 1.0.0, patched");

        var found = Assert.Single(await Scanner(fixture, host).ScanAsync([fixture.Entry], [folder], null, CancellationToken.None));

        Assert.Equal(HandInstallState.Different, found.State);
        var service = new MultitoolService(fixture.Paths, fixture.Engine, new ReleaseProviderFactory(new HttpClient()), fixture.Processes);
        await Assert.ThrowsAsync<OperationFailedException>(() => service.PrepareAdoptionAsync(found, null, CancellationToken.None));
    }

    [Fact]
    public async Task A_copy_without_a_version_resource_is_asked_with_version()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");
        var host = new FakeProgramHost();
        host.PrintedVersions["Example.exe"] = "Example 1.0.0";
        var folder = Copy(fixture, "Example.exe", "MZ binary 1.0.0");

        var found = Assert.Single(await Scanner(fixture, host).ScanAsync([fixture.Entry], [folder], null, CancellationToken.None));

        Assert.Equal(HandInstallState.Verified, found.State);
        Assert.Contains("from --version", found.Detail);
    }

    [Fact]
    public async Task A_downloaded_executable_is_recognised_by_its_digest_without_running_it()
    {
        using var fixture = new EngineFixture(executableArtifact: true);
        fixture.PublishExecutable("1.0.0");
        fixture.PublishExecutable("1.1.0");
        var host = new FakeProgramHost();
        var folder = Copy(fixture, "example-v1.0.0-win-x64.exe", "MZ binary 1.0.0");

        var found = Assert.Single(await Scanner(fixture, host).ScanAsync([fixture.Entry], [folder], null, CancellationToken.None));

        Assert.Equal(HandInstallState.Verified, found.State);
        Assert.Equal("1.0.0", found.Version);
        Assert.Empty(host.Started);
    }

    [Fact]
    public async Task Unrelated_programs_and_managed_installs_are_ignored()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");
        await fixture.InstallLatestAsync();
        var folder = Copy(fixture, "Other.exe", "MZ other");

        var found = await Scanner(fixture, new FakeProgramHost()).ScanAsync([fixture.Entry], [folder, fixture.Paths.ProgramsRoot], null, CancellationToken.None);

        Assert.Empty(found);
    }

    [Fact]
    public async Task Adopting_installs_the_matching_release_and_carries_settings_beside_the_copy()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");
        fixture.Publish("1.1.0");
        var host = new FakeProgramHost();
        host.Versions["Example.exe"] = "1.0.0";
        var folder = Copy(fixture, "Example.exe", "MZ binary 1.0.0");
        var found = Assert.Single(await Scanner(fixture, host).ScanAsync([fixture.Entry], [folder], null, CancellationToken.None));
        File.WriteAllText(Path.Combine(found.Folder, "Example.json"), """{ "theme": "dark" }""");

        var prepared = await fixture.Engine.PrepareAsync(fixture.Entry, found.Candidate!, null, CancellationToken.None, adoptFrom: found.Folder);
        await fixture.Engine.ApplyAsync(prepared, null, CancellationToken.None);

        Assert.Equal("1.0.0", fixture.Installed!.Version);
        Assert.Equal("dark", fixture.ReadConfig("1.0.0").GetProperty("theme").GetString());
        Assert.Equal(10, fixture.ReadConfig("1.0.0").GetProperty("size").GetInt32());
        Assert.True(File.Exists(found.Executable), "The hand-installed copy is left where it is.");
    }

    private static HandInstallScanner Scanner(EngineFixture fixture, FakeProgramHost host) =>
        new(new ReleaseProviderFactory(new HttpClient()), fixture.Processes, host, fixture.Paths, "win-x64");

    private static string Copy(EngineFixture fixture, string name, string content)
    {
        var folder = Path.Combine(fixture.Root, "downloads", Path.GetFileNameWithoutExtension(name));
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, name), content);
        return Path.GetDirectoryName(folder)!;
    }
}

public sealed class DiagnosticsTests
{
    private static readonly Redactor Redactor = new(
        new Dictionary<string, string> { [@"C:\Users\alice-test"] = "%USERPROFILE%", [@"C:\Users\alice-test\AppData\Local"] = "%LOCALAPPDATA%" },
        ["alice-test", "BOX-4242"]);

    [Theory]
    [InlineData(@"C:\Users\alice-test\AppData\Local\Programs\Wixely\Shade", @"%LOCALAPPDATA%\Programs\Wixely\Shade")]
    [InlineData(@"""C:\\Users\\alice-test\\Downloads\\x.exe""", @"""%USERPROFILE%\\Downloads\\x.exe""")]
    [InlineData(@"D:\Clients\Secret Project\setup.exe failed", @"<path>\setup.exe failed")]
    [InlineData(@"\\nas\backups\multitool\state.json", @"<share>\state.json")]
    [InlineData("signed in on BOX-4242 as alice-test", "signed in on <name> as <name>")]
    [InlineData("https://example.com/file.zip?token=abc&sig=1", "https://example.com/file.zip?<redacted>")]
    [InlineData("https://bob:hunter2@example.com/x", "https://example.com/x")]
    [InlineData("used {token}", "used <token>")]
    [InlineData(@"{ ""apiKey"": ""sk-12345"" }", @"{ ""apiKey"": ""<redacted>"" }")]
    public void Redaction_removes_people_places_and_secrets(string text, string expected)
    {
        // Built here rather than written out, so no token-shaped string sits in the repository.
        text = text.Replace("{token}", "gh" + "p_" + "0123456789abcdefghijABCDEFGHIJ", StringComparison.Ordinal);
        Assert.Equal(expected, Redactor.Apply(text));
        Assert.Equal(expected, Redactor.Apply(Redactor.Apply(text)));
    }

    [Fact]
    public void Export_contains_state_and_journals_with_nothing_that_names_the_user()
    {
        var root = Path.Combine(Path.GetTempPath(), "multitool-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var paths = MultitoolPaths.Isolated(root);
            Directory.CreateDirectory(paths.JournalDirectory);
            File.WriteAllText(paths.RegistryFile, """{ "apps": [ { "id": "wixely.shade", "installDirectory": "C:\\Users\\alice-test\\AppData\\Local\\Programs\\Wixely\\Shade" } ] }""");
            File.WriteAllText(Path.Combine(paths.JournalDirectory, "20261203-1.json"), """{ "appId": "wixely.shade", "error": "BOX-4242 denied access" }""");
            File.WriteAllText(paths.LogFile, "2026-12-03 start 0.1.0 by alice-test");
            var destination = Path.Combine(root, "out", "diagnostics.zip");

            var report = new DiagnosticsExporter(paths, Redactor).Export(destination, new DiagnosticsContext(
                "0.1.0", "win-x64", [], [], 0, new MultitoolSettings(), null));

            Assert.Contains("registry.json", report.Included);
            Assert.Contains("journal/20261203-1.json", report.Included);
            Assert.Contains("multitool.log", report.Included);
            using var archive = ZipFile.OpenRead(destination);
            foreach (var entry in archive.Entries)
            {
                using var reader = new StreamReader(entry.Open());
                var text = reader.ReadToEnd();
                Assert.DoesNotContain("alice-test", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("BOX-4242", text, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

public sealed class ShortcutTests
{
    [Fact]
    public async Task Installed_apps_get_shortcuts_that_follow_the_active_version()
    {
        using var fixture = new EngineFixture();
        var store = new FakeShortcutStore();
        var service = Service(fixture, store);
        fixture.Publish("1.0.0");
        service.Start();

        await Install(service);
        var link = Path.Combine(fixture.Paths.StartMenuDirectory, "Example.lnk");
        Assert.EndsWith(Path.Combine("versions", "1.0.0", "Example.exe"), store.Links[link].Target);

        fixture.Publish("1.1.0");
        await Install(service);
        Assert.EndsWith(Path.Combine("versions", "1.1.0", "Example.exe"), store.Links[link].Target);

        await service.RollBackAsync(EngineFixture.AppId, CancellationToken.None);
        Assert.EndsWith(Path.Combine("versions", "1.0.0", "Example.exe"), store.Links[link].Target);

        await service.UninstallAsync(EngineFixture.AppId, CancellationToken.None);
        Assert.Empty(store.Links);
    }

    [Fact]
    public async Task A_shortcut_switched_off_stays_off_and_others_are_never_touched()
    {
        using var fixture = new EngineFixture();
        var store = new FakeShortcutStore();
        var foreign = Path.Combine(fixture.Paths.StartMenuDirectory, "Example.lnk");
        store.Links[foreign] = new ShortcutSpec(foreign, @"C:\Other\Example.exe", @"C:\Other", "Someone else's");
        var service = Service(fixture, store);
        fixture.Publish("1.0.0");
        service.Start();
        await Install(service);

        var ours = Path.Combine(fixture.Paths.StartMenuDirectory, "Example (Multitool).lnk");
        Assert.True(store.Links.ContainsKey(ours));
        Assert.Equal(@"C:\Other\Example.exe", store.Links[foreign].Target);

        service.SetShortcut(EngineFixture.AppId, enabled: false);
        Assert.False(store.Links.ContainsKey(ours));
        Assert.True(store.Links.ContainsKey(foreign));

        service.RefreshShortcuts();
        Assert.False(store.Links.ContainsKey(ours));
        Assert.False(service.HasShortcut(EngineFixture.AppId));
    }

    private static MultitoolService Service(EngineFixture fixture, FakeShortcutStore store)
    {
        Directory.CreateDirectory(fixture.Paths.DataRoot);
        File.WriteAllText(fixture.Paths.UserCatalogFile, JsonSerializer.Serialize(new Catalog { Apps = [fixture.Entry] }, MultitoolJson.Default.Catalog));
        return new MultitoolService(fixture.Paths, fixture.Engine, new ReleaseProviderFactory(new HttpClient()), fixture.Processes, shortcutStore: store, host: new FakeProgramHost());
    }

    private static async Task Install(MultitoolService service)
    {
        await service.CheckForUpdatesAsync(CancellationToken.None);
        var prepared = await service.PrepareAsync(EngineFixture.AppId, null, CancellationToken.None);
        await service.ApplyAsync(prepared, null, CancellationToken.None);
    }

    private sealed class FakeShortcutStore : IShortcutStore
    {
        public Dictionary<string, ShortcutSpec> Links { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool Exists(string path) => Links.ContainsKey(path);

        public void Write(ShortcutSpec shortcut) => Links[shortcut.Path] = shortcut;

        public void Delete(string path) => Links.Remove(path);
    }
}
