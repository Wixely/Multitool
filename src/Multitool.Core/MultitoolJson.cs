using System.Text.Json;
using System.Text.Json.Serialization;

namespace Multitool.Core;

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    UseStringEnumConverter = true,
    ReadCommentHandling = JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Catalog))]
[JsonSerializable(typeof(InstalledRegistry))]
[JsonSerializable(typeof(ActivePointer))]
[JsonSerializable(typeof(OperationJournal))]
[JsonSerializable(typeof(LocalReleaseIndex))]
[JsonSerializable(typeof(CollectionDefinition))]
[JsonSerializable(typeof(CollectionState))]
[JsonSerializable(typeof(MultitoolSettings))]
[JsonSerializable(typeof(SoftwareIndex))]
public sealed partial class MultitoolJson : JsonSerializerContext;

/// <summary>The <c>releases.json</c> index read by the local folder provider.</summary>
public sealed record LocalReleaseIndex
{
    public List<LocalRelease> Releases { get; set; } = [];
}

public sealed record LocalRelease
{
    public string Version { get; set; } = "";
    public bool Prerelease { get; set; }
    public List<LocalAsset> Assets { get; set; } = [];
}

public sealed record LocalAsset
{
    public string Name { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Length { get; set; }
}

/// <summary>Multitool's own preferences, kept in <c>settings.json</c> beside the registry.</summary>
public sealed record MultitoolSettings
{
    /// <summary>The installer collection folders, such as one on a USB key and one on a network share.</summary>
    public List<string>? CollectionFolders { get; set; }

    /// <summary>The single folder earlier versions kept; read once and carried into <see cref="CollectionFolders"/>.</summary>
    public string? CollectionFolder { get; set; }

    /// <summary>The indexes to search, as https addresses. Null means the default Wixely indexes.</summary>
    public List<string>? Indexes { get; set; }
}
