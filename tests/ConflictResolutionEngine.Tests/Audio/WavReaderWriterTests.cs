using System.Buffers.Binary;
using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Audio;

public sealed class WavReaderWriterTests
{
    [Theory]
    [InlineData(WavSampleFormat.Pcm16, 1.0 / 32768.0)]
    [InlineData(WavSampleFormat.Pcm24, 1.0 / 8388608.0)]
    [InlineData(WavSampleFormat.Pcm32, 1.0 / 2147483648.0)]
    [InlineData(WavSampleFormat.Float32, 0.0)]
    [InlineData(WavSampleFormat.Float64, 0.0)]
    public void Writer_RoundTripsEverySampleFormat(WavSampleFormat format, double tolerance)
    {
        var buffer = BuildTestBuffer(44100, 2, 1500);

        using var stream = new MemoryStream();
        WavWriter.Write(stream, buffer, format);
        stream.Position = 0;

        var info = WavReader.ReadInfo(stream);
        Assert.Equal(WavWriter.CanonicalHeaderSize, info.DataOffset);
        Assert.Equal(44100, info.Format.SampleRate);
        Assert.Equal(2, info.Format.Channels);
        Assert.Equal(buffer.FrameCount, info.FrameCount);
        Assert.False(info.IsRf64);

        var read = WavReader.ReadAll(stream);
        Assert.Equal(buffer.FrameCount, read.FrameCount);
        for (long i = 0; i < buffer.FrameCount * buffer.Channels; i++)
        {
            Assert.InRange(Math.Abs(read.Interleaved[i] - buffer.Interleaved[i]), 0.0, tolerance + 1e-9);
        }
    }

    [Fact]
    public void ReadInfo_ParsesExtensiblePcmAndFloat()
    {
        short[] samples = [0, 16384, -16384, 32767];
        var pcm = WavReader.ReadInfo(new MemoryStream(WavFixtureBuilder.ExtensiblePcm16(48000, 2, samples)));
        Assert.Equal(new WavFormat(48000, 2, 16, WavEncoding.Pcm), pcm.Format);

        float[] floats = [0f, 0.5f, -0.5f, 0.25f];
        var ieee = WavReader.ReadInfo(new MemoryStream(WavFixtureBuilder.ExtensibleFloat32(48000, 2, floats)));
        Assert.Equal(new WavFormat(48000, 2, 32, WavEncoding.IeeeFloat), ieee.Format);
    }

    [Fact]
    public void ReadInfo_ParsesRf64Ds64Sizes()
    {
        short[] samples = new short[64];
        var info = WavReader.ReadInfo(new MemoryStream(WavFixtureBuilder.Rf64Pcm16(48000, 1, samples)));

        Assert.True(info.IsRf64);
        Assert.Equal(64, info.FrameCount);
        Assert.Equal(64 * 2, info.DataSizeBytes);
        Assert.Equal(64, info.SampleCount64);
    }

    [Fact]
    public void ReadInfo_SkipsOddSizedJunkChunk()
    {
        short[] samples = [1, 2, 3];
        var info = WavReader.ReadInfo(new MemoryStream(WavFixtureBuilder.Pcm16WithJunk(8000, 1, samples)));
        var buffer = WavReader.ReadAll(new MemoryStream(WavFixtureBuilder.Pcm16WithJunk(8000, 1, samples)));

        Assert.Equal(3, info.FrameCount);
        Assert.Equal(1f / 32768f, buffer.Interleaved[0]);
        Assert.Equal(2f / 32768f, buffer.Interleaved[1]);
    }

    [Fact]
    public void ReadInfo_WithoutDataChunk_ThrowsFormatException()
    {
        var bytes = WavFixtureBuilder.WithoutDataChunk();
        Assert.Throws<FormatException>(() => WavReader.ReadInfo(new MemoryStream(bytes)));
    }

