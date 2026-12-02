using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Multitool.Core;
using Multitool.Engine;
using Xunit;

namespace Multitool.Tests;

public sealed class CollectionTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("multitool-collection-").FullName;
    private readonly string releases;
    private readonly List<LocalRelease> published = [];

    public CollectionTests()
    {
        releases = Path.Combine(root, "releases");
        Directory.CreateDirectory(releases);
    }

    private string Folder => Path.Combine(root, "usb");

    [Fact]
    public void A_new_folder_gets_the_layout_and_starts_empty()
    {
        var collection = Collection();

        var (definition, errors) = collection.Load();

        Assert.Empty(errors);
        Assert.True(Directory.Exists(Path.Combine(Folder, "Latest")));
        Assert.True(Directory.Exists(Path.Combine(Folder, "Archive")));
        Assert.True(File.Exists(Path.Combine(Folder, "collection.json")));
        Assert.Empty(definition.Items);
    }

    [Fact]
    public async Task Newer_downloads_replace_Latest_and_the_old_ones_move_to_Archive()
    {
        Publish("1.0.0", "first");
        Define(new CollectionItem { Name = "Tool", Source = Local(), Asset = "tool-{version}.exe" });
        var collection = Collection();

        var first = Assert.Single(await collection.UpdateAsync(null, CancellationToken.None));
        Assert.Equal(CollectionItemState.Current, first.State);
        Assert.Equal("first", Read("Latest", "tool-1.0.0.exe"));

        Publish("1.1.0", "second");
        Assert.Equal(CollectionItemState.UpdateAvailable, Assert.Single(await collection.CheckAsync(CancellationToken.None)).State);
        await collection.UpdateAsync(null, CancellationToken.None);

        Assert.Equal("second", Read("Latest", "tool-1.1.0.exe"));
        Assert.False(File.Exists(Path.Combine(Folder, "Latest", "tool-1.0.0.exe")));
        Assert.Equal("first", Read("Archive", "Tool", "1.0.0", "tool-1.0.0.exe"));
        Assert.Contains("Tool 1.1.0", File.ReadAllText(Path.Combine(Folder, "CONTENTS.txt")));
        Assert.Contains("matched the published checksum", File.ReadAllText(Path.Combine(Folder, "CONTENTS.txt")));
    }

    [Fact]
    public async Task Only_the_configured_number_of_old_versions_are_kept()
    {
        Define(new CollectionItem { Name = "Tool", Source = Local(), Asset = "tool-{version}.exe" }, keepArchived: 2);
        var collection = Collection();
        foreach (var version in new[] { "1.0.0", "1.1.0", "1.2.0", "1.3.0" })
        {
            Publish(version, "build " + version);
            await collection.UpdateAsync(null, CancellationToken.None);
            Thread.Sleep(20); // archive order follows folder times
        }

        var archived = Directory.GetDirectories(Path.Combine(Folder, "Archive", "Tool")).Select(directory => new DirectoryInfo(directory).Name).Order().ToArray();
        Assert.Equal(["1.1.0", "1.2.0"], archived);
        Assert.Equal("build 1.3.0", Read("Latest", "tool-1.3.0.exe"));
    }

    [Fact]
    public async Task The_same_bytes_under_a_new_version_are_not_archived_twice()
    {
        Publish("1.0.0", "same");
        Define(new CollectionItem { Name = "Tool", Source = Local(), Asset = "tool.exe", FileName = "Tool.exe" });
        var collection = Collection();
        await collection.UpdateAsync(null, CancellationToken.None);

        published.Clear();
        Publish("1.0.1", "same", name: "tool.exe");
        await collection.UpdateAsync(null, CancellationToken.None);

        Assert.Equal("1.0.1", collection.State().Items["Tool"].Version);
        Assert.False(Directory.Exists(Path.Combine(Folder, "Archive", "Tool")));
    }

    [Fact]
    public async Task Disabled_items_are_left_alone_and_clashing_names_both_stay()
    {
        Publish("1.0.0", "one", name: "setup.exe");
        Define(
            new CollectionItem { Name = "First", Source = Local(), Asset = "setup.exe" },
            new CollectionItem { Name = "Second", Source = Local(), Asset = "setup.exe" },
            new CollectionItem { Name = "Off", Source = Local(), Asset = "setup.exe", Enabled = false });
        var collection = Collection();

        var results = await collection.UpdateAsync(null, CancellationToken.None);

        Assert.Equal(CollectionItemState.Disabled, results.Single(result => result.Item.Name == "Off").State);
        Assert.True(File.Exists(Path.Combine(Folder, "Latest", "setup.exe")));
        Assert.True(File.Exists(Path.Combine(Folder, "Latest", "Second - setup.exe")));
    }

    [Fact]
    public void Items_can_be_added_without_disturbing_the_others()
    {
        var collection = Collection();
        collection.Load();

        collection.SaveItem(new CollectionItem { Name = "ripgrep", Source = new ProviderSpec { Owner = "BurntSushi", Repository = "ripgrep" }, Asset = "ripgrep-{version}-x86_64-pc-windows-msvc.zip" });

        var (definition, errors) = collection.Load();
        Assert.Empty(errors);
        Assert.Contains(definition.Items, item => item.Name == "ripgrep");
        Assert.Single(definition.Items);
    }

    [Fact]
    public void The_chosen_folder_is_remembered()
    {
        var paths = MultitoolPaths.Isolated(Path.Combine(root, "multitool"));
        var engine = new TransactionEngine(paths, new ReleaseProviderFactory(new HttpClient()), new FakeHealth(), new FakeProcesses(), "win-x64");
        var second = Path.Combine(root, "share");
        var first = new MultitoolService(paths, engine, new ReleaseProviderFactory(new HttpClient()), new FakeProcesses());
        first.AddCollectionFolder(Folder);
        first.AddCollectionFolder(second);
        first.AddCollectionFolder(Folder);

        var again = new MultitoolService(paths, engine, new ReleaseProviderFactory(new HttpClient()), new FakeProcesses());

        Assert.Equal([Path.GetFullPath(Folder), Path.GetFullPath(second)], again.CollectionFolders());
        again.RemoveCollectionFolder(Folder);
        Assert.Equal([Path.GetFullPath(second)], again.CollectionFolders());
        Assert.True(Directory.Exists(Folder), "Forgetting a folder leaves its files alone.");
    }

    [Fact]
    public async Task Removing_an_item_keeps_its_download_in_Archive()
    {
        Publish("1.0.0", "first");
        Define(new CollectionItem { Name = "Tool", Source = Local(), Asset = "tool-{version}.exe" }, new CollectionItem { Name = "Other", Source = Local(), Asset = "tool-{version}.exe" });
        var collection = Collection();
        await collection.UpdateAsync(null, CancellationToken.None);

        Assert.True(collection.RemoveItem("Tool"));

        Assert.False(collection.Contains("Tool"));
        Assert.Null(collection.Held("Tool"));
        Assert.Equal("first", Read("Archive", "Tool", "1.0.0", "tool-1.0.0.exe"));
        Assert.True(collection.Contains("Other"));
    }

    [Fact]
    public async Task The_summary_counts_without_creating_a_missing_folder()
    {
        var missing = new InstallerCollection(Path.Combine(root, "unplugged"), new ReleaseProviderFactory(new HttpClient()), "win-x64");
        Assert.False(missing.Summarize().Available);
        Assert.False(Directory.Exists(missing.Root));

        Publish("1.0.0", "12345");
        Define(new CollectionItem { Name = "Tool", Source = Local(), Asset = "tool-{version}.exe" }, keepArchived: 2);
        var collection = Collection();
        await collection.UpdateAsync(null, CancellationToken.None);
        collection.SetKeepArchived(5);

        var summary = collection.Summarize();
        Assert.Equal((1, 1, 5L, 5), (summary.Items, summary.Collected, summary.LatestBytes, summary.KeepArchived));
        Assert.NotNull(summary.UpdatedAt);
    }

    private InstallerCollection Collection() => new(Folder, new ReleaseProviderFactory(new HttpClient()), "win-x64");

    private ProviderSpec Local() => new() { Kind = ProviderSpec.Local, Path = releases };

    private void Define(params CollectionItem[] items) => Define(items, 3);

    private void Define(CollectionItem item, int keepArchived) => Define([item], keepArchived);

    private void Define(CollectionItem[] items, int keepArchived)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(Path.Combine(Folder, "collection.json"), JsonSerializer.Serialize(new CollectionDefinition { KeepArchived = keepArchived, Items = [.. items] }, MultitoolJson.Default.CollectionDefinition));
    }

    private void Publish(string version, string content, string? name = null)
    {
        name ??= $"tool-{version}.exe";
        var bytes = Encoding.UTF8.GetBytes(content);
        File.WriteAllBytes(Path.Combine(releases, name), bytes);
        published.RemoveAll(release => release.Version == "v" + version);
        published.Add(new LocalRelease { Version = "v" + version, Assets = [new LocalAsset { Name = name, Length = bytes.Length, Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)) }] });
        File.WriteAllText(Path.Combine(releases, "releases.json"), JsonSerializer.Serialize(new LocalReleaseIndex { Releases = published }, MultitoolJson.Default.LocalReleaseIndex));
    }

    private string Read(params string[] parts) => File.ReadAllText(Path.Combine([Folder, .. parts]));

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
