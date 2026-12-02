using System.Text.Json;
using System.Text.Json.Nodes;

namespace Multitool.Engine;

/// <summary>
/// Carries a settings file beside the executable into a new version, the way MCPHub carries its servers' config.
/// The user's values win, keys the new release adds are filled in from its defaults, and keys the new release
/// no longer ships are kept rather than dropped.
/// </summary>
public static class ConfigMerger
{
    private const long MergeLimit = 4 * 1024 * 1024;
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };
    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>Writes the carried file to <paramref name="target"/>, which holds the new release's default when it ships one.</summary>
    public static void Carry(string previous, string target)
    {
        if (!File.Exists(previous))
            return;

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (File.Exists(target) &&
            previous.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
            new FileInfo(previous).Length <= MergeLimit &&
            TryParse(previous) is JsonObject user &&
            TryParse(target) is JsonObject defaults)
        {
            File.WriteAllText(target, Merge(user, defaults)!.ToJsonString(Indented));
            return;
        }

        // Not JSON, or unreadable: the user's file is kept as it was.
        File.Copy(previous, target, overwrite: true);
    }

    public static JsonNode? Merge(JsonNode? user, JsonNode? defaults)
    {
        if (user is JsonObject userObject && defaults is JsonObject defaultObject)
        {
            var result = (JsonObject)defaultObject.DeepClone();
            foreach (var (key, value) in userObject)
                result[key] = result.ContainsKey(key) ? Merge(value, result[key]) : value?.DeepClone();
            return result;
        }

        // A section that changed shape takes the new default; otherwise the user's value stands.
        if (defaults is JsonObject && user is not JsonObject)
            return defaults.DeepClone();
        if (user is JsonObject && defaults is not null && defaults is not JsonObject)
            return defaults.DeepClone();

        return user?.DeepClone();
    }

    private static JsonNode? TryParse(string path)
    {
        try
        {
            return JsonNode.Parse(File.ReadAllText(path), documentOptions: Lenient);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
