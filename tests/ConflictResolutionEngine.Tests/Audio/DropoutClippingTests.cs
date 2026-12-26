using ConflictResolutionEngine.Audio.Analysis;
using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.Audio;

public sealed class DropoutClippingTests
{
    [Fact]
    public void Dropouts_FindCarvedSilenceWindow()
    {
        var reference = TestSignals.WhiteNoise(-12.0, 1.0);
        var candidate = WithSilence(reference, startFrame: 14400, frameCount: 4800);

        var windows = DropoutDetector.Find(reference, candidate);

        var window = Assert.Single(windows);
        Assert.Equal(14400, window.StartFrame);
        Assert.Equal(19200, window.EndFrame);
        Assert.True(window.ReferenceRmsDbfs > -20.0);
        Assert.True(window.CandidateRmsDbfs < -200.0);
    }

    [Fact]
    public void Dropouts_IgnoreDropsShorterThanFiftyMilliseconds()
    {
        var reference = TestSignals.WhiteNoise(-12.0, 1.0);
        var candidate = WithSilence(reference, startFrame: 14400, frameCount: 1440);

        Assert.Empty(DropoutDetector.Find(reference, candidate));
    }

    [Fact]
    public void Dropouts_IgnoreQuietPassages()
    {
        var quiet = TestSignals.WhiteNoise(-60.0, 0.2);
        var loud = TestSignals.WhiteNoise(-12.0, 0.3);
        var reference = Concat(quiet, loud);
        var candidate = Concat(TestSignals.Silence(0.2), loud);

        Assert.Empty(DropoutDetector.Find(reference, candidate));
    }

    [Fact]
    public void Clipping_CountsRunsOfAtLeastThreeSamples()
    {
        var samples = new float[200];
        for (var i = 0; i < 4; i++)
        {
            samples[10 + i] = 1.0f;
        }

        samples[50] = -1.0f;
        samples[51] = -1.0f;

        for (var i = 0; i < 3; i++)
        {
            samples[100 + i] = 0.99999f;
        }

        var runs = ClippingDetector.FindRuns(TestSignals.FromSamples(samples));

        Assert.Equal(2, runs.Count);
        Assert.Equal(new ClippingRun(0, 10, 13), runs[0]);
        Assert.Equal(new ClippingRun(0, 100, 102), runs[1]);
    }

    [Fact]
    public void Clipping_RunsOverlappingTheReferenceAreNotIntroduced()
    {
        var reference = TestSignals.WhiteNoise(-20.0, 0.2);
        var candidate = TestSignals.WhiteNoise(-20.0, 0.2);
        AddClip(reference, frame: 500, length: 10);
        AddClip(candidate, frame: 500, length: 10);
        AddClip(candidate, frame: 5000, length: 6);

        var comparison = ClippingDetector.Compare(reference, candidate);

        Assert.Equal(1, comparison.ReferenceRuns);
        Assert.Equal(2, comparison.CandidateRuns);
        Assert.Equal(1, comparison.Introduced);
        Assert.Equal(0, comparison.Removed);
        Assert.Equal(new ClippingRun(0, 5000, 5005), comparison.IntroducedRuns[0]);
    }

    [Fact]
    public void Clipping_RunsMissingFromTheCandidateAreRemoved()
    {
        var reference = TestSignals.WhiteNoise(-20.0, 0.2);
        var candidate = TestSignals.WhiteNoise(-20.0, 0.2);
        AddClip(reference, frame: 400, length: 8);

        var comparison = ClippingDetector.Compare(reference, candidate);

        Assert.Equal(1, comparison.Removed);
        Assert.Equal(0, comparison.Introduced);
        Assert.Equal(new ClippingRun(0, 400, 407), comparison.RemovedRuns[0]);
    }

    private static AudioBuffer WithSilence(AudioBuffer source, int startFrame, int frameCount)
    {
        var samples = (float[])source.Interleaved.Clone();
        Array.Clear(samples, startFrame * source.Channels, frameCount * source.Channels);
        return new AudioBuffer(source.SampleRate, source.Channels, samples, source.FrameCount);
    }

    private static AudioBuffer Concat(AudioBuffer first, AudioBuffer second)
    {
        var samples = new float[first.Interleaved.Length + second.Interleaved.Length];
        Array.Copy(first.Interleaved, samples, first.Interleaved.Length);
        Array.Copy(second.Interleaved, 0, samples, first.Interleaved.Length, second.Interleaved.Length);
        return new AudioBuffer(first.SampleRate, first.Channels, samples, first.FrameCount + second.FrameCount);
    }

    private static void AddClip(AudioBuffer buffer, int frame, int length)
    {
        for (var i = 0; i < length; i++)
        {
            for (var channel = 0; channel < buffer.Channels; channel++)
            {
                buffer.Interleaved[((frame + i) * buffer.Channels) + channel] = 1.0f;
            }
        }
    }
}