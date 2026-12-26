namespace ConflictResolutionEngine.Cli;

/// <summary>
/// Raised when the command line cannot be parsed or fails validation. The host maps it to
/// <see cref="ExitCodes.UsageError"/> and, with <c>--json</c>, to one JSON error envelope.
/// </summary>
public sealed class CliUsageException : Exception
{
    public const string DefaultCode = "usage";

    public CliUsageException(string message)
        : base(message)
    {
        Code = DefaultCode;
    }

    public CliUsageException(string message, string code)
        : base(message)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        Code = code;
    }

    public string Code { get; }
}