    [Fact]
    public void ReadRegion_ReadsRequestedFramesOnly()
    {
        var buffer = BuildTestBuffer(48000, 1, 400);
        using var stream = new MemoryStream();
        WavWriter.Write(stream, buffer, WavSampleFormat.Float32);
        stream.Position = 0;

        var region = WavReader.ReadRegion(stream, 100, 50);

        Assert.Equal(50, region.FrameCount);
        for (var i = 0; i < 50; i++)
        {
            Assert.Equal(buffer.Interleaved[100 + i], region.Interleaved[i]);
        }

        Assert.Null(region.SourcePcmHash);

        var clamped = WavReader.ReadRegion(stream, 380, 100);
        Assert.Equal(20, clamped.FrameCount);
    }

    [Fact]
    public void ReadAll_SetsSourcePcmHash_AndSliceDropsIt()
    {
        var buffer = BuildTestBuffer(48000, 1, 200);
        using var stream = new MemoryStream();
        WavWriter.Write(stream, buffer, WavSampleFormat.Pcm16);
        stream.Position = 0;

        var first = WavReader.ReadAll(stream);
        var second = WavReader.ReadAll(new MemoryStream(stream.ToArray()));

        Assert.NotNull(first.SourcePcmHash);
        Assert.Equal(first.SourcePcmHash, second.SourcePcmHash);
        Assert.NotNull(first.SourceFormat);
        Assert.True(first.IsBitIdenticalTo(second));
        Assert.Null(first.Slice(0, 10).SourcePcmHash);
        Assert.Null(WavReader.ReadRegion(stream, 0, 10).SourcePcmHash);
    }

    [Fact]
    public void ReadAll_DifferentPayloads_ProduceDifferentHashes()
    {
        var a = TestSignals.FromSamples([0.1f, 0.2f, 0.3f]);
        var b = TestSignals.FromSamples([0.1f, 0.2f, 0.4f]);

        Assert.NotEqual(RoundTripHash(a), RoundTripHash(b));
    }

    [Fact]
    public void Writer_24Bit_RoundsHalfAwayFromZeroAndClamps()
    {
        const float lsb = 1f / 8388608f;
        float[] samples =
        [
            0.5f * lsb,
            -0.5f * lsb,
            1.0f,
            -1.0f,
            1.5f,
            -1.5f,
        ];
        var buffer = TestSignals.FromSamples(samples);

        using var stream = new MemoryStream();
        WavWriter.Write(stream, buffer, WavSampleFormat.Pcm24);
        var bytes = stream.ToArray();
        var dataOffset = WavReader.ReadInfo(new MemoryStream(bytes)).DataOffset;

        Assert.Equal(1, ReadInt24(bytes, dataOffset, 0));
        Assert.Equal(-1, ReadInt24(bytes, dataOffset, 1));
        Assert.Equal(8388607, ReadInt24(bytes, dataOffset, 2));
        Assert.Equal(-8388608, ReadInt24(bytes, dataOffset, 3));
        Assert.Equal(8388607, ReadInt24(bytes, dataOffset, 4));
        Assert.Equal(-8388608, ReadInt24(bytes, dataOffset, 5));
    }

