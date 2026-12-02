using System.Text.Json;
using Multitool.Core;
using Multitool.Engine;
using Xunit;

namespace Multitool.Tests;

public sealed class StartupTests
{
    private const string Launcher = @"C:\Tools\Multitool\Multitool.exe";

    [Fact]
    public void Applications_start_through_Multitool_so_updates_never_break_the_entry()
    {
        var entries = new StartupEntries(new FakeStartupRegistry(), Launcher, []);

        Assert.Equal(@"C:\Tools\Multitool\Multitool.exe --launch wixely.shade --minimized", entries.CommandFor("wixely.shade"));
        Assert.Equal(@"C:\Tools\Multitool\Multitool.exe --minimized", entries.CommandFor(StartupEntries.MultitoolKey));
    }

    [Fact]
    public void Paths_with_spaces_are_quoted_and_trial_roots_are_carried()
    {
        var entries = new StartupEntries(new FakeStartupRegistry(), @"C:\Program Files\Multitool.exe", ["--data-root", @"C:\Temp\my trial"]);

        Assert.Equal("\"C:\\Program Files\\Multitool.exe\" --launch wixely.kino --minimized --data-root \"C:\\Temp\\my trial\"", entries.CommandFor("wixely.kino"));
    }

    [Fact]
    public void An_entry_disabled_in_Task_Manager_reads_as_off()
    {
        var registry = new FakeStartupRegistry();
        var entries = new StartupEntries(registry, Launcher, []);
        entries.Set("wixely.shade", true);

        registry.DisabledInTaskManager.Add("Multitool wixely.shade");

        Assert.False(entries.IsEnabled("wixely.shade"));
    }

    [Fact]
    public void Entries_follow_Multitool_when_it_moves()
    {
        var registry = new FakeStartupRegistry();
        new StartupEntries(registry, @"C:\Old\Multitool.exe", []).Set("wixely.shade", true);

        new StartupEntries(registry, Launcher, []).Refresh(["wixely.shade", StartupEntries.MultitoolKey]);

        Assert.Equal(@"C:\Tools\Multitool\Multitool.exe --launch wixely.shade --minimized", registry.Values["Multitool wixely.shade"]);
        Assert.False(registry.Values.ContainsKey("Multitool"));
    }

    [Fact]
    public async Task Only_installed_applications_can_start_at_sign_in_and_uninstall_removes_the_entry()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");
        Directory.CreateDirectory(fixture.Paths.DataRoot);
        File.WriteAllText(fixture.Paths.UserCatalogFile, JsonSerializer.Serialize(new Catalog { Apps = [fixture.Entry] }, MultitoolJson.Default.Catalog));
        var registry = new FakeStartupRegistry();
        var service = new MultitoolService(fixture.Paths, fixture.Engine, new ReleaseProviderFactory(new HttpClient()), fixture.Processes, new StartupEntries(registry, Launcher, []));
        service.Start();

        Assert.Throws<OperationFailedException>(() => service.SetStartsAtSignIn(EngineFixture.AppId, true));

        service.SetStartsAtSignIn(StartupEntries.MultitoolKey, true);
        await fixture.InstallLatestAsync();
        service.SetStartsAtSignIn(EngineFixture.AppId, true);
        Assert.True(service.StartsAtSignIn(EngineFixture.AppId));

        await service.UninstallAsync(EngineFixture.AppId, CancellationToken.None);

        Assert.False(service.StartsAtSignIn(EngineFixture.AppId));
        Assert.True(service.StartsAtSignIn(StartupEntries.MultitoolKey));
    }

    [Fact]
    public async Task Launch_reports_the_started_process()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");
        await fixture.InstallLatestAsync();
        var service = new MultitoolService(fixture.Paths, fixture.Engine, new ReleaseProviderFactory(new HttpClient()), fixture.Processes);

        Assert.Equal(4242, service.Launch(EngineFixture.AppId));
    }

    [Theory]
    [InlineData("tray", true)]
    [InlineData("taskbar", true)]
    [InlineData("hidden", false)]
    public void Start_minimised_mode_is_validated(string mode, bool valid)
    {
        var entry = new CatalogEntry { Id = "wixely.example", Name = "Example", Provider = new ProviderSpec { Owner = "Wixely", Repository = "Example" }, StartMinimized = mode };

        Assert.Equal(valid, entry.Validate().Count == 0);
    }

    private sealed class FakeStartupRegistry : IStartupRegistry
    {
        public Dictionary<string, string> Values { get; } = [];
        public HashSet<string> DisabledInTaskManager { get; } = [];

        public string? Read(string name) => Values.TryGetValue(name, out var command) && !DisabledInTaskManager.Contains(name) ? command : null;

        public void Write(string name, string command)
        {
            Values[name] = command;
            DisabledInTaskManager.Remove(name);
        }

        public void Remove(string name) => Values.Remove(name);
    }
}
