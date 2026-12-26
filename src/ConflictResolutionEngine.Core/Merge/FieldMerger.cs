using System.Text;
using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Core.Conflicts;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Merge;

/// <summary>Inputs for merging a single field (including plugin-state hook context).</summary>
public sealed record FieldMergeRequest(
    EntityId Entity,
    string EntityKey,
    FieldDescriptor Descriptor,
    FieldValue? Base,
    FieldValue? Ours,
    FieldValue? Theirs,
    MergeStrategy Strategy,
    AcousticScope? AcousticScope = null,
    IPluginStateMergeHook? PluginStateHook = null,
    PluginIdentity? PluginIdentity = null,
    string? DisplayPath = null,
    bool ProbeAllowed = false,
    bool AllowResynthesis = false,
    Func<Conflict, string?>? OptionResolver = null);

/// <summary>
/// Merges a single field value three ways. Exact and tolerant equal shortcuts run first; when both
/// sides changed differently the strategy decides, and plugin-state blobs defer to
/// <see cref="IPluginStateMergeHook"/> instead of guessing inside opaque bytes.
/// </summary>
public static class FieldMerger
{
    public static FieldMergeDecision Merge(
        FieldDescriptor descriptor,
        FieldValue? baseValue,
        FieldValue? oursValue,
        FieldValue? theirsValue,
        MergeStrategy strategy)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return Merge(new FieldMergeRequest(
            EntityId.None,
            EntityId.None.ToString(),
            descriptor,
            baseValue,
            oursValue,
            theirsValue,
            strategy));
    }

    public static FieldMergeDecision Merge(FieldMergeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var descriptor = request.Descriptor;
        var exact = FieldValueComparer.Exact;
        var tolerant = FieldValueComparer.Tolerant(descriptor);
        var b = request.Base;
        var o = request.Ours;
        var t = request.Theirs;

        var exactResult = TryShortcut(exact, b, o, t);
        if (exactResult is not null)
        {
            return exactResult;
        }

        var tolerantResult = TryShortcut(tolerant, b, o, t);
        if (tolerantResult is not null)
        {
            return tolerantResult;
        }

        var isPlugin = FieldDescriptors.IsPluginState(descriptor.Name, b)
            || FieldDescriptors.IsPluginState(descriptor.Name, o)
            || FieldDescriptors.IsPluginState(descriptor.Name, t)
            || string.Equals(descriptor.MediaType, FieldDescriptors.PluginStateMediaType, StringComparison.Ordinal);
        if (isPlugin && request.Strategy == MergeStrategy.ThreeWay)
        {
            return MergePluginState(request);
        }

        return MergeByStrategy(request);
    }

    private static FieldMergeDecision? TryShortcut(FieldValueComparer comparer, FieldValue? b, FieldValue? o, FieldValue? t)
    {
        var oursUnchanged = comparer.Equals(o, b);
        var theirsUnchanged = comparer.Equals(t, b);
        if (oursUnchanged && theirsUnchanged)
        {
            return new FieldMergeDecision(b, MergeSources.Unchanged, null);
        }

        if (oursUnchanged)
        {
            return new FieldMergeDecision(t, MergeSources.Theirs, null);
        }

        if (theirsUnchanged)
        {
            return new FieldMergeDecision(o, MergeSources.Ours, null);
        }

        if (comparer.Equals(o, t))
        {
            return new FieldMergeDecision(o, MergeSources.Ours, null);
        }

        return null;
    }

    private static FieldMergeDecision MergeByStrategy(FieldMergeRequest request)
    {
        var b = request.Base;
        var o = request.Ours;
        var t = request.Theirs;
        switch (request.Strategy)
        {
            case MergeStrategy.PreferOurs:
                return new FieldMergeDecision(o, MergeSources.Ours, "policy.prefer-ours");
            case MergeStrategy.PreferTheirs:
                return new FieldMergeDecision(t, MergeSources.Theirs, "policy.prefer-theirs");
            case MergeStrategy.Ignore:
                return new FieldMergeDecision(b, MergeSources.Base, "policy.ignore");
            case MergeStrategy.PreferLarger:
            case MergeStrategy.PreferSmaller:
                if (o is NumberFieldValue oursNumber && t is NumberFieldValue theirsNumber)
                {
                    var preferLarger = request.Strategy == MergeStrategy.PreferLarger;
                    var pickTheirs = preferLarger
                        ? theirsNumber.Value > oursNumber.Value
                        : theirsNumber.Value < oursNumber.Value;
                    return pickTheirs
                        ? new FieldMergeDecision(t, MergeSources.Theirs, preferLarger ? "policy.prefer-larger" : "policy.prefer-smaller")
                        : new FieldMergeDecision(o, MergeSources.Ours, preferLarger ? "policy.prefer-larger" : "policy.prefer-smaller");
                }

                break;
            case MergeStrategy.Reject:
            case MergeStrategy.ThreeWay:
            default:
                break;
        }

        return CreateConflictDecision(request, ConflictKind.FieldValue, null, null);
    }

    private static FieldMergeDecision MergePluginState(FieldMergeRequest request)
    {
        var hook = request.PluginStateHook;
        if (hook is null)
        {
            return CreateConflictDecision(request, ConflictKind.PluginOpaqueState, null, null);
        }

        var baseBlob = request.Base as BlobFieldValue;
        var oursBlob = request.Ours as BlobFieldValue;
        var theirsBlob = request.Theirs as BlobFieldValue;
        var encoding = oursBlob?.NativeEncoding ?? theirsBlob?.NativeEncoding ?? baseBlob?.NativeEncoding ?? "hex";
        var mergeRequest = new PluginStateMergeRequest(
            request.Entity,
            request.DisplayPath ?? request.EntityKey,
            request.PluginIdentity,
            TryDecodeBlob(baseBlob),
            TryDecodeBlob(oursBlob),
            TryDecodeBlob(theirsBlob),
            encoding,
            request.ProbeAllowed,
            request.AllowResynthesis);
        var result = hook.Merge(mergeRequest, CancellationToken.None);
        var evidence = new PluginStateEvidence(result.Method, result.MergedBlob, result.Evidence, result.Issues, result.Decisions);
        switch (result.Outcome)
        {
            case PluginStateMergeOutcome.UnchangedOurs:
                return new FieldMergeDecision(request.Ours, MergeSources.Ours, "plugin.unchanged-ours", null, result);
            case PluginStateMergeOutcome.UnchangedTheirs:
                return new FieldMergeDecision(request.Theirs, MergeSources.Theirs, "plugin.unchanged-theirs", null, result);
            case PluginStateMergeOutcome.IdenticalChange:
                return new FieldMergeDecision(request.Ours, MergeSources.Ours, "plugin.identical", null, result);
            case PluginStateMergeOutcome.MergedByChunks:
            case PluginStateMergeOutcome.MergedByCodec:
            case PluginStateMergeOutcome.MergedByProbe:
                var method = result.Method ?? MethodFor(result.Outcome);
                var mergedValue = CreateMergedBlobValue(oursBlob ?? theirsBlob ?? baseBlob, result.MergedBlob, encoding);
                return new FieldMergeDecision(mergedValue, MergeSources.Merged, "plugin." + method, null, result);
            case PluginStateMergeOutcome.Conflict:
            default:
                var kind = PluginConflictKind(result.Issues);
                return CreateConflictDecision(request, kind, evidence, result);
        }
    }

    private static FieldMergeDecision CreateConflictDecision(
        FieldMergeRequest request,
        ConflictKind kind,
        PluginStateEvidence? pluginEvidence,
        PluginStateMergeResult? pluginResult)
    {
        var conflict = MergeConflictFactory.CreateFieldConflict(
            request.Entity,
            request.EntityKey,
            request.Descriptor.Name,
            request.Base,
            request.Ours,
            request.Theirs,
            kind,
            request.AcousticScope,
            null,
            pluginEvidence);
        var value = request.Ours;
        var source = MergeSources.Ours;
        var optionId = request.OptionResolver?.Invoke(conflict);
        if (optionId is not null)
        {
            var option = conflict.FindOption(optionId);
            if (option is not null)
            {
                var resolved = ResolveOptionValue(option, conflict);
                value = resolved.Value;
                source = resolved.Source;
            }
        }

        return new FieldMergeDecision(value, source, null, conflict, pluginResult);
    }

    /// <summary>Applies a conflict option to a field conflict to obtain the chosen value and source.</summary>
    public static (FieldValue? Value, string Source) ResolveOptionValue(ResolutionOption option, Conflict conflict)
    {
        ArgumentNullException.ThrowIfNull(option);
        ArgumentNullException.ThrowIfNull(conflict);
        return option.Action switch
        {
            ResolutionAction.TakeOurs => (conflict.OursValue, MergeSources.Ours),
            ResolutionAction.TakeTheirs => (conflict.TheirsValue, MergeSources.Theirs),
            ResolutionAction.TakeBase => (conflict.BaseValue, MergeSources.Base),
            ResolutionAction.TakeCustomValue => (option.Value, MergeSources.Merged),
            ResolutionAction.TakeMergedPluginState => (
                CreateMergedBlobValue(
                    conflict.OursValue as BlobFieldValue ?? conflict.TheirsValue as BlobFieldValue,
                    conflict.PluginState?.MergedBlob,
                    (conflict.OursValue as BlobFieldValue)?.NativeEncoding ?? "hex"),
                MergeSources.Merged),
            _ => (conflict.OursValue, MergeSources.Ours),
        };
    }

    private static ConflictKind PluginConflictKind(IReadOnlyList<PluginStateMergeIssue> issues)
    {
        var kind = ConflictKind.PluginOpaqueState;
        foreach (var issue in issues)
        {
            if (string.Equals(issue.Code, "nonparametric.change", StringComparison.Ordinal))
            {
                return ConflictKind.PluginNonParametric;
            }

            if (issue.Code.StartsWith("residual.", StringComparison.Ordinal))
            {
                kind = ConflictKind.PluginResidualState;
            }
        }

        return kind;
    }

    private static string MethodFor(PluginStateMergeOutcome outcome)
    {
        return outcome switch
        {
            PluginStateMergeOutcome.MergedByChunks => "chunks",
            PluginStateMergeOutcome.MergedByCodec => "codec",
            PluginStateMergeOutcome.MergedByProbe => "probe",
            _ => "merged",
        };
    }

    private static BlobFieldValue? CreateMergedBlobValue(BlobFieldValue? template, byte[]? bytes, string encoding)
    {
        if (bytes is null)
        {
            return null;
        }

        return new BlobFieldValue(
            ContentHash.Of(bytes),
            bytes.LongLength,
            encoding,
            template?.MediaType ?? "plugin-state",
            EncodeBlob(bytes, encoding),
            bytes);
    }

    /// <summary>Encodes bytes into the blob's native text encoding (hex, base64 or UTF-8).</summary>
    public static string? EncodeBlob(byte[] bytes, string? nativeEncoding)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return (nativeEncoding ?? string.Empty).ToLowerInvariant() switch
        {
            "hex" => Convert.ToHexStringLower(bytes),
            "base64" => Convert.ToBase64String(bytes),
            "utf8" or "text" => Encoding.UTF8.GetString(bytes),
            _ => null,
        };
    }

    /// <summary>
    /// Decodes a blob's bytes: <see cref="BlobFieldValue.Bytes"/> wins when present, otherwise
    /// <see cref="BlobFieldValue.RawText"/> is decoded using its documented native encoding.
    /// </summary>
    public static byte[]? TryDecodeBlob(BlobFieldValue? blob)
    {
        if (blob is null)
        {
            return null;
        }

        if (blob.Bytes is not null)
        {
            return [.. blob.Bytes];
        }

        if (blob.RawText is null)
        {
            return null;
        }

        switch (blob.NativeEncoding.ToLowerInvariant())
        {
            case "hex":
                return TryDecodeHexText(blob.RawText);

            case "base64":
                try
                {
                    return Convert.FromBase64String(blob.RawText);
                }
                catch (FormatException)
                {
                    return null;
                }

            case "utf8":
            case "text":
                return Encoding.UTF8.GetBytes(blob.RawText);
            default:
                return null;
        }
    }

    /// <summary>
    /// Decodes hex text ignoring whitespace (wrapped hex lines are common in native carriers such as
    /// ALS <c>ProcessorState</c>); returns <c>null</c> for odd digit counts or non-hex characters.
    /// </summary>
    private static byte[]? TryDecodeHexText(string text)
    {
        var digits = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (char.IsWhiteSpace(character))
            {
                continue;
            }

            if (!char.IsAsciiHexDigit(character))
            {
                return null;
            }

            digits.Append(character);
        }

        if ((digits.Length & 1) != 0)
        {
            return null;
        }

        return digits.Length == 0 ? [] : Convert.FromHexString(digits.ToString());
    }
}
