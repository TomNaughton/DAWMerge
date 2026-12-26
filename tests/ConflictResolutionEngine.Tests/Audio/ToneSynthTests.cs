using ConflictResolutionEngine.Audio.Render;
using ConflictResolutionEngine.Audio.Wav;
using ConflictResolutionEngine.Core.Model;

namespace ConflictResolutionEngine.Tests.Audio;

public sealed class ToneSynthTests
{
    [Fact]
    public void FrequencyHz_MatchesEqualTemperament()
    {
        Assert.Equal(440.0, ToneSynth.FrequencyHz(69), 9);
        Assert.Equal(880.0, ToneSynth.FrequencyHz(81), 9);
        Assert.Equal(220.0, ToneSynth.FrequencyHz(57), 9);
        Assert.Equal(261.6255653005986, ToneSynth.FrequencyHz(60), 9);
    }

    [Fact]
    public void Render_IsDeterministic_ForTheSameTimeline()
    {
        var timeline = NoteTimeline((60, 0.0, 0.5, 1.0), (64, 0.25, 0.5, 0.8), (67, 0.5, 0.75, 0.6));

        var first = ToneSynth.Render(timeline, ToneSynthOptions.Default);
        var second = ToneSynth.Render(timeline, ToneSynthOptions.Default);

        Assert.Equal(first.Interleaved, second.Interleaved);
        Assert.Equal(first.FrameCount, second.FrameCount);
        Assert.Equal(2, first.Channels);
        Assert.Equal(48000, first.SampleRate);
    }

    [Theory]
    [InlineData(69, 440.0)]
    [InlineData(81, 880.0)]
    [InlineData(57, 220.0)]
    public void Render_SineFrequency_MatchesTheNotePitch(int pitch, double expectedHz)
    {
        var timeline = NoteTimeline((pitch, 0.0, 1.0, 1.0));

        var buffer = ToneSynth.Render(timeline, ToneSynthOptions.Default);

        var crossings = CountRisingZeroCrossings(buffer, 4800, 28800);
        var expected = expectedHz * 0.5;
        Assert.InRange(crossings, expected - 3.0, expected + 3.0);
    }

    [Fact]
    public void Render_Envelope_StaysWithinAmplitude_AndDecaysExponentially()
    {
        var timeline = NoteTimeline((69, 0.0, 1.0, 1.0));

        var buffer = ToneSynth.Render(timeline, ToneSynthOptions.Default);

        var peak = 0.0;
        for (long index = 0; index < buffer.FrameCount * buffer.Channels; index++)
        {
            peak = Math.Max(peak, Math.Abs(buffer.Interleaved[index]));
        }

        Assert.InRange(peak, 0.15, 0.2 + 1e-6);
        Assert.Equal(0.0f, Left(buffer, 0));
        var early = Rms(buffer, 2400, 7200);
        var late = Rms(buffer, 24000, 28800);
        Assert.True(early > late * 3.0, $"expected decay, early {early} vs late {late}");
    }

    [Fact]
    public void Render_StackedNotes_AreScaledDown_SoTheOutputNeverClips()
    {
        var notes = new List<(int Pitch, double Start, double Duration, double Velocity)>();
        for (var index = 0; index < 32; index++)
        {
            notes.Add((60, 0.0, 1.0, 1.0));
        }

        var buffer = ToneSynth.Render(NoteTimeline([.. notes]), ToneSynthOptions.Default);

        var peak = 0.0;
        for (long index = 0; index < buffer.FrameCount * buffer.Channels; index++)
        {
            peak = Math.Max(peak, Math.Abs(buffer.Interleaved[index]));
        }

        Assert.True(peak <= ToneSynthOptions.Default.MaxPeak + 1e-6, $"peak {peak} exceeds the ceiling");
        Assert.InRange(peak, 0.98, 0.99 + 1e-6);
        Assert.True(buffer.PeakDbfs < 0.0);
    }

    [Fact]
    public void Render_TimelineWithoutNotes_IsSilentStereoWithTail()
    {
        var trackId = new EntityId(EntityKind.Track, "t1");
        var timeline = new TimelineProjection([new TimelineTrack(trackId, "Empty", [], [])], 1.0);

        var buffer = ToneSynth.Render(timeline, ToneSynthOptions.Default);

        Assert.Equal(2, buffer.Channels);
        Assert.Equal((long)Math.Round((1.0 + ToneSynthOptions.Default.TailSeconds) * 48000), buffer.FrameCount);
        Assert.Equal(double.NegativeInfinity, buffer.PeakDbfs);
        Assert.Equal(0.0f, Left(buffer, 0));
    }

    [Fact]
    public void Label_MarksTheOutputAsSynthetic()
    {
        Assert.Contains("synthetic", ToneSynth.Label, StringComparison.OrdinalIgnoreCase);
    }

    private static TimelineProjection NoteTimeline(params (int Pitch, double Start, double Duration, double Velocity)[] notes)
    {
        var clipId = new EntityId(EntityKind.Clip, "c1");
        var trackId = new EntityId(EntityKind.Track, "t1");
        var timelineNotes = new List<TimelineNote>(notes.Length);
        var end = 0.0;
        for (var index = 0; index < notes.Length; index++)
        {
            var note = notes[index];
            timelineNotes.Add(new TimelineNote(
                new EntityId(EntityKind.MidiNote, "n" + index),
                clipId,
                note.Pitch,
                note.Start,
                note.Duration,
                note.Velocity));
            end = Math.Max(end, note.Start + note.Duration);
        }

        var clip = new TimelineClip(clipId, "clip", TimelineContentKind.Midi, 0.0, end, true, trackId);
        return new TimelineProjection([new TimelineTrack(trackId, "T", [clip], timelineNotes)], end);
    }

    private static int CountRisingZeroCrossings(AudioBuffer buffer, long startFrame, long endFrame)
    {
        var crossings = 0;
        var limit = Math.Min(endFrame, buffer.FrameCount);
        var previous = Left(buffer, startFrame);
        for (var frame = startFrame + 1; frame < limit; frame++)
        {
            var current = Left(buffer, frame);
            if (previous <= 0.0f && current > 0.0f)
            {
                crossings++;
            }

            previous = current;
        }

        return crossings;
    }

    private static double Rms(AudioBuffer buffer, long startFrame, long endFrame)
    {
        var sum = 0.0;
        var count = 0L;
        var limit = Math.Min(endFrame, buffer.FrameCount);
        for (var frame = startFrame; frame < limit; frame++)
        {
            var value = Left(buffer, frame);
            sum += value * value;
            count++;
        }

        return count == 0 ? 0.0 : Math.Sqrt(sum / count);
    }

    private static float Left(AudioBuffer buffer, long frame)
    {
        return buffer.Interleaved[frame * buffer.Channels];
    }
}
