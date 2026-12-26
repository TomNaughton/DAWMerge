using ConflictResolutionEngine.Core.Config;

namespace ConflictResolutionEngine.Core.Errors;

/// <summary>
/// A classified <c>dawmerge</c> failure carrying a <see cref="DawmergeErrorCodes"/> value and the
/// desired process exit code. The CLI host maps it to stderr plus, with <c>--json</c>, one error
/// envelope; drivers catch it and never print stack traces unless <c>--verbose</c>.
/// </summary>
public sealed class DawmergeException : Exception
{
    public DawmergeException(string code, string message, int exitCode = 1, Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrEmpty(code);
        ArgumentNullException.ThrowIfNull(message);
        Code = code;
        ExitCode = exitCode;
    }

    public DawmergeException(string message, Exception innerException)
        : this(DawmergeErrorCodes.Internal, message, 1, innerException)
    {
    }

    public string Code { get; }

    public int ExitCode { get; }
}
