namespace ConflictResolutionEngine.Core.Model;

/// <summary>
/// Classifies whether a field affects sound (<see cref="Parametric"/>) or presentation only (<see cref="Cosmetic"/>).
/// </summary>
public enum FieldSensitivity
{
    Parametric,
    Cosmetic,
}
