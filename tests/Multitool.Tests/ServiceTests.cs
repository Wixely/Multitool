using System.Text.Json;
using Multitool.Core;
using Multitool.Engine;
using Xunit;

namespace Multitool.Tests;

public sealed class ServiceTests
{
    [Fact]
    public async Task User_catalog_entry_flows_from_check_to_installed()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");
        Directory.CreateDirectory(fixture.Paths.DataRoot);
        File.WriteAllText(fixture.Paths.UserCatalogFile, JsonSerializer.Serialize(new Catalog { Apps = [fixture.Entry] }, MultitoolJson.Default.Catalog));
        var service = new MultitoolService(fixture.Paths, fixture.Engine, new ReleaseProviderFactory(new HttpClient()), fixture.Processes);

        Assert.Empty(service.Start());
        Assert.Equal(AppState.NotInstalled, Status(service).State);
        Assert.Equal("user", Status(service).Entry.Source);

        await service.CheckForUpdatesAsync(CancellationToken.None);
        Assert.Equal(AppState.Available, Status(service).State);

        var prepared = await service.PrepareAsync(EngineFixture.AppId, null, CancellationToken.None);
        await service.ApplyAsync(prepared, null, CancellationToken.None);
        Assert.Equal(AppState.UpToDate, Status(service).State);

        fixture.Publish("1.1.0");
        await service.CheckForUpdatesAsync(CancellationToken.None);
        Assert.Equal(AppState.UpdateAvailable, Status(service).State);
        Assert.Contains(service.History(), journal => journal.State == JournalState.Committed);

        service.Launch(EngineFixture.AppId);
        Assert.EndsWith(Path.Combine("versions", "1.0.0", "Example.exe"), fixture.Processes.Started.Single());
    }

    [Fact]
    public async Task Provider_failure_is_reported_without_affecting_installed_state()
    {
        using var fixture = new EngineFixture();
        Directory.CreateDirectory(fixture.Paths.DataRoot);
        File.WriteAllText(fixture.Paths.UserCatalogFile, JsonSerializer.Serialize(new Catalog { Apps = [fixture.Entry] }, MultitoolJson.Default.Catalog));
        var service = new MultitoolService(fixture.Paths, fixture.Engine, new ReleaseProviderFactory(new HttpClient()), fixture.Processes);
        service.Start();

        await service.CheckForUpdatesAsync(CancellationToken.None);

        Assert.Equal(AppState.Unavailable, Status(service).State);
        Assert.Contains("releases.json", Status(service).Problem);
    }

    [Fact]
    public async Task Process_health_fails_when_the_app_exits()
    {
        var processes = new FakeProcesses { Running = false };
        var checker = new HealthChecker(new HttpClient(), processes);

        var result = await checker.CheckAsync(new HealthPolicy { Mode = HealthMode.Process, TimeoutSeconds = 1 }, new InstalledRecord { Name = "Example" }, CancellationToken.None);

        Assert.False(result.Healthy);
        Assert.Contains("exited", result.Message);
    }

    [Fact]
    public async Task Http_health_waits_for_a_successful_answer()
    {
        var answers = new Queue<System.Net.HttpStatusCode>([System.Net.HttpStatusCode.ServiceUnavailable, System.Net.HttpStatusCode.OK]);
        var checker = new HealthChecker(new HttpClient(new StubHandler(() => answers.Count > 1 ? answers.Dequeue() : answers.Peek())), new FakeProcesses());

        var result = await checker.CheckAsync(new HealthPolicy { Mode = HealthMode.Http, Url = "http://127.0.0.1:5090/healthz", TimeoutSeconds = 5 }, new InstalledRecord { Name = "Example" }, CancellationToken.None);

        Assert.True(result.Healthy);
    }

    private sealed class StubHandler(Func<System.Net.HttpStatusCode> status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status()));
    }

    private static AppStatus Status(MultitoolService service) => service.Inventory().Single(app => app.Entry.Id == EngineFixture.AppId);
}