    [Fact]
    public void Writer_16Bit_ClampsFullScale()
    {
        float[] samples = [1.0f, -1.0f, 2.0f, -2.0f];
        using var stream = new MemoryStream();
        WavWriter.Write(stream, TestSignals.FromSamples(samples), WavSampleFormat.Pcm16);
        var bytes = stream.ToArray();
        var dataOffset = WavReader.ReadInfo(new MemoryStream(bytes)).DataOffset;

        Assert.Equal(short.MaxValue, BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((int)dataOffset, 2)));
        Assert.Equal(short.MinValue, BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((int)dataOffset + 2, 2)));
        Assert.Equal(short.MaxValue, BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((int)dataOffset + 4, 2)));
        Assert.Equal(short.MinValue, BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan((int)dataOffset + 6, 2)));
    }

    [Fact]
    public void Rf64Writer_RoundTripsSmallPayload()
    {
        var buffer = BuildTestBuffer(48000, 2, 300);

        using var stream = new MemoryStream();
        Rf64Writer.Write(stream, buffer, WavSampleFormat.Pcm16);
        stream.Position = 0;

        var info = WavReader.ReadInfo(stream);
        Assert.True(info.IsRf64);
        Assert.Equal(Rf64Writer.HeaderSize, info.DataOffset);
        Assert.Equal(buffer.FrameCount, info.FrameCount);
        Assert.Equal(buffer.FrameCount, info.SampleCount64);

        var read = WavReader.ReadAll(stream);
        Assert.Equal(buffer.FrameCount, read.FrameCount);
        Assert.InRange(Math.Abs(read.Interleaved[10] - buffer.Interleaved[10]), 0.0, (1.0 / 32768.0) + 1e-9);
    }

    [Fact]
    public void Writer_DitherIsDeterministicForASeed()
    {
        var buffer = BuildTestBuffer(48000, 1, 500);

        using var first = new MemoryStream();
        WavWriter.Write(first, buffer, WavSampleFormat.Pcm16, new WavWriteOptions { Dither = true, DitherSeed = 99 });
        using var second = new MemoryStream();
        WavWriter.Write(second, buffer, WavSampleFormat.Pcm16, new WavWriteOptions { Dither = true, DitherSeed = 99 });
        using var plain = new MemoryStream();
        WavWriter.Write(plain, buffer, WavSampleFormat.Pcm16);

        Assert.Equal(first.ToArray(), second.ToArray());
        Assert.NotEqual(plain.ToArray(), first.ToArray());
    }

    [Fact]
    public void AudioBuffer_ReportsLevelsDownmixAndSlices()
    {
        var buffer = TestSignals.Sine(1000.0, -6.0, 0.01, channels: 2);

        Assert.InRange(buffer.DurationSeconds, 0.0099, 0.0101);
        Assert.InRange(buffer.PeakDbfs, -3.06, -2.96);
        Assert.InRange(buffer.RmsDbfs, -6.05, -5.95);

        var mono = buffer.MonoDownmix();
        Assert.Equal(buffer.FrameCount, mono.Length);
        Assert.InRange(Math.Abs(mono[100] - buffer.Interleaved[200]), 0.0, 1e-6);

        var channel = buffer.Channel(1);
        Assert.Equal(buffer.FrameCount, channel.Length);
        Assert.Equal(buffer.Interleaved[201], channel[100]);

        var slice = buffer.Slice(10, 20);
        Assert.Equal(20, slice.FrameCount);
        Assert.Equal(buffer.Interleaved[20], slice.Interleaved[0]);
        Assert.Equal(0, buffer.Slice(buffer.FrameCount + 5, 10).FrameCount);

        var silence = AudioBuffer.Silence(48000, 2, 100);
        Assert.Equal(double.NegativeInfinity, silence.PeakDbfs);
        Assert.Equal(double.NegativeInfinity, silence.RmsDbfs);
    }

    private static ConflictResolutionEngine.Core.Model.ContentHash? RoundTripHash(AudioBuffer buffer)
    {
        using var stream = new MemoryStream();
        WavWriter.Write(stream, buffer, WavSampleFormat.Float32);
        stream.Position = 0;
        return WavReader.ReadAll(stream).SourcePcmHash;
    }

    private static int ReadInt24(byte[] bytes, long dataOffset, int sampleIndex)
    {
        var offset = (int)dataOffset + (sampleIndex * 3);
        var value = bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16);
        return (value & 0x800000) != 0 ? value | unchecked((int)0xFF000000) : value;
    }

    private static AudioBuffer BuildTestBuffer(int sampleRate, int channels, int frames)
    {
        var samples = new float[frames * channels];
        for (var frame = 0; frame < frames; frame++)
        {
            for (var channel = 0; channel < channels; channel++)
            {
                var t = frame / (double)sampleRate;
                var value = (0.4 * Math.Sin(2.0 * Math.PI * (100.0 + (50.0 * channel)) * t))
                    + (0.2 * Math.Sin(2.0 * Math.PI * 997.0 * t));
                samples[(frame * channels) + channel] = (float)value;
            }
        }

        return new AudioBuffer(sampleRate, channels, samples, frames);
    }
}
