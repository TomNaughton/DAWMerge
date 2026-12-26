using ConflictResolutionEngine.Core.Config;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Core.Merge;

/// <summary>A compiled policy rule: glob, strategy, priority, specificity and declaration order.</summary>
public sealed record PolicyRule(
    PolicyGlob Glob,
    MergeStrategy Strategy,
    int Priority,
    int Specificity,
    int Order);

/// <summary>
/// Ordered set of compiled policy rules. Config rules override the built-in defaults (which are
/// applied by <see cref="PolicyResolver"/> when no rule matches).
/// </summary>
public sealed class PolicySet
{
    public PolicySet(IReadOnlyList<PolicyRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        Rules = rules;
    }

    /// <summary>An empty rule set; built-in defaults still apply through <see cref="PolicyResolver"/>.</summary>
    public static PolicySet Empty { get; } = new([]);

    public static PolicySet Default { get; } = Empty;

    public IReadOnlyList<PolicyRule> Rules { get; }

    /// <summary>Compiles and orders config rules by priority desc, specificity desc, then declaration order.</summary>
    public static PolicySet FromConfig(IReadOnlyList<MergePolicyRuleConfig>? rules)
    {
        if (rules is null || rules.Count == 0)
        {
            return Empty;
        }

        var compiled = new List<PolicyRule>(rules.Count);
        for (var index = 0; index < rules.Count; index++)
        {
            var rule = rules[index];
            if (!PolicyGlob.TryCompile(rule.Match, out var glob, out var error) || glob is null)
            {
                throw new ArgumentException(
                    $"Invalid merge policy pattern '{rule.Match}': {error}",
                    nameof(rules));
            }

            compiled.Add(new PolicyRule(glob, rule.Strategy, rule.Priority, glob.Specificity, index));
        }

        compiled.Sort(static (left, right) =>
        {
            var byPriority = right.Priority.CompareTo(left.Priority);
            if (byPriority != 0)
            {
                return byPriority;
            }

            var bySpecificity = right.Specificity.CompareTo(left.Specificity);
            return bySpecificity != 0 ? bySpecificity : left.Order.CompareTo(right.Order);
        });

        return new PolicySet(compiled);
    }

    /// <summary>Builds a set from already-compiled rules in the given order (no sorting).</summary>
    public static PolicySet Create(IEnumerable<PolicyRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        return new PolicySet([.. rules]);
    }
}
