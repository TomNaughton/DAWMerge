namespace ConflictResolutionEngine.Audio.Wav;

/// <summary>WAV sample encodings (<c>wFormatTag</c> values 1 and 3).</summary>
public enum WavEncoding
{
    Pcm = 1,
    IeeeFloat = 3,
}

/// <summary>
/// The layout of a WAV payload: sample rate, channel count and sample encoding. Two buffers with
/// equal formats are sample-compatible; <see cref="BlockAlign"/> is the byte stride of one frame.
/// </summary>
public sealed record WavFormat(int SampleRate, int Channels, int BitsPerSample, WavEncoding Encoding)
{
    /// <summary>Bytes per sample of one channel.</summary>
    public int BytesPerSample => BitsPerSample / 8;

    /// <summary>Bytes per interleaved frame of all channels.</summary>
    public int BlockAlign => Channels * BytesPerSample;

    /// <summary>The <c>wFormatTag</c> written into the <c>fmt </c> chunk.</summary>
    public ushort FormatTag => (ushort)Encoding;

    /// <summary>The <see cref="WavSampleFormat"/> this layout decodes to.</summary>
    public WavSampleFormat SampleFormat => WavSampleFormats.FromBits(BitsPerSample, Encoding);

    public static WavFormat ForSampleFormat(int sampleRate, int channels, WavSampleFormat format)
    {
        return WavSampleFormats.ToFormat(format, sampleRate, channels);
    }
}
