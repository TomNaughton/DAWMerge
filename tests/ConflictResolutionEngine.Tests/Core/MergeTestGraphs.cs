using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Tests.Core;

internal static class MergeTestGraphs
{
    public static readonly EntityId SessionId = new(EntityKind.Session, "session:1");

    public sealed record TrackSpec(string LocalId, Dictionary<string, FieldValue> Fields, string Digest, bool Opaque);

    public static TrackSpec Track(string localId, Dictionary<string, FieldValue>? fields = null, string digest = "base", bool opaque = false)
    {
        return new TrackSpec(localId, fields ?? new Dictionary<string, FieldValue>(StringComparer.Ordinal), digest, opaque);
    }

    public static Dictionary<string, FieldValue> Fields(params (string Name, FieldValue Value)[] entries)
    {
        var result = new Dictionary<string, FieldValue>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            result[entry.Name] = entry.Value;
        }

        return result;
    }

    public static NumberFieldValue Number(double value, ValueUnit unit = ValueUnit.LinearGain)
    {
        return new NumberFieldValue(value, unit, value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    public static TextFieldValue Text(string value) => new(value);

    public static ProjectGraph Build(
        IEnumerable<TrackSpec> tracks,
        IEnumerable<(string Name, FieldValue Value)>? sessionFields = null)
    {
        var builder = new ProjectGraphBuilder("test.format", "1", 1)
            .AddEntity(SessionId, EntityKind.Session, name: "Live Set", nativeDigest: ContentHash.OfString("session"));
        foreach (var track in tracks)
        {
            var id = new EntityId(EntityKind.Track, track.LocalId);
            builder
                .AddEntity(
                    id,
                    EntityKind.Track,
                    SessionId,
                    track.LocalId,
                    nativeDigest: ContentHash.OfString(track.Digest),
                    isOpaque: track.Opaque)
                .AddChild(SessionId, id);
            foreach (var field in track.Fields)
            {
                builder.SetField(id, field.Key, field.Value);
            }
        }

        if (sessionFields is not null)
        {
            foreach (var field in sessionFields)
            {
                builder.SetField(SessionId, field.Name, field.Value);
            }
        }

        return builder.Build();
    }
}
