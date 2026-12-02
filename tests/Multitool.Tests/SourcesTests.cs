using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using Multitool.Core;
using Multitool.Engine;
using Xunit;

namespace Multitool.Tests;

public sealed class SourcesTests
{
    [Theory]
    [InlineData("PowerToysUserSetup-*-x64.exe", "PowerToysUserSetup-0.102.3101.0-x64.exe", true)]
    [InlineData("PowerToysUserSetup-*-x64.exe", "PowerToysUserSetup-0.102.3101.0-arm64.exe", false)]
    [InlineData("7z*-x64.exe", "7z2606-x64.exe", true)]
    [InlineData("tool-?.zip", "tool-1.zip", true)]
    [InlineData("tool-?.zip", "tool-12.zip", false)]
    public void Globs_match_whole_names_ignoring_case(string pattern, string name, bool expected) =>
        Assert.Equal(expected, Glob.Matches(pattern, name.ToUpperInvariant()));

    [Fact]
    public void Wildcard_artifacts_select_assets_with_extra_version_parts()
    {
        var entry = new CatalogEntry { Id = "user.microsoft.powertoys", Name = "PowerToys", Provider = new ProviderSpec { Owner = "microsoft", Repository = "PowerToys" }, Artifact = "PowerToysUserSetup-*-x64.exe" };
        var release = new ReleaseInfo("v0.102.3101", ReleaseVersion.Parse("0.102.3101"), false,
        [
            Asset("PowerToysSetup-0.102.3101.0-x64.exe"),
            Asset("PowerToysUserSetup-0.102.3101.0-arm64.exe"),
            Asset("PowerToysUserSetup-0.102.3101.0-x64.exe")
        ]);

        Assert.Empty(entry.Validate());
        Assert.Equal("PowerToysUserSetup-0.102.3101.0-x64.exe", ReleaseSelector.FindAsset(entry, release, "win-x64")?.Name);
    }

    [Theory]
    [InlineData("bat-v0.26.1-x86_64-pc-windows-msvc.zip", "v0.26.1", "bat-{tag}-x86_64-pc-windows-msvc.zip")]
    [InlineData("ripgrep-16.0.0-x86_64-pc-windows-msvc.zip", "16.0.0", "ripgrep-{version}-x86_64-pc-windows-msvc.zip")]
    [InlineData("PowerToysUserSetup-0.102.3101.0-x64.exe", "v0.102.3101", "PowerToysUserSetup-*-x64.exe")]
    [InlineData("7z2606-x64.exe", "26.06", "7z*-x64.exe")]
    [InlineData("tool-build-2024.11.3-win.zip", "nightly", "tool-build-*-win.zip")]
    public void Detection_turns_versions_into_tokens_or_wildcards(string asset, string tag, string pattern)
    {
        var version = ReleaseVersion.TryParse(tag, out var parsed) ? parsed : ReleaseVersion.Parse("0.0");
        Assert.Equal(pattern, GitHubDetector.PatternFor(asset, new ReleaseInfo(tag, version, false, [])));
    }

    [Theory]
    [InlineData("microsoft/PowerToys", "microsoft", "PowerToys")]
    [InlineData("https://github.com/BurntSushi/ripgrep", "BurntSushi", "ripgrep")]
    [InlineData("https://github.com/sharkdp/bat/releases/latest", "sharkdp", "bat")]
    [InlineData("github.com/ip7z/7zip.git", "ip7z", "7zip")]
    public void Repository_text_is_understood(string text, string owner, string repository)
    {
        Assert.True(GitHubDetector.TryParse(text, out var parsedOwner, out var parsedRepository));
        Assert.Equal((owner, repository), (parsedOwner, parsedRepository));
    }

    [Theory]
    [InlineData("url", "http://example.com/file.zip", null, null, false)]
    [InlineData("url", "https://example.com/file.zip", null, null, true)]
    [InlineData("json", "https://example.com/api", null, null, false)]
    [InlineData("json", "https://example.com/api", "a.b", null, true)]
    [InlineData("html", "https://example.com/", null, "v(\\d+)", false)]
    [InlineData("html", "https://example.com/", null, "v(?<version>\\d+)", true)]
    public void Web_sources_are_validated(string kind, string url, string? downloadPath, string? version, bool valid)
    {
        var source = new ProviderSpec { Kind = kind, Address = url, DownloadPath = downloadPath, Version = version };

        Assert.Equal(valid, !source.Problems("item").Any());
    }

