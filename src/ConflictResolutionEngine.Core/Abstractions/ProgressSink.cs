namespace ConflictResolutionEngine.Core.Abstractions;

/// <summary>
/// Progress messages for long-running verbs. Messages go to stderr, never stdout, and must never
/// include project contents, state blob bytes or environment dumps.
/// </summary>
public interface IProgressSink
{
    void Report(string message);
}

/// <summary>A progress sink that discards every message (used with <c>--quiet</c> and in library use).</summary>
public sealed class NullProgressSink : IProgressSink
{
    private NullProgressSink()
    {
    }

    public static NullProgressSink Instance { get; } = new();

    public void Report(string message)
    {
        _ = message;
    }
}

/// <summary>Writes progress messages to a text writer (normally stderr), prefixed with <c>dawmerge:</c>.</summary>
public sealed class TextProgressSink : IProgressSink
{
    private readonly TextWriter _writer;
    private readonly bool _quiet;

    public TextProgressSink(TextWriter writer, bool quiet = false)
    {
        ArgumentNullException.ThrowIfNull(writer);
        _writer = writer;
        _quiet = quiet;
    }

    public void Report(string message)
    {
        if (_quiet || string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        _writer.WriteLine("dawmerge: " + message);
    }
}
