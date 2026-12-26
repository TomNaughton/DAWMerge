namespace ConflictResolutionEngine.Audio.Wav;

/// <summary>
/// The result of scanning a WAV container: the decode layout plus the located <c>data</c> payload.
/// <see cref="DataOffset"/> is the absolute stream offset of the first payload byte; the payload is
/// <see cref="DataSizeBytes"/> bytes long and holds <see cref="FrameCount"/> whole frames.
/// </summary>
public sealed record WavInfo(
    WavFormat Format,
    long DataOffset,
    long DataSizeBytes,
    long FrameCount,
    bool IsRf64,
    long? SampleCount64)
{
    public int SampleRate => Format.SampleRate;

    public int Channels => Format.Channels;
}
