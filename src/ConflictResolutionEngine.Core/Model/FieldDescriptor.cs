namespace ConflictResolutionEngine.Core.Model;

/// <summary>
/// Describes a field's unit, merge strategy and numeric tolerance. Defaults apply when no schema
/// entry exists: <see cref="ValueUnit.None"/>, relative epsilon <c>1e-6</c>, absolute epsilon
/// <c>1e-9</c>, <see cref="MergeStrategy.ThreeWay"/> and <see cref="FieldSensitivity.Parametric"/>.
/// </summary>
public sealed record FieldDescriptor(
    string Name,
    ValueUnit Unit = ValueUnit.None,
    MergeStrategy Strategy = MergeStrategy.ThreeWay,
    FieldSensitivity Sensitivity = FieldSensitivity.Parametric,
    double RelativeEpsilon = 1e-6,
    double AbsoluteEpsilon = 1e-9,
    string? MediaType = null);
