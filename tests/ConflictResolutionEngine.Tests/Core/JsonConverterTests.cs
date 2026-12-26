using System.Text.Json;
using ConflictResolutionEngine.Core.Json;
using ConflictResolutionEngine.Core.Model;
using ConflictResolutionEngine.Core.State;

namespace ConflictResolutionEngine.Tests.Core;

public sealed class JsonConverterTests
{
    [Fact]
    public void ContentHash_RoundTrip()
    {
        var hash = ContentHash.OfString("plugin-state");

        var json = JsonSerializer.Serialize(hash, DawmergeJsonContext.Default.ContentHash);
        var roundTrip = JsonSerializer.Deserialize(json, DawmergeJsonContext.Default.ContentHash);

        Assert.Equal("\"" + hash + "\"", json);
        Assert.Equal(hash, roundTrip);
    }

    [Fact]
    public void EntityId_RoundTrip()
    {
        var id = new EntityId(EntityKind.Device, "als:13");

        var json = JsonSerializer.Serialize(id, DawmergeJsonContext.Default.EntityId);
        var roundTrip = JsonSerializer.Deserialize(json, DawmergeJsonContext.Default.EntityId);

        Assert.Equal("\"Device:als:13\"", json);
        Assert.Equal(id, roundTrip);

        var noneJson = JsonSerializer.Serialize(EntityId.None, DawmergeJsonContext.Default.EntityId);
        var noneRoundTrip = JsonSerializer.Deserialize(noneJson, DawmergeJsonContext.Default.EntityId);
        Assert.Equal(EntityId.None, noneRoundTrip);
    }

    [Fact]
    public void StateId_RoundTrip()
    {
        var id = new StateId("s-abc123def456");

        var json = JsonSerializer.Serialize(id, DawmergeJsonContext.Default.StateId);
        var roundTrip = JsonSerializer.Deserialize(json, DawmergeJsonContext.Default.StateId);

        Assert.Equal("\"s-abc123def456\"", json);
        Assert.Equal(id, roundTrip);
    }

    [Fact]
    public void FieldValue_EveryVariant_RoundTrips()
    {
        FieldValue[] values =
        [
            NullFieldValue.Instance,
            new BoolFieldValue(true),
            new NumberFieldValue(0.5, ValueUnit.LinearGain, "0.5"),
            new NumberFieldValue(-6.0, ValueUnit.Decibels, "-6.0"),
            new TextFieldValue("Drums \"Main\""),
            new EnumFieldValue(3, "mode"),
            new EnumFieldValue(4, null),
            new ReferenceFieldValue(new EntityId(EntityKind.Device, "als:13")),
            new BlobFieldValue(ContentHash.OfString("abc"), 3, "hex", "plugin-state", "616263"),
            new BlobFieldValue(ContentHash.OfString("abc"), 3, "base64", null, null),
        ];

        foreach (var value in values)
        {
            var json = JsonSerializer.Serialize(value, DawmergeJsonContext.Default.FieldValue);
            var roundTrip = JsonSerializer.Deserialize(json, DawmergeJsonContext.Default.FieldValue);
            Assert.Equal(value, roundTrip);
        }
    }
    [Fact]
    public void FieldValue_JsonShape_AndNullOmission()
    {
        var numberJson = JsonSerializer.Serialize(
            new NumberFieldValue(0.5, ValueUnit.LinearGain, "0.5"),
            DawmergeJsonContext.Default.FieldValue);
        Assert.Equal("""{"kind":"number","value":0.5,"unit":"linearGain","raw":"0.5"}""", numberJson);

        var nullJson = JsonSerializer.Serialize(NullFieldValue.Instance, DawmergeJsonContext.Default.FieldValue);
        Assert.Equal("""{"kind":"null"}""", nullJson);

        var referenceJson = JsonSerializer.Serialize(
            new ReferenceFieldValue(new EntityId(EntityKind.Device, "als:13")),
            DawmergeJsonContext.Default.FieldValue);
        Assert.Equal("""{"kind":"reference","target":"Device:als:13"}""", referenceJson);

        var enumJson = JsonSerializer.Serialize(new EnumFieldValue(4, null), DawmergeJsonContext.Default.FieldValue);
        Assert.DoesNotContain("\"name\"", enumJson, StringComparison.Ordinal);

        var blobJson = JsonSerializer.Serialize(
            new BlobFieldValue(ContentHash.OfString("abc"), 3, "base64", null, null),
            DawmergeJsonContext.Default.FieldValue);
        Assert.DoesNotContain("\"mediaType\"", blobJson, StringComparison.Ordinal);
        Assert.DoesNotContain("\"rawText\"", blobJson, StringComparison.Ordinal);
    }

    [Fact]
    public void FieldValue_InvalidPayloads_ThrowJsonException()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"kind":"bogus"}""", DawmergeJsonContext.Default.FieldValue));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"value":1}""", DawmergeJsonContext.Default.FieldValue));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"kind":"number","value":1,"unit":"parsecs"}""", DawmergeJsonContext.Default.FieldValue));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"kind":"reference","target":"nope"}""", DawmergeJsonContext.Default.FieldValue));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("""{"kind":"blob","hash":"zz","length":1,"nativeEncoding":"hex"}""", DawmergeJsonContext.Default.FieldValue));
    }

    [Fact]
    public void MergeState_UsesCamelCase_OmitsNulls_AndRoundTrips()
    {
        var state = new MergeState
        {
            Id = new StateId("s-json"),
            ProjectPath = "projects/song.als",
            FormatId = "ableton.als",
            CreatedAtUtc = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero),
            Status = MergeStateStatus.AutoResolved,
        };

        var json = JsonSerializer.Serialize(state, DawmergeJsonContext.Default.MergeState);

        Assert.Contains("\"schemaVersion\":1", json, StringComparison.Ordinal);
        Assert.Contains("\"id\":\"s-json\"", json, StringComparison.Ordinal);
        Assert.Contains("\"projectPath\":\"projects/song.als\"", json, StringComparison.Ordinal);
        Assert.Contains("\"status\":", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"sides\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"errorCode\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("null", json, StringComparison.Ordinal);

        var roundTrip = JsonSerializer.Deserialize(json, DawmergeJsonContext.Default.MergeState);
        Assert.NotNull(roundTrip);
        Assert.Equal(state.Id, roundTrip!.Id);
        Assert.Equal(state.ProjectPath, roundTrip.ProjectPath);
        Assert.Equal(state.FormatId, roundTrip.FormatId);
        Assert.Equal(state.CreatedAtUtc, roundTrip.CreatedAtUtc);
        Assert.Equal(MergeStateStatus.AutoResolved, roundTrip.Status);
        Assert.Null(roundTrip.Sides);
        Assert.Null(roundTrip.ErrorCode);
    }
}
