using System.Text.Json.Serialization;
using ConflictResolutionEngine.Core.Json;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.State;

/// <summary>
/// Stable identifier of a merge state: <c>"s-" + hex(SHA256(relPath + "\n" + baseHex + oursHex + theirsHex))[..12]</c>.
/// <c>relPath</c> uses <c>/</c> separators.
/// </summary>
[JsonConverter(typeof(StateIdJsonConverter))]
public readonly record struct StateId
{
    public StateId(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            throw new ArgumentException("State id must not be empty.", nameof(value));
        }

        Value = value;
    }

    public string Value { get; }

    public static StateId Compute(
        string projectPath,
        ContentHash baseHash,
        ContentHash oursHash,
        ContentHash theirsHash)
    {
        ArgumentNullException.ThrowIfNull(projectPath);
        var relativePath = projectPath.Replace('\\', '/');
        var material = string.Concat(
            relativePath,
            "\n",
            baseHash.ToString(),
            oursHash.ToString(),
            theirsHash.ToString());
        return new StateId("s-" + ContentHash.OfString(material).ShortHex);
    }

    public static bool TryParse(string? text, out StateId id)
    {
        if (string.IsNullOrEmpty(text))
        {
            id = default;
            return false;
        }

        id = new StateId(text);
        return true;
    }

    public override string ToString()
    {
        return Value ?? string.Empty;
    }
}
