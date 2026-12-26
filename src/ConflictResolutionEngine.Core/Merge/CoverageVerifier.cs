using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Merge;

/// <summary>A side that changed native bytes the adapter did not lift into fields.</summary>
public sealed record CoverageGap(EntityId Entity, DonorSide Side, ContentHash BaseDigest, ContentHash SideDigest);

/// <summary>Coverage gaps detected for one entity plus whether the entity is intrinsically opaque.</summary>
public sealed record CoverageResult(IReadOnlyList<CoverageGap> Gaps, bool IsOpaque)
{
    public bool HasAnyGap => Gaps.Count > 0;

    public bool HasGap(DonorSide side)
    {
        foreach (var gap in Gaps)
        {
            if (gap.Side == side)
            {
                return true;
            }
        }

        return false;
    }

    public CoverageGap? GapFor(DonorSide side)
    {
        foreach (var gap in Gaps)
        {
            if (gap.Side == side)
            {
                return gap;
            }
        }

        return null;
    }
}

/// <summary>
/// Detects un-lifted native changes: a side whose lifted fields equal the base (tolerantly) but whose
/// <see cref="ProjectEntity.NativeDigest"/> differs has a coverage gap. Entities with
/// <see cref="ProjectEntity.IsOpaque"/> are checked on their digest regardless of fields.
/// </summary>
public static class CoverageVerifier
{
    public static CoverageResult Check(ProjectEntity baseEntity, ProjectEntity ours, ProjectEntity theirs)
    {
        ArgumentNullException.ThrowIfNull(baseEntity);
        ArgumentNullException.ThrowIfNull(ours);
        ArgumentNullException.ThrowIfNull(theirs);

        var opaque = baseEntity.IsOpaque || ours.IsOpaque || theirs.IsOpaque;
        var gaps = new List<CoverageGap>();
        if (opaque)
        {
            if (ours.NativeDigest != baseEntity.NativeDigest)
            {
                gaps.Add(new CoverageGap(baseEntity.Id, DonorSide.Ours, baseEntity.NativeDigest, ours.NativeDigest));
            }

            if (theirs.NativeDigest != baseEntity.NativeDigest)
            {
                gaps.Add(new CoverageGap(baseEntity.Id, DonorSide.Theirs, baseEntity.NativeDigest, theirs.NativeDigest));
            }
        }
        else
        {
            if (ours.NativeDigest != baseEntity.NativeDigest && FieldsEquivalent(baseEntity.Fields, ours.Fields))
            {
                gaps.Add(new CoverageGap(baseEntity.Id, DonorSide.Ours, baseEntity.NativeDigest, ours.NativeDigest));
            }

            if (theirs.NativeDigest != baseEntity.NativeDigest && FieldsEquivalent(baseEntity.Fields, theirs.Fields))
            {
                gaps.Add(new CoverageGap(baseEntity.Id, DonorSide.Theirs, baseEntity.NativeDigest, theirs.NativeDigest));
            }
        }

        return new CoverageResult(gaps, opaque);
    }

    /// <summary>Tolerant field equality: same field names and every value equal within default epsilon.</summary>
    public static bool FieldsEquivalent(IReadOnlyDictionary<string, FieldValue> left, IReadOnlyDictionary<string, FieldValue> right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (var pair in left)
        {
            if (!right.TryGetValue(pair.Key, out var other))
            {
                return false;
            }

            if (!FieldValueComparer.TolerantDefault.Equals(pair.Value, other))
            {
                return false;
            }
        }

        return true;
    }
}
