namespace ConflictResolutionEngine.Core.Abstractions;

/// <summary>
/// Decodes and encodes one native DAW project container (gzip XML, REAPER chunks, ZIP project, …).
/// </summary>
public interface IFormatCodec
{
    string FormatId { get; }

    IReadOnlyList<string> Extensions { get; }

    bool CanHandle(ReadOnlySpan<byte> bytes, string? fileName);

    NativeDocument Decode(ReadOnlySpan<byte> bytes, string? fileName);

    byte[] Encode(NativeDocument document);
}
