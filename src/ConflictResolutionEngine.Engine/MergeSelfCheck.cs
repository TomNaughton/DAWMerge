using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Diff;
using ConflictResolutionEngine.Core.Merge;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Engine;

/// <summary>One difference between the expected merged graph and the re-lifted patched document.</summary>
public sealed record SelfCheckMismatch(
    EntityId? Entity,
    string Path,
    string Field,
    string Expected,
    string Actual,
    string Message);

/// <summary>Result of re-decoding, re-lifting and comparing the patched document.</summary>
public sealed record SelfCheckReport(bool IsOk, bool DecodeFailed, IReadOnlyList<SelfCheckMismatch> Mismatches);

/// <summary>
/// Verifies that patched bytes re-decode and re-lift to exactly the merged graph: same entity set
/// (no missing, no extra), same kind, parent, child order and fields (numbers tolerant, blobs by
/// hash/length/encoding).
/// </summary>
public static class MergeSelfCheck
{
    public static SelfCheckReport Verify(
        ProjectGraph expectedMerged,
        byte[] patchedBytes,
        IProjectAdapter adapter,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expectedMerged);
        ArgumentNullException.ThrowIfNull(patchedBytes);
        ArgumentNullException.ThrowIfNull(adapter);
        cancellationToken.ThrowIfCancellationRequested();
        ProjectGraph actual;
        try
        {
            var document = adapter.Codec.Decode(patchedBytes, null);
            actual = adapter.Lift(document, new LiftOptions(false), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            var mismatch = new SelfCheckMismatch(
                expectedMerged.RootId,
                expectedMerged.RootId.ToString(),
                string.Empty,
                "decodable document",
                "decode/lift failed",
                $"Patched bytes could not be decoded and lifted: {exception.Message}");
            return new SelfCheckReport(false, true, [mismatch]);
        }

        var mismatches = new List<SelfCheckMismatch>();
        foreach (var id in expectedMerged.Entities.Keys)
        {
            if (!actual.Entities.ContainsKey(id))
            {
                Add(mismatches, id, PathOf(expectedMerged, id), string.Empty, "entity", "missing");
            }
        }

        foreach (var id in actual.Entities.Keys)
        {
            if (!expectedMerged.Entities.ContainsKey(id))
            {
                Add(mismatches, id, PathOf(actual, id), string.Empty, "missing", "entity");
            }
        }

        foreach (var pair in expectedMerged.Entities)
        {
            if (!actual.TryGetEntity(pair.Key, out var actualEntity) || actualEntity is null)
            {
                continue;
            }

            CompareEntity(expectedMerged, pair.Value, actualEntity, mismatches);
        }

        return new SelfCheckReport(mismatches.Count == 0, false, mismatches);
    }

    private static void CompareEntity(
        ProjectGraph expectedGraph,
        ProjectEntity expected,
        ProjectEntity actual,
        List<SelfCheckMismatch> mismatches)
    {
        var path = PathOf(expectedGraph, expected.Id);
        if (expected.Kind != actual.Kind)
        {
            Add(mismatches, expected.Id, path, "kind", expected.Kind.ToString(), actual.Kind.ToString());
        }

        if (expected.Parent != actual.Parent)
        {
            Add(
                mismatches,
                expected.Id,
                path,
                "parent",
                expected.Parent?.ToString() ?? string.Empty,
                actual.Parent?.ToString() ?? string.Empty);
        }

        if (!expected.Children.SequenceEqual(actual.Children))
        {
            Add(
                mismatches,
                expected.Id,
                path,
                "children",
                string.Join(",", expected.Children.Select(static id => id.ToString())),
                string.Join(",", actual.Children.Select(static id => id.ToString())));
        }

        foreach (var field in expected.Fields)
        {
            if (!actual.Fields.TryGetValue(field.Key, out var actualValue))
            {
                Add(mismatches, expected.Id, path, field.Key, FieldValueDisplay.Format(field.Value) ?? "null", "missing");
                continue;
            }

            if (!FieldEquals(expected, field.Key, field.Value, actualValue))
            {
                Add(
                    mismatches,
                    expected.Id,
                    path,
                    field.Key,
                    FieldValueDisplay.Format(field.Value) ?? "null",
                    FieldValueDisplay.Format(actualValue) ?? "null");
            }
        }

        foreach (var field in actual.Fields)
        {
            if (!expected.Fields.ContainsKey(field.Key))
            {
                Add(mismatches, expected.Id, path, field.Key, "missing", FieldValueDisplay.Format(field.Value) ?? "null");
            }
        }
    }

    private static bool FieldEquals(ProjectEntity entity, string fieldName, FieldValue expected, FieldValue actual)
    {
        if (expected is BlobFieldValue expectedBlob && actual is BlobFieldValue actualBlob)
        {
            return expectedBlob.Hash == actualBlob.Hash
                && expectedBlob.Length == actualBlob.Length
                && string.Equals(expectedBlob.NativeEncoding, actualBlob.NativeEncoding, StringComparison.Ordinal)
                && string.Equals(expectedBlob.MediaType, actualBlob.MediaType, StringComparison.Ordinal);
        }

        var descriptor = FieldDescriptors.Describe(entity, fieldName, expected);
        return FieldValueComparer.Tolerant(descriptor).Equals(expected, actual);
    }

    private static void Add(
        List<SelfCheckMismatch> mismatches,
        EntityId entity,
        string path,
        string field,
        string expected,
        string actual)
    {
        mismatches.Add(new SelfCheckMismatch(
            entity,
            path,
            field,
            expected,
            actual,
            $"{path}#{field}: expected {expected}, got {actual}"));
    }

    private static string PathOf(ProjectGraph graph, EntityId id)
    {
        try
        {
            return graph.DisplayPath(id);
        }
        catch (KeyNotFoundException)
        {
            return id.ToString();
        }
    }
}