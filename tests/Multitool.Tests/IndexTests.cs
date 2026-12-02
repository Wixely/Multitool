using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Multitool.Core;
using Multitool.Engine;
using Xunit;

namespace Multitool.Tests;

public sealed class IndexTests : IDisposable
{
    private const string TeamIndex = "https://raw.githubusercontent.com/example/tools/HEAD/indexes/installers.json";

    private readonly string root = Directory.CreateTempSubdirectory("multitool-index-").FullName;
    private readonly MultitoolPaths paths;
    private readonly StubWeb web = new();

    public IndexTests() => paths = MultitoolPaths.Isolated(root);

    [Fact]
    public void The_default_listings_are_built_in_and_every_item_is_valid()
    {
        var sources = new SoftwareIndexes(paths, http: null).Cached();

        Assert.Equal(SoftwareIndexes.Defaults, sources.Select(source => source.Url));
        Assert.All(sources, source =>
        {
            Assert.Equal("built in", source.Origin);
            Assert.Empty(source.Problems);
            Assert.NotEmpty(source.Items);
        });
        var items = sources.SelectMany(source => source.Items).ToList();
        Assert.Contains(items, item => item.Id == "sysinternals-suite" && !item.IsInstaller);
        Assert.Contains(items, item => item.Id == "nvidia-geforce-rtx-driver" && item.IsInstaller);
    }

    [Theory]
    [InlineData("https://github.com/example/tools/blob/main/indexes/apps.json", "https://raw.githubusercontent.com/example/tools/main/indexes/apps.json")]
    [InlineData("https://raw.githubusercontent.com/example/tools/main/my-index.json", "https://raw.githubusercontent.com/example/tools/main/my-index.json")]
    [InlineData("https://example.org/index.json", "https://example.org/index.json")]
    public void Index_addresses_become_raw_file_addresses(string typed, string expected) =>
        Assert.Equal([expected], SoftwareIndexes.Normalize(typed));

    [Fact]
    public void A_repository_offers_its_conventional_index_files() =>
        Assert.Equal(
            ["https://raw.githubusercontent.com/example/tools/HEAD/indexes/apps.json", TeamIndex],
            SoftwareIndexes.Normalize("github.com/example/tools"));

    [Fact]
    public void A_raw_index_address_is_viewed_on_its_GitHub_page() =>
        Assert.Equal("https://github.com/example/tools/blob/main/indexes/apps.json",
            SoftwareIndexes.ViewAddress("https://raw.githubusercontent.com/example/tools/main/indexes/apps.json"));

    [Fact]
    public void Templates_are_readable_json_of_the_entry()
    {
        var item = new IndexItem { Id = "notepad-plus-plus", Name = "Notepad++", Kind = IndexItemKind.App, Source = new ProviderSpec { Owner = "notepad-plus-plus", Repository = "notepad-plus-plus" }, Asset = "npp.{version}.portable.x64.zip", Executable = "notepad++.exe" };

        var entry = MultitoolService.Template(item.ToCatalogEntry());

        Assert.Contains("\"executable\": \"notepad++.exe\"", entry);
        Assert.Contains("\"id\": \"index.notepad-plus-plus\"", entry);
        Assert.Contains("\"asset\": \"npp.{version}.portable.x64.zip\"", MultitoolService.Template(item));
        Assert.Equal("https://github.com/notepad-plus-plus/notepad-plus-plus", MultitoolService.SourcePage(item.Source));
    }

    [Fact]
    public void Plain_http_is_not_an_index_address() => Assert.Empty(SoftwareIndexes.Normalize("http://example.org/index.json"));

    [Fact]
    public async Task Adding_a_repository_adds_the_listings_it_publishes()
    {
        web.Json(TeamIndex, Listing("Team tools", Installer("wireshark", "Wireshark")));
        var indexes = new SoftwareIndexes(paths, web.Client);

        var added = await indexes.AddAsync("example/tools", CancellationToken.None);

        Assert.Equal([TeamIndex], added);
        var again = new SoftwareIndexes(paths, http: null);
        Assert.Equal([.. SoftwareIndexes.Defaults, TeamIndex], again.Urls());
        var team = again.Cached().Single(source => source.Url == TeamIndex);
        Assert.Equal("saved copy", team.Origin);
        Assert.Equal("Team tools", Assert.Single(team.Items).IndexName);
    }

    [Fact]
    public async Task Something_that_is_not_a_listing_is_refused()
    {
        web.Json("https://example.org/index.json", "{ \"schema\": 1, \"items\": [] }");
        var indexes = new SoftwareIndexes(paths, web.Client);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => indexes.AddAsync("https://example.org/index.json", CancellationToken.None));

