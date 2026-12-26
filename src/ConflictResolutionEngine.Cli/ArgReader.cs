namespace ConflictResolutionEngine.Cli;

/// <summary>
/// Declarative description of one command-line option. The same table powers parsing, validation
/// and generated help text.
/// </summary>
public sealed record OptionSpec(
    string Name,
    bool TakesValue,
    bool Required = false,
    bool Repeatable = false,
    string Help = "");

/// <summary>Result of parsing a token list against a set of <see cref="OptionSpec"/> entries.</summary>
public sealed class ParsedArgs
{
    private readonly IReadOnlyDictionary<string, List<string>> _values;
    private readonly IReadOnlySet<string> _flags;

    public ParsedArgs(
        IReadOnlyList<string> positionals,
        IReadOnlyDictionary<string, List<string>> values,
        IReadOnlySet<string> flags)
    {
        ArgumentNullException.ThrowIfNull(positionals);
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(flags);
        Positionals = positionals;
        _values = values;
        _flags = flags;
    }

    public IReadOnlyList<string> Positionals { get; }

    public bool Has(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _flags.Contains(name) || _values.ContainsKey(name);
    }

    public string? Value(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _values.TryGetValue(name, out var values) && values.Count > 0 ? values[^1] : null;
    }

    public string RequireValue(string name)
    {
        return Value(name) ?? throw new CliUsageException($"Missing required option '{name}'.");
    }

    public IReadOnlyList<string> Values(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _values.TryGetValue(name, out var values) ? values : [];
    }
}

/// <summary>
/// Parses <c>--name value</c>, <c>--name=value</c> and boolean flags. Options may be repeated;
/// the last value wins for single-valued options and <see cref="ParsedArgs.Values"/> exposes every
/// occurrence. Everything after <c>--</c> is positional.
/// </summary>
public static class ArgReader
{
    public static ParsedArgs Parse(IReadOnlyList<string> tokens, IReadOnlyList<OptionSpec> specs)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(specs);

        var specsByName = BuildSpecMap(specs);
        var positionals = new List<string>();
        var values = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var flags = new HashSet<string>(StringComparer.Ordinal);
        var optionsEnded = false;

        for (var index = 0; index < tokens.Count; index++)
        {
            var token = tokens[index];
            if (optionsEnded)
            {
                positionals.Add(token);
                continue;
            }

            if (string.Equals(token, "--", StringComparison.Ordinal))
            {
                optionsEnded = true;
                continue;
            }

            if (!IsOptionToken(token))
            {
                positionals.Add(token);
                continue;
            }

            var name = token;
            string? inlineValue = null;
            var equals = token.IndexOf('=', StringComparison.Ordinal);
            if (equals > 0 && token.StartsWith("--", StringComparison.Ordinal))
            {
                name = token[..equals];
                inlineValue = token[(equals + 1)..];
            }

            if (!specsByName.TryGetValue(name, out var spec))
            {
                throw new CliUsageException($"Unknown option '{name}'.");
            }

            if (!spec.TakesValue)
            {
                if (inlineValue is not null)
                {
                    throw new CliUsageException($"Option '{name}' does not take a value.");
                }

                flags.Add(name);
                continue;
            }

            string value;
            if (inlineValue is not null)
            {
                value = inlineValue;
            }
            else
            {
                if (index + 1 >= tokens.Count || tokens[index + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    throw new CliUsageException($"Option '{name}' requires a value.");
                }

                value = tokens[++index];
            }

            if (value.Length == 0)
            {
                throw new CliUsageException($"Option '{name}' requires a non-empty value.");
            }

            if (!values.TryGetValue(name, out var occurrences))
            {
                occurrences = [];
                values[name] = occurrences;
            }

            occurrences.Add(value);
        }

        return new ParsedArgs(positionals, values, flags);
    }

    public static void ValidateRequired(ParsedArgs parsed, IReadOnlyList<OptionSpec> specs)
    {
        ArgumentNullException.ThrowIfNull(parsed);
        ArgumentNullException.ThrowIfNull(specs);
        foreach (var spec in specs)
        {
            if (spec.Required && !parsed.Has(spec.Name))
            {
                throw new CliUsageException($"Missing required option '{spec.Name}'.");
            }
        }
    }

    private static Dictionary<string, OptionSpec> BuildSpecMap(IReadOnlyList<OptionSpec> specs)
    {
        var map = new Dictionary<string, OptionSpec>(StringComparer.Ordinal);
        foreach (var spec in specs)
        {
            if (!map.TryAdd(spec.Name, spec))
            {
                throw new InvalidOperationException($"Option '{spec.Name}' is declared more than once.");
            }
        }

        return map;
    }

    private static bool IsOptionToken(string token)
    {
        return token.Length > 1 && token[0] == '-';
    }
}