    [Fact]
    public void Json_paths_follow_properties_and_indexes()
    {
        using var document = JsonDocument.Parse("""{ "IDS": [ { "downloadInfo": { "Version": "582.78", "DownloadURL": "https://example.com/driver.exe" } } ] }""");

        Assert.Equal("582.78", WebSourceProvider.Select(document.RootElement, "IDS[0].downloadInfo.Version")?.GetString());
        Assert.Null(WebSourceProvider.Select(document.RootElement, "IDS[3].downloadInfo.Version"));
        Assert.Null(WebSourceProvider.Select(document.RootElement, "missing.path"));
    }

    [Fact]
    public async Task Html_source_finds_the_link_resolves_it_and_reads_the_version()
    {
        var web = new StubWeb()
            .Page("https://www.example.org/download.html", """
                <html><body>
                  <a href="a/7z2301-x64.exe">old</a>
                  <table><tr><td><a class="dl" href="a/7z2606-x64.exe">Download</a></td></tr></table>
                </body></html>
                """)
            .File("https://www.example.org/a/7z2606-x64.exe", [1, 2, 3]);
        var source = new ProviderSpec { Kind = ProviderSpec.Html, Address = "https://www.example.org/download.html", Select = "a.dl", Version = "7z(?<version>\\d+)-x64" };

        var release = Assert.Single(await new WebSourceProvider(web.Client).ListReleasesAsync(source, "7-Zip", CancellationToken.None));

        Assert.Equal("2606.0", release.Version.ToString());
        Assert.Equal("7z2606-x64.exe", release.Assets[0].Name);
        Assert.Equal("https://www.example.org/a/7z2606-x64.exe", release.Assets[0].DownloadUri.ToString());
        Assert.Equal(3, release.Assets[0].Length);
    }

    [Fact]
    public async Task Url_source_uses_Last_Modified_when_there_is_no_version_pattern()
    {
        var web = new StubWeb().File("https://download.example.com/files/Suite.zip", [1], lastModified: new DateTimeOffset(2026, 11, 5, 20, 32, 43, TimeSpan.Zero));
        var source = new ProviderSpec { Kind = ProviderSpec.Url, Address = "https://download.example.com/files/Suite.zip" };

        var release = Assert.Single(await new WebSourceProvider(web.Client).ListReleasesAsync(source, "Suite", CancellationToken.None));

        Assert.Equal("2026.11.5", release.Version.ToString());
        Assert.Equal("Suite.zip", release.Assets[0].Name);
    }

    [Fact]
    public async Task Json_source_reads_the_download_and_version()
    {
        var web = new StubWeb()
            .Page("https://api.example.com/lookup", """{ "IDS": [ { "downloadInfo": { "Version": "582.78", "DownloadURL": "https://dl.example.com/582.78-driver.exe" } } ] }""")
            .File("https://dl.example.com/582.78-driver.exe", [9, 9]);
        var source = new ProviderSpec { Kind = ProviderSpec.Json, Address = "https://api.example.com/lookup", DownloadPath = "IDS[0].downloadInfo.DownloadURL", VersionPath = "IDS[0].downloadInfo.Version" };

        var release = Assert.Single(await new WebSourceProvider(web.Client).ListReleasesAsync(source, "Driver", CancellationToken.None));

        Assert.Equal("582.78", release.Version.ToString());
        Assert.Equal("582.78-driver.exe", release.Assets[0].Name);
    }

    [Fact]
    public async Task A_page_without_a_matching_link_says_so()
    {
        var web = new StubWeb().Page("https://www.example.org/", "<html><body><a href='/about'>About</a></body></html>");
        var source = new ProviderSpec { Kind = ProviderSpec.Html, Address = "https://www.example.org/", Match = "\\.exe$" };

        var error = await Assert.ThrowsAsync<ProviderException>(() => new WebSourceProvider(web.Client).ListReleasesAsync(source, "Tool", CancellationToken.None));

        Assert.Contains("nothing on the page matched", error.Message);
    }

