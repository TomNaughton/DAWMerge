using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Merge;

/// <summary>Result of policy resolution: the strategy to apply and the rule id when a policy rule fired.</summary>
public sealed record PolicyResolution(MergeStrategy Strategy, string? RuleId = null);

/// <summary>
/// Resolves the merge strategy for a field from the configured policy rules and the built-in
/// defaults: cosmetic fields prefer ours (<c>policy.cosmetic</c>); everything else is a three-way
/// merge.
/// </summary>
public static class PolicyResolver
{
    public const string CosmeticRuleId = "policy.cosmetic";

    /// <summary>
    /// Resolves the strategy for a field. Rules are evaluated in order (already sorted by priority,
    /// specificity and declaration order) and the first matching rule wins.
    /// </summary>
    public static PolicyResolution Resolve(
        PolicySet policySet,
        IReadOnlyList<string> pathSegments,
        string? fieldName,
        FieldDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(policySet);
        ArgumentNullException.ThrowIfNull(pathSegments);
        ArgumentNullException.ThrowIfNull(descriptor);

        foreach (var rule in policySet.Rules)
        {
            if (rule.Glob.Matches(pathSegments, fieldName))
            {
                return new PolicyResolution(rule.Strategy, "policy.rule");
            }
        }

        if (descriptor.Sensitivity == FieldSensitivity.Cosmetic)
        {
            return new PolicyResolution(MergeStrategy.PreferOurs, CosmeticRuleId);
        }

        return new PolicyResolution(MergeStrategy.ThreeWay);
    }

    /// <summary>Overload without an explicit descriptor (defaults to a parametric descriptor).</summary>
    public static PolicyResolution Resolve(PolicySet policySet, IReadOnlyList<string> pathSegments, string? fieldName)
    {
        return Resolve(policySet, pathSegments, fieldName, new FieldDescriptor(fieldName ?? string.Empty));
    }

    /// <summary>Builds the kind-name path segments from the graph root to <paramref name="entity"/>.</summary>
    public static IReadOnlyList<string> PathSegmentsOf(ProjectGraph graph, EntityId entity)
    {
        ArgumentNullException.ThrowIfNull(graph);
        var segments = graph.PathOf(entity).Segments;
        var result = new string[segments.Count];
        for (var index = 0; index < segments.Count; index++)
        {
            result[index] = segments[index].Kind.ToString();
        }

        return result;
    }
}