        Assert.Contains("no name", error.Message);
        Assert.Equal(SoftwareIndexes.Defaults, indexes.Urls());
    }

    [Fact]
    public async Task An_unreachable_index_keeps_its_saved_copy()
    {
        web.Json(TeamIndex, Listing("Team tools", Installer("wireshark", "Wireshark")));
        var indexes = new SoftwareIndexes(paths, web.Client);
        await indexes.AddAsync(TeamIndex, CancellationToken.None);

        var offline = new SoftwareIndexes(paths, new StubWeb().Client);
        var team = (await offline.RefreshAsync(CancellationToken.None)).Single(source => source.Url == TeamIndex);

        Assert.Equal("saved copy", team.Origin);
        Assert.Single(team.Items);
        Assert.Contains("404", Assert.Single(team.Problems));
    }

    [Fact]
    public void A_bad_item_is_dropped_without_hiding_the_rest()
    {
        var listing = JsonSerializer.Deserialize(Listing("Mixed", Installer("good", "Good"), Installer("Bad Id", "Bad")), MultitoolJson.Default.SoftwareIndex)!;

        var (items, problems) = listing.Resolve(TeamIndex);

        Assert.Equal("good", Assert.Single(items).Id);
        Assert.Contains(problems, problem => problem.Contains("Bad Id"));
    }

    [Fact]
    public void Removing_and_restoring_the_default_indexes()
    {
        var indexes = new SoftwareIndexes(paths, http: null);

        indexes.Remove(SoftwareIndexes.Defaults[1]);
        Assert.Equal([SoftwareIndexes.Defaults[0]], indexes.Urls());

        indexes.RestoreDefaults();
        Assert.Equal(SoftwareIndexes.Defaults.Order(), indexes.Urls().Order());
    }

    [Fact]
    public void Search_matches_every_word_across_name_publisher_and_tags()
    {
        var item = new IndexItem { Id = "nvidia-driver", Name = "NVIDIA driver", Publisher = "NVIDIA", Summary = "Graphics driver", Tags = ["gpu", "geforce"] };

        Assert.True(item.Matches("nvidia gpu"));
        Assert.True(item.Matches("GeForce"));
        Assert.False(item.Matches("nvidia chrome"));
    }

    [Fact]
    public void An_app_becomes_an_adopted_library_entry()
    {
        var item = new IndexItem
        {
            Id = "notepad-plus-plus",
            Name = "Notepad++",
            Kind = IndexItemKind.App,
            Source = new ProviderSpec { Owner = "notepad-plus-plus", Repository = "notepad-plus-plus" },
            Asset = "npp.{version}.portable.x64.zip",
            Executable = "notepad++.exe"
        };

        var entry = item.ToCatalogEntry();

        Assert.Empty(item.Validate());
        Assert.Equal("index.notepad-plus-plus", entry.Id);
        Assert.True(entry.Adopted);
        Assert.Empty(entry.Validate());
    }

    [Fact]
    public void An_app_without_an_executable_is_invalid() =>
        Assert.Contains(new IndexItem { Id = "tool", Name = "Tool", Kind = IndexItemKind.App, Source = new ProviderSpec { Kind = ProviderSpec.Url, Address = "https://example.org/tool.zip" } }.Validate(),
            problem => problem.Contains("executable"));

    [Fact]
    public async Task Run_once_downloads_verifies_and_starts_only_on_request()
    {
        var bytes = Encoding.ASCII.GetBytes("MZ setup program");
        Serve("https://example.org/setup.exe", bytes);
        var (runner, processes) = Runner();

        var prepared = await runner.PrepareAsync(WebInstaller("https://example.org/setup.exe"), null, CancellationToken.None);

        Assert.Empty(processes.Started);
        Assert.Equal("setup.exe", prepared.FileName);
        Assert.False(prepared.DigestPublished);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), prepared.Sha256);

        runner.Run(prepared);
        Assert.Equal([prepared.File], processes.Started);
    }

    [Fact]
    public async Task An_installer_changed_after_verification_is_not_run()
    {
        Serve("https://example.org/setup.exe", Encoding.ASCII.GetBytes("MZ setup program"));
        var (runner, processes) = Runner();
        var prepared = await runner.PrepareAsync(WebInstaller("https://example.org/setup.exe"), null, CancellationToken.None);

        File.WriteAllText(prepared.File, "MZ something else");

        Assert.Throws<PackageRejectedException>(() => runner.Run(prepared));
        Assert.Empty(processes.Started);
    }

    [Theory]
    [InlineData("https://example.org/tools.zip", "PK archive")]
    [InlineData("https://example.org/setup.ps1", "Write-Host hi")]
    public async Task Only_setup_programs_are_run(string address, string content)
    {
        Serve(address, Encoding.ASCII.GetBytes(content));
        var (runner, _) = Runner();

        var error = await Assert.ThrowsAsync<OperationFailedException>(() => runner.PrepareAsync(WebInstaller(address), null, CancellationToken.None));

        Assert.Contains("only runs .exe and .msi", error.Message);
        Assert.False(Directory.Exists(paths.InstallerDirectory) && Directory.EnumerateFileSystemEntries(paths.InstallerDirectory).Any());
    }

    [Fact]
    public async Task A_file_that_only_claims_to_be_a_program_is_rejected()
    {
        Serve("https://example.org/setup.exe", Encoding.ASCII.GetBytes("<html>not found</html>"));
        var (runner, _) = Runner();

        await Assert.ThrowsAsync<PackageRejectedException>(() => runner.PrepareAsync(WebInstaller("https://example.org/setup.exe"), null, CancellationToken.None));
        Assert.Empty(Directory.EnumerateFileSystemEntries(paths.InstallerDirectory));
    }

    private void Serve(string address, byte[] body) => web.File(address, body, DateTimeOffset.Parse("2026-11-20T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture));

    private (InstallerRunner Runner, FakeProcesses Processes) Runner()
    {
        var processes = new FakeProcesses();
        return (new InstallerRunner(paths, new ReleaseProviderFactory(web.Client), processes, "win-x64"), processes);
    }

    private static IndexItem WebInstaller(string address) => new()
    {
        Id = "setup",
        Name = "Setup",
        Kind = IndexItemKind.Installer,
        Source = new ProviderSpec { Kind = ProviderSpec.Url, Address = address }
    };

    private static string Installer(string id, string name) =>
        $$"""{ "id": "{{id}}", "name": "{{name}}", "summary": "s", "source": { "kind": "url", "url": "https://example.org/{{id}}.exe" } }""";

    private static string Listing(string name, params string[] items) =>
        $$"""{ "schema": 1, "name": "{{name}}", "kind": "installer", "items": [{{string.Join(",", items)}}] }""";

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