    [Fact]
    public async Task Web_source_app_installs_with_a_computed_checksum()
    {
        using var fixture = new EngineFixture();
        var zip = new MemoryStream();
        using (var archive = new ZipArchive(zip, ZipArchiveMode.Create, leaveOpen: true))
            EngineFixture.WriteEntry(archive, "Tool/Tool.exe", "MZ tool");
        var web = new StubWeb().File("https://tools.example.com/Tool-2.1.zip", zip.ToArray());
        var entry = new CatalogEntry
        {
            Id = "user.example.tool",
            Name = "Tool",
            Provider = new ProviderSpec { Kind = ProviderSpec.Url, Address = "https://tools.example.com/Tool-2.1.zip", Version = "Tool-(?<version>[\\d.]+)\\.zip" },
            Adopted = true
        };
        Assert.Empty(entry.Validate());
        var engine = new TransactionEngine(fixture.Paths, new ReleaseProviderFactory(web.Client), fixture.Health, fixture.Processes, "win-x64");
        var releases = await new ReleaseProviderFactory(web.Client).For(entry.Provider).ListReleasesAsync(entry.Provider, entry.Name, CancellationToken.None);
        var candidate = ReleaseSelector.SelectLatest(entry, releases, "win-x64")!;

        var prepared = await engine.PrepareAsync(entry, candidate, null, CancellationToken.None);
        await engine.ApplyAsync(prepared, null, CancellationToken.None);

        Assert.False(prepared.DigestPublished);
        Assert.Equal("2.1", new RegistryStore(fixture.Paths).Find(entry.Id)?.Version);
        Assert.True(File.Exists(Path.Combine(fixture.Paths.ProgramsRoot, "Tool", "versions", "2.1", "Tool.exe")));
    }

    [Fact]
    public async Task User_apps_can_be_added_and_removed_until_installed()
    {
        using var fixture = new EngineFixture();
        fixture.Publish("1.0.0");
        var service = new MultitoolService(fixture.Paths, fixture.Engine, new ReleaseProviderFactory(new HttpClient()), fixture.Processes);
        service.Start();

        service.AddUserApp(fixture.Entry with { Adopted = false });
        var added = service.Inventory().Single(app => app.Entry.Id == EngineFixture.AppId);
        Assert.True(added.Entry.Adopted);
        Assert.Equal("user", added.Entry.Source);

        await service.CheckForUpdatesAsync(CancellationToken.None);
        var prepared = await service.PrepareAsync(EngineFixture.AppId, null, CancellationToken.None);
        await service.ApplyAsync(prepared, null, CancellationToken.None);
        Assert.Throws<OperationFailedException>(() => service.RemoveUserApp(EngineFixture.AppId));

        await service.UninstallAsync(EngineFixture.AppId, CancellationToken.None);
        service.RemoveUserApp(EngineFixture.AppId);
        Assert.DoesNotContain(service.Inventory(), app => app.Entry.Id == EngineFixture.AppId);
        Assert.Throws<OperationFailedException>(() => service.RemoveUserApp("wixely.shade"));
    }

    private static ReleaseAsset Asset(string name) => new(name, 1, null, new Uri("https://example.invalid/" + name));
}

/// <summary>An in-memory web: pages and files by address, answering GET and HEAD like a server would.</summary>
public sealed class StubWeb : HttpMessageHandler
{
    private readonly Dictionary<string, (byte[] Body, string Type, DateTimeOffset? LastModified)> resources = [];

    public HttpClient Client => new(this);

    public StubWeb Page(string address, string body) => Add(address, Encoding.UTF8.GetBytes(body), "text/html", null);

    public StubWeb Json(string address, string body) => Add(address, Encoding.UTF8.GetBytes(body), "application/json", null);

    public StubWeb File(string address, byte[] body, DateTimeOffset? lastModified = null) => Add(address, body, "application/octet-stream", lastModified);

    private StubWeb Add(string address, byte[] body, string type, DateTimeOffset? lastModified)
    {
        resources[address] = (body, type, lastModified);
        return this;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!resources.TryGetValue(request.RequestUri!.ToString(), out var resource))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request });

        var content = new ByteArrayContent(request.Method == HttpMethod.Head ? [] : resource.Body);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(resource.Type);
        content.Headers.ContentLength = resource.Body.Length;
        content.Headers.LastModified = resource.LastModified;
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content, RequestMessage = request });
    }
}
