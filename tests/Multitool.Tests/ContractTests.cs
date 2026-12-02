using System.Text.Json.Nodes;
using Multitool.Core;
using Multitool.Engine;
using Xunit;

namespace Multitool.Tests;

public sealed class ContractTests
{
    private static CatalogEntry Valid() => new()
    {
        Id = "wixely.example",
        Name = "Example",
        Provider = new ProviderSpec { Owner = "Wixely", Repository = "Example" },
        ConfigFiles = ["Example.json"],
        ConfigLocations = ["local-app-data:Example/settings.json"]
    };

    private static ReleaseInfo Release(string tag) => new(tag, ReleaseVersion.Parse(tag), false, []);

    [Fact]
    public void Default_entry_is_valid() => Assert.Empty(Valid().Validate());

    [Theory]
    [InlineData("local-app-data:../Escape")]
    [InlineData("local-app-data:C:/Windows")]
    [InlineData("local-app-data:%TEMP%/x")]
    [InlineData("C:/Users/me/config")]
    [InlineData("network:share/config")]
    [InlineData("local-app-data:Programs/Wixely/Example")]
    [InlineData("local-app-data:Wixely/Multitool")]
    [InlineData("local-app-data:Wixely\\Example")]
    public void Unsafe_config_locations_are_rejected(string location) =>
        Assert.NotEmpty((Valid() with { ConfigLocations = [location] }).Validate());

    [Theory]
    [InlineData("../Example.exe")]
    [InlineData("C:/Example.exe")]
    [InlineData("Example.cmd")]
    [InlineData("bin/NUL.exe")]
    public void Unsafe_executables_are_rejected(string executable) =>
        Assert.NotEmpty((Valid() with { Executable = executable }).Validate());

    [Theory]
    [InlineData("../Example.json")]
    [InlineData("C:/Example.json")]
    public void Unsafe_config_files_are_rejected(string file) =>
        Assert.NotEmpty((Valid() with { ConfigFiles = [file] }).Validate());

    [Theory]
    [InlineData("--exit", true)]
    [InlineData("-q", true)]
    [InlineData("--exit && del *", false)]
    [InlineData("--settings=C:/x", false)]
    [InlineData("exit", false)]
    public void Exit_arguments_must_be_plain_options(string argument, bool valid) =>
        Assert.Equal(valid, (Valid() with { ExitArguments = [argument] }).Validate().Count == 0);

    [Fact]
    public void Tray_apps_declare_their_exit_command_and_portsnuffer_is_elevated()
    {
        var entries = BuiltIn().ToDictionary(entry => entry.Id);

        Assert.All(new[] { "wixely.shade", "wixely.bantz", "wixely.cursorgoblin" }, id =>
        {
            Assert.Equal(["--exit"], entries[id].ExitArguments);
            Assert.Equal(MinimizeMode.Tray, entries[id].StartMinimized);
        });
        Assert.All(new[] { "wixely.kino", "wixely.portsnuffer", "wixely.mcphub" }, id => Assert.Equal(MinimizeMode.Taskbar, entries[id].StartMinimized));
        Assert.True(entries["wixely.portsnuffer"].Elevated);
    }

    [Theory]
    [InlineData("http://example.com/healthz", false)]
    [InlineData("http://127.0.0.1:5090/healthz", true)]
    [InlineData("http://localhost:5090/healthz", true)]
    public void Http_health_checks_must_stay_on_this_machine(string url, bool valid) =>
        Assert.Equal(valid, (Valid() with { Health = new HealthPolicy { Mode = HealthMode.Http, Url = url } }).Validate().Count == 0);

    [Fact]
    public void Artifact_tokens_expand()
    {
        var entry = Valid() with { Artifact = "{name}-{os}-{arch}-{rid}-{tag}-{version}.zip" };

        Assert.Equal("Example-win-x64-win-x64-v1.2.0-1.2.0.zip", entry.ArtifactNameFor(Release("v1.2.0"), "win-x64"));
    }

    [Theory]
    [InlineData("wixely.shade", "v1.2.4", "Shade-1.2.4-win-x64.zip")]
    [InlineData("wixely.bantz", "v0.5.3", "bantz-v0.5.3-win-x64.exe")]
    [InlineData("wixely.kino", "v0.2.0", "kino-v0.2.0-win-x64.exe")]
    [InlineData("wixely.portsnuffer", "v1.2.1", "portsnuffer-v1.2.1-win-x64.exe")]
    [InlineData("wixely.cursorgoblin", "v1.0.5", "CursorGoblin-v1.0.5-win-x64.zip")]
    [InlineData("wixely.mcphub", "v0.15.1", "MCPHub-win-x64-v0.15.1.zip")]
    public void Built_in_entries_match_published_release_assets(string id, string tag, string asset)
    {
        var entry = BuiltIn().Single(entry => entry.Id == id);

        Assert.Equal(asset, entry.ArtifactNameFor(Release(tag), "win-x64"));
    }

    [Fact]
    public void Every_built_in_app_has_passed_adoption()
    {
        var entries = BuiltIn();

        Assert.Equal(6, entries.Count);
        Assert.All(entries, entry => Assert.True(entry.Adopted, entry.Id));
    }

    [Fact]
    public void Process_names_default_to_the_installed_executable()
    {
        Assert.Equal(["Bantz"], Valid().ProcessNamesFor("Bantz.exe"));
        Assert.Equal(["Custom"], (Valid() with { ProcessNames = ["Custom"] }).ProcessNamesFor("Bantz.exe"));
    }

