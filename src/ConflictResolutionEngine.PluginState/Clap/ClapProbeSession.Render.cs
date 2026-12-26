using System.Runtime.InteropServices;

namespace ConflictResolutionEngine.PluginState.Clap;

/// <summary>
/// Render half of <see cref="ClapProbeSession"/>: the render operation activates the plugin,
/// feeds the deterministic <see cref="ClapRenderStimulus"/> through a mono audio input port,
/// pushes the instrument note events, captures audio output port 0 channel 0 as mono float32
/// and deactivates again. Only documented CLAP ABI members are used; nothing here interprets
/// plugin bytes.
/// </summary>
public sealed unsafe partial class ClapProbeSession
{
    /// <summary>Block size the render probe activates the plugin with.</summary>
    public const int RenderBlockSize = 512;

    /// <summary>Capacity of the per-block input event list (three notes, on/off, plus headroom).</summary>
    public const int MaxBlockEvents = 16;

    /// <summary>Number of audio ports the plugin declares for <paramref name="isInput"/> (0 without <c>clap.audio-ports</c>).</summary>
    public int AudioPortCount(bool isInput)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_audioPorts is null || _audioPorts->Count is null)
        {
            return 0;
        }

        return (int)_audioPorts->Count(_plugin, (byte)(isInput ? 1 : 0));
    }

    /// <summary>Number of note ports the plugin declares for <paramref name="isInput"/> (0 without <c>clap.note-ports</c>).</summary>
    public int NotePortCount(bool isInput)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_notePorts is null || _notePorts->Count is null)
        {
            return 0;
        }

        return (int)_notePorts->Count(_plugin, (byte)(isInput ? 1 : 0));
    }

    /// <summary>
    /// Renders the loaded state through the plugin with the deterministic stimulus: activates with
    /// <paramref name="sampleRate"/> and a block size of <see cref="RenderBlockSize"/>, starts
    /// processing, feeds a mono stimulus into audio input port 0 (silence for <c>instrument</c>,
    /// which is driven by note events), captures audio output port 0 channel 0 and deactivates
    /// again. Returns mono little-endian float32 bytes. Unsupported layouts (no audio output port,
    /// instrument stimulus without a note input port, missing process callbacks) throw
    /// <see cref="ClapProbeException"/> with the <c>unsupported</c> code.
    /// </summary>
    public byte[] Render(string stimulus, double seconds, int sampleRate)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        RequireRenderable(stimulus, seconds, sampleRate);
        var isInstrument = string.Equals(stimulus, ClapRenderStimulus.Instrument, StringComparison.Ordinal);
        var hasInputPort = AudioPortCount(isInput: true) > 0;
        var total = checked((int)ClapRenderStimulus.FramesFor(seconds, sampleRate));
        var inputSamples = ClapRenderStimulus.BuildInput(stimulus, sampleRate, total);
        var output = new float[total];
        var inBlock = (float*)NativeMemory.AllocZeroed((nuint)RenderBlockSize * sizeof(float));
        var outBlock = (float*)NativeMemory.AllocZeroed((nuint)RenderBlockSize * sizeof(float));
        var inChannels = (float**)NativeMemory.AllocZeroed((nuint)sizeof(float*));
        var outChannels = (float**)NativeMemory.AllocZeroed((nuint)sizeof(float*));
        var events = (ClapAbi.EventNote*)NativeMemory.AllocZeroed((nuint)(MaxBlockEvents * sizeof(ClapAbi.EventNote)));
        var context = new EventListContext((IntPtr)events, 0, sizeof(ClapAbi.EventNote));
        var contextHandle = GCHandle.Alloc(context);
        try
        {
            inChannels[0] = inBlock;
            outChannels[0] = outBlock;
            var inputBuffer = new ClapAbi.AudioBuffer { Data32 = inChannels, ChannelCount = 1 };
            var outputBuffer = new ClapAbi.AudioBuffer { Data32 = outChannels, ChannelCount = 1 };
            var inputEvents = new ClapAbi.InputEvents
            {
                Ctx = (void*)GCHandle.ToIntPtr(contextHandle),
                Size = &InputEventsSize,
                Get = &InputEventsGet,
            };
            var outputEvents = new ClapAbi.OutputEvents
            {
                Ctx = (void*)GCHandle.ToIntPtr(contextHandle),
                TryPush = &OutputEventsTryPush,
            };
            if (_plugin->Activate(_plugin, sampleRate, 1, RenderBlockSize) == 0)
            {
                throw new ClapProbeException(ClapProbeProtocol.ApplyFailed, "The plugin rejected activation for rendering.");
            }

            var started = false;
            try
            {
                started = _plugin->StartProcessing(_plugin) != 0;
                if (!started)
                {
                    throw new ClapProbeException(
                        ClapProbeProtocol.ApplyFailed,
                        "The plugin rejected start_processing for rendering.");
                }

                RenderBlocks(
                    total,
                    inputSamples,
                    output,
                    inBlock,
                    outBlock,
                    events,
                    context,
                    isInstrument,
                    hasInputPort,
                    sampleRate,
                    &inputBuffer,
                    &outputBuffer,
                    &inputEvents,
                    &outputEvents);
            }
            finally
            {
                if (started)
                {
                    _plugin->StopProcessing(_plugin);
                }

                _plugin->Deactivate(_plugin);
            }
        }
        finally
        {
            contextHandle.Free();
            NativeMemory.Free(events);
            NativeMemory.Free(outChannels);
            NativeMemory.Free(inChannels);
            NativeMemory.Free(outBlock);
            NativeMemory.Free(inBlock);
        }

        return MemoryMarshal.AsBytes(output.AsSpan()).ToArray();
    }

    private void RenderBlocks(
        int total,
        float[] inputSamples,
        float[] output,
        float* inBlock,
        float* outBlock,
        ClapAbi.EventNote* events,
        EventListContext context,
        bool isInstrument,
        bool hasInputPort,
        int sampleRate,
        ClapAbi.AudioBuffer* inputBuffer,
        ClapAbi.AudioBuffer* outputBuffer,
        ClapAbi.InputEvents* inputEvents,
        ClapAbi.OutputEvents* outputEvents)
    {
        for (var blockStart = 0; blockStart < total; blockStart += RenderBlockSize)
        {
            var frames = Math.Min(RenderBlockSize, total - blockStart);
            for (var frame = 0; frame < frames; frame++)
            {
                inBlock[frame] = inputSamples[blockStart + frame];
                outBlock[frame] = 0.0f;
            }

            context.Count = FillNoteEvents(events, isInstrument, sampleRate, blockStart, frames);
            var process = new ClapAbi.Process
            {
                SteadyTime = blockStart,
                FramesCount = (uint)frames,
                AudioInputs = inputBuffer,
                AudioOutputs = outputBuffer,
                AudioInputsCount = hasInputPort ? 1u : 0u,
                AudioOutputsCount = 1u,
                InEvents = inputEvents,
                OutEvents = outputEvents,
            };
            var status = _plugin->Process(_plugin, &process);
            if (status == 0)
            {
                throw new ClapProbeException(ClapProbeProtocol.ApplyFailed, "clap_process returned CLAP_PROCESS_ERROR.");
            }

            for (var frame = 0; frame < frames; frame++)
            {
                output[blockStart + frame] = outBlock[frame];
            }
        }
    }

    private void RequireRenderable(string stimulus, double seconds, int sampleRate)
    {
        if (!ClapRenderStimulus.IsKnown(stimulus))
        {
            throw new ClapProbeException(
                ClapProbeProtocol.Unsupported,
                $"Unknown render stimulus '{stimulus}'. Expected 'effect' or 'instrument'.");
        }

        if (sampleRate <= 0)
        {
            throw new ClapProbeException(ClapProbeProtocol.Unsupported, "The render sample rate must be positive.");
        }

        if (!double.IsFinite(seconds) || seconds <= 0.0 || ClapRenderStimulus.FramesFor(seconds, sampleRate) > int.MaxValue)
        {
            throw new ClapProbeException(ClapProbeProtocol.Unsupported, "The render duration must be positive and fit in memory.");
        }

        if (_plugin is null
            || _plugin->Process is null
            || _plugin->Activate is null
            || _plugin->Deactivate is null
            || _plugin->StartProcessing is null
            || _plugin->StopProcessing is null)
        {
            throw new ClapProbeException(
                ClapProbeProtocol.Unsupported,
                "The plugin does not implement the audio processing callbacks.");
        }

        if (AudioPortCount(isInput: false) < 1)
        {
            throw new ClapProbeException(ClapProbeProtocol.Unsupported, "The plugin exposes no audio output port.");
        }

        if (string.Equals(stimulus, ClapRenderStimulus.Instrument, StringComparison.Ordinal)
            && NotePortCount(isInput: true) < 1)
        {
            throw new ClapProbeException(
                ClapProbeProtocol.Unsupported,
                "The plugin exposes no note input port for the instrument stimulus.");
        }
    }

    private static int FillNoteEvents(ClapAbi.EventNote* events, bool isInstrument, int sampleRate, int blockStart, int frames)
    {
        if (!isInstrument)
        {
            return 0;
        }

        var count = 0;
        foreach (var note in ClapRenderStimulus.NoteEvents(sampleRate, blockStart, frames))
        {
            if (count >= MaxBlockEvents)
            {
                break;
            }

            events[count].Header.Size = (uint)sizeof(ClapAbi.EventNote);
            events[count].Header.Time = (uint)(note.Frame - blockStart);
            events[count].Header.SpaceId = ClapAbi.CoreEventSpaceId;
            events[count].Header.Type = note.IsNoteOn ? ClapAbi.EventTypeNoteOn : ClapAbi.EventTypeNoteOff;
            events[count].Header.Flags = 0;
            events[count].NoteId = -1;
            events[count].PortIndex = 0;
            events[count].Channel = 0;
            events[count].Key = (short)note.Pitch;
            events[count].Velocity = note.Velocity;
            count++;
        }

        return count;
    }
}
