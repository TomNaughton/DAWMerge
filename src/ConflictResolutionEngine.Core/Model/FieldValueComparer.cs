namespace ConflictResolutionEngine.Core.Model;

/// <summary>
/// Compares <see cref="FieldValue"/> instances either strictly (<see cref="Exact"/>: kind, raw text and
/// unit) or with numeric tolerance (<see cref="Tolerant"/>: numbers within
/// <c>|a-b| &lt;= max(absEps, relEps * max(|a|, |b|))</c>, all other kinds exact).
/// </summary>
public sealed class FieldValueComparer : IEqualityComparer<FieldValue>
{
    private static readonly FieldDescriptor DefaultDescriptor = new("default");

    private readonly FieldDescriptor? _descriptor;

    private FieldValueComparer(FieldDescriptor? descriptor)
    {
        _descriptor = descriptor;
    }

    /// <summary>Strict equality on kind, raw text and unit.</summary>
    public static FieldValueComparer Exact { get; } = new(null);

    /// <summary>Tolerant equality using the descriptor's epsilon values.</summary>
    public static FieldValueComparer Tolerant(FieldDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return new FieldValueComparer(descriptor);
    }

    /// <summary>Tolerant equality with default epsilons (relative <c>1e-6</c>, absolute <c>1e-9</c>).</summary>
    public static FieldValueComparer TolerantDefault { get; } = new(DefaultDescriptor);

    public bool Equals(FieldValue? x, FieldValue? y)
    {
        if (ReferenceEquals(x, y))
        {
            return true;
        }

        if (x is null || y is null)
        {
            return false;
        }

        if (_descriptor is not null && x is NumberFieldValue left && y is NumberFieldValue right)
        {
            return left.Unit == right.Unit && NearlyEqual(left.Value, right.Value, _descriptor);
        }

        return ExactEquals(x, y);
    }

    public int GetHashCode(FieldValue obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        if (_descriptor is not null && obj is NumberFieldValue number)
        {
            return HashCode.Combine("number", number.Unit, number.Value == 0.0 ? 0.0 : Math.Sign(number.Value));
        }

        switch (obj)
        {
            case NullFieldValue:
                return HashCode.Combine("null");
            case BoolFieldValue boolean:
                return HashCode.Combine("bool", boolean.Value);
            case NumberFieldValue exactNumber:
                return HashCode.Combine("number", exactNumber.Unit, exactNumber.Value, exactNumber.Raw);
            case TextFieldValue text:
                return HashCode.Combine("text", text.Value);
            case EnumFieldValue enumeration:
                return HashCode.Combine("enum", enumeration.Code, enumeration.Name);
            case ReferenceFieldValue reference:
                return HashCode.Combine("reference", reference.Target);
            case BlobFieldValue blob:
                return HashCode.Combine("blob", blob.Hash, blob.Length, blob.NativeEncoding, blob.MediaType, blob.RawText);
            default:
                return 0;
        }
    }

    private static bool NearlyEqual(double a, double b, FieldDescriptor descriptor)
    {
        if (double.IsNaN(a) || double.IsNaN(b))
        {
            return double.IsNaN(a) && double.IsNaN(b);
        }

        if (double.IsInfinity(a) || double.IsInfinity(b))
        {
            return a.Equals(b);
        }

        var difference = Math.Abs(a - b);
        var scale = Math.Max(Math.Abs(a), Math.Abs(b));
        var tolerance = Math.Max(descriptor.AbsoluteEpsilon, descriptor.RelativeEpsilon * scale);
        return difference <= tolerance;
    }

    private static bool ExactEquals(FieldValue x, FieldValue y)
    {
        switch (x)
        {
            case NullFieldValue:
                return y is NullFieldValue;
            case BoolFieldValue left:
                return y is BoolFieldValue right && left.Value == right.Value;
            case NumberFieldValue leftNumber:
                return y is NumberFieldValue rightNumber
                    && leftNumber.Unit == rightNumber.Unit
                    && string.Equals(leftNumber.Raw, rightNumber.Raw, StringComparison.Ordinal)
                    && leftNumber.Value.Equals(rightNumber.Value);
            case TextFieldValue leftText:
                return y is TextFieldValue rightText
                    && string.Equals(leftText.Value, rightText.Value, StringComparison.Ordinal);
            case EnumFieldValue leftEnum:
                return y is EnumFieldValue rightEnum
                    && leftEnum.Code == rightEnum.Code
                    && string.Equals(leftEnum.Name, rightEnum.Name, StringComparison.Ordinal);
            case ReferenceFieldValue leftReference:
                return y is ReferenceFieldValue rightReference && leftReference.Target == rightReference.Target;
            case BlobFieldValue leftBlob:
                return y is BlobFieldValue rightBlob
                    && leftBlob.Hash == rightBlob.Hash
                    && leftBlob.Length == rightBlob.Length
                    && string.Equals(leftBlob.NativeEncoding, rightBlob.NativeEncoding, StringComparison.Ordinal)
                    && string.Equals(leftBlob.MediaType, rightBlob.MediaType, StringComparison.Ordinal)
                    && string.Equals(leftBlob.RawText, rightBlob.RawText, StringComparison.Ordinal);
            default:
                return false;
        }
    }
}