    [Theory]
    [InlineData("v1.2.3", "1.2.3")]
    [InlineData("1.2", "1.2")]
    [InlineData("2.0.0-beta.1+build.5", "2.0.0-beta.1")]
    public void Versions_parse(string text, string expected) => Assert.Equal(expected, ReleaseVersion.Parse(text).ToString());

    [Fact]
    public void Prerelease_sorts_before_release()
    {
        Assert.True(ReleaseVersion.Parse("2.0.0-beta") < ReleaseVersion.Parse("2.0.0"));
        Assert.True(ReleaseVersion.Parse("2.0.0-beta") > ReleaseVersion.Parse("1.9.9"));
    }

    [Fact]
    public void Stable_channel_skips_prereleases_and_missing_artifacts()
    {
        var entry = Valid() with { Artifact = "Example-{version}-{rid}.zip" };
        static ReleaseInfo WithAssets(string version, bool prerelease, params string[] assets) => new(
            "v" + version, ReleaseVersion.Parse(version), prerelease,
            assets.Select(name => new ReleaseAsset(name, 1, null, new Uri("https://example.invalid/" + name))).ToList());

        var releases = new[]
        {
            WithAssets("3.0.0", true, "Example-3.0.0-win-x64.zip"),
            WithAssets("2.0.0", false, "Example-2.0.0-win-arm64.zip"),
            WithAssets("1.5.0", false, "Example-1.5.0-win-x64.zip"),
        };

        Assert.Equal("1.5.0", ReleaseSelector.SelectLatest(entry, releases, "win-x64")?.Version.ToString());
        Assert.Equal("3.0.0", ReleaseSelector.SelectLatest(entry with { Channel = ReleaseChannel.Prerelease }, releases, "win-x64")?.Version.ToString());
    }

    [Theory]
    [InlineData("sha256:ABCDEF0123456789abcdef0123456789abcdef0123456789abcdef0123456789", true)]
    [InlineData("abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789", true)]
    [InlineData("sha1:abcdef", false)]
    [InlineData(null, false)]
    public void GitHub_digests_parse(string? value, bool valid) =>
        Assert.Equal(valid, GitHubReleaseProvider.ParseDigest(value) is not null);

    [Fact]
    public void Checksum_files_are_matched_by_asset_name()
    {
        var a = new string('a', 64);
        var b = new string('b', 64);
        var sums = $"{a}  Shade-1.2.4-win-x64-aot.zip\n{b} *Shade-1.2.4-win-x64.zip\n";

        Assert.Equal(b, GitHubReleaseProvider.ParseChecksumFile(sums, "Shade-1.2.4-win-x64.zip"));
        Assert.Null(GitHubReleaseProvider.ParseChecksumFile(sums, "Other.zip"));
        Assert.Equal(a, GitHubReleaseProvider.ParseChecksumFile(a + "\n", "anything.exe"));
    }

    [Fact]
    public void Config_merge_keeps_user_values_adds_defaults_and_keeps_retired_keys()
    {
        var user = JsonNode.Parse("""{ "theme": "dark", "server": { "port": 7000 }, "retired": 1, "list": [1] }""");
        var defaults = JsonNode.Parse("""{ "theme": "light", "server": { "port": 5000, "host": "localhost" }, "list": [1, 2], "added": true }""");

        var merged = ConfigMerger.Merge(user, defaults)!.AsObject();

        Assert.Equal("dark", (string?)merged["theme"]);
        Assert.Equal(7000, (int?)merged["server"]!["port"]);
        Assert.Equal("localhost", (string?)merged["server"]!["host"]);
        Assert.Equal(1, (int?)merged["retired"]);
        Assert.Single(merged["list"]!.AsArray());
        Assert.True((bool?)merged["added"]);
    }

    [Fact]
    public void Config_merge_takes_the_new_shape_when_a_section_changes_type()
    {
        var merged = ConfigMerger.Merge(JsonNode.Parse("""{ "server": "old" }"""), JsonNode.Parse("""{ "server": { "port": 1 } }"""))!;

        Assert.Equal(1, (int?)merged["server"]!["port"]);
    }

    [Fact]
    public void Unreadable_or_non_json_settings_are_carried_unchanged()
    {
        var root = Directory.CreateTempSubdirectory("multitool-tests-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(root, "old.json"), "{ not json");
            File.WriteAllText(Path.Combine(root, "new.json"), """{ "a": 1 }""");
            ConfigMerger.Carry(Path.Combine(root, "old.json"), Path.Combine(root, "new.json"));

            Assert.Equal("{ not json", File.ReadAllText(Path.Combine(root, "new.json")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Catalog_entries_validate_their_provider() =>
        Assert.NotEmpty((Valid() with { Provider = new ProviderSpec { Kind = ProviderSpec.GitHub, Owner = "../evil", Repository = "x" } }).Validate());

    private static IReadOnlyList<CatalogEntry> BuiltIn()
    {
        var root = Path.Combine(Path.GetTempPath(), "multitool-tests", Guid.NewGuid().ToString("N"));
        var (entries, errors) = new CatalogLoader(MultitoolPaths.Isolated(root)).Load();
        Assert.Empty(errors);
        return entries;
    }
}
