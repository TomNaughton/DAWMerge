using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ConflictResolutionEngine.PluginState.Text;

namespace ConflictResolutionEngine.PluginState.Clap;

/// <summary>
/// One live CLAP plugin instance used by the probe worker: created through the plugin factory,
/// initialized, then driven through the <c>clap.state</c>, <c>clap.params</c> and (for the render
/// operation) <c>clap.audio-ports</c>/<c>clap.note-ports</c> extensions plus the
/// activate/process/deactivate callbacks. A fresh instance is created for every state blob and
/// never reused across sides or operations. Calls stay on the worker thread and managed callbacks
/// never let exceptions cross the ABI.
/// </summary>
public sealed unsafe partial class ClapProbeSession : IClapProbeSession
{
    private const int DisplayCapacity = 256;

    private readonly ClapLibrary _library;
    private readonly ClapHost _host;
    private ClapAbi.Plugin* _plugin;
    private ClapAbi.PluginState* _state;
    private ClapAbi.PluginParams* _params;
    private ClapAbi.PluginAudioPorts* _audioPorts;
    private ClapAbi.PluginNotePorts* _notePorts;
    private bool _disposed;

    private ClapProbeSession(
        ClapLibrary library,
        ClapHost host,
        ClapAbi.Plugin* plugin,
        ClapAbi.PluginState* state,
        ClapAbi.PluginParams* parameters,
        ClapAbi.PluginAudioPorts* audioPorts,
        ClapAbi.PluginNotePorts* notePorts)
    {
        _library = library;
        _host = host;
        _plugin = plugin;
        _state = state;
        _params = parameters;
        _audioPorts = audioPorts;
        _notePorts = notePorts;
    }

    public bool StateSupported => _state is not null;

    public bool ParametersSupported => _params is not null;

    /// <summary>
    /// Loads <paramref name="pluginPath"/> (validated under <paramref name="allowedRoot"/>), creates a
    /// plugin for <paramref name="pluginId"/>, calls <c>init()</c> and resolves the
    /// <c>clap.state</c> and <c>clap.params</c> extensions. Missing <c>clap.state</c> is
    /// <c>unsupported</c>; missing <c>clap.params</c> means zero parameters.
    /// </summary>
    public static ClapProbeSession Create(string pluginPath, string allowedRoot, string? pluginId = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(pluginPath);
        ArgumentException.ThrowIfNullOrEmpty(allowedRoot);
        var library = ClapLibrary.Load(pluginPath, allowedRoot);
        ClapHost? host = null;
        ClapAbi.Plugin* plugin = null;
        try
        {
            var factory = library.GetPluginFactory();
            host = new ClapHost();
            plugin = factory.Create(host, pluginId);
            if (plugin->Init is null)
            {
                throw new ClapProbeException(ClapProbeProtocol.Unsupported, "The plugin has no init function.");
            }

            if (plugin->Init(plugin) == 0)
            {
                throw new ClapProbeException(ClapProbeProtocol.LoadFailed, "The plugin init() returned false.");
            }

            var statePointer = GetExtension(plugin, ClapAbi.StateExtensionId);
            if (statePointer is null)
            {
                throw new ClapProbeException(
                    ClapProbeProtocol.Unsupported,
                    "The plugin does not expose the clap.state extension.");
            }

            var parametersPointer = GetExtension(plugin, ClapAbi.ParamsExtensionId);
            var audioPortsPointer = GetExtension(plugin, ClapAbi.AudioPortsExtensionId);
            var notePortsPointer = GetExtension(plugin, ClapAbi.NotePortsExtensionId);
            return new ClapProbeSession(
                library,
                host,
                plugin,
                (ClapAbi.PluginState*)statePointer,
                (ClapAbi.PluginParams*)parametersPointer,
                (ClapAbi.PluginAudioPorts*)audioPortsPointer,
                (ClapAbi.PluginNotePorts*)notePortsPointer);
        }
        catch
        {
            if (plugin is not null && plugin->Destroy is not null)
            {
                plugin->Destroy(plugin);
            }

            host?.Dispose();
            library.Dispose();
            throw;
        }
    }

    public void LoadState(byte[] state)
    {
        ArgumentNullException.ThrowIfNull(state);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_state is null || _state->Load is null)
        {
            throw new ClapProbeException(ClapProbeProtocol.Unsupported, "The plugin does not expose clap.state.load.");
        }

        using var stream = new ClapIStream(state);
        if (_state->Load(_plugin, stream.Native) == 0)
        {
            throw new ClapProbeException(
                ClapProbeProtocol.LoadFailed,
                "The plugin rejected the state blob (clap.state.load returned false).");
        }
    }

    public IReadOnlyList<PluginParameterValue> ReadParameters()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var bindings = ReadParameterBindings();
        var values = new List<PluginParameterValue>(bindings.Count);
        foreach (var binding in bindings)
        {
            var value = GetValue(binding.Id);
            var display = ValueToText(binding.Id, value) ?? ParameterSnapshotComparer.FormatNumber(value);
            values.Add(new PluginParameterValue(
                binding.IdText,
                binding.Module.Length == 0 ? null : binding.Module,
                binding.Name.Length == 0 ? null : binding.Name,
                value,
                value,
                display,
                MapFlags(binding.Flags)));
        }

        return values;
    }

    public IReadOnlyList<PluginParameterValue> ApplyParameterEdits(IReadOnlyList<ParameterEdit> edits)
    {
        ArgumentNullException.ThrowIfNull(edits);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_params is null || _params->Flush is null)
        {
            throw new ClapProbeException(
                ClapProbeProtocol.ApplyFailed,
                "The plugin does not expose the clap.params extension.");
        }

        if (edits.Count == 0)
        {
            return ReadParameters();
        }

        var bindings = ReadParameterBindings();
        var byId = new Dictionary<string, ParameterBinding>(bindings.Count, StringComparer.Ordinal);
        foreach (var binding in bindings)
        {
            byId[binding.IdText] = binding;
        }

        var eventSize = sizeof(ClapAbi.EventParamValue);
        var events = (ClapAbi.EventParamValue*)NativeMemory.AllocZeroed(
            checked((nuint)(eventSize * edits.Count)));
        try
        {
            for (var index = 0; index < edits.Count; index++)
            {
                var edit = edits[index];
                if (!byId.TryGetValue(edit.Id, out var binding))
                {
                    throw new ClapProbeException(
                        ClapProbeProtocol.ApplyFailed,
                        $"Unknown parameter id '{edit.Id}'.");
                }

                var value = edit.Normalized ?? 0.0;
                if (!double.IsFinite(value))
                {
                    throw new ClapProbeException(
                        ClapProbeProtocol.ApplyFailed,
                        $"Parameter '{edit.Id}' cannot be set to a non-finite value.");
                }

                events[index].Header.Size = (uint)eventSize;
                events[index].Header.Time = 0;
                events[index].Header.SpaceId = ClapAbi.CoreEventSpaceId;
                events[index].Header.Type = ClapAbi.EventTypeParamValue;
                events[index].Header.Flags = 0;
                events[index].ParamId = binding.Id;
                events[index].Cookie = (void*)binding.Cookie;
                events[index].NoteId = -1;
                events[index].PortIndex = -1;
                events[index].Channel = -1;
                events[index].Key = -1;
                events[index].Value = value;
            }

            var context = new EventListContext((IntPtr)events, edits.Count, eventSize);
            var contextHandle = GCHandle.Alloc(context);
            try
            {
                var input = new ClapAbi.InputEvents
                {
                    Ctx = (void*)GCHandle.ToIntPtr(contextHandle),
                    Size = &InputEventsSize,
                    Get = &InputEventsGet,
                };
                var output = new ClapAbi.OutputEvents
                {
                    Ctx = (void*)GCHandle.ToIntPtr(contextHandle),
                    TryPush = &OutputEventsTryPush,
                };
                _params->Flush(_plugin, &input, &output);
            }
            finally
            {
                contextHandle.Free();
            }
        }
        finally
        {
            NativeMemory.Free(events);
        }

        var reread = ReadParameters();
        var rereadById = new Dictionary<string, PluginParameterValue>(reread.Count, StringComparer.Ordinal);
        foreach (var value in reread)
        {
            rereadById[value.Id] = value;
        }

        foreach (var edit in edits)
        {
            if (!rereadById.TryGetValue(edit.Id, out var actual))
            {
                throw new ClapProbeException(
                    ClapProbeProtocol.ApplyFailed,
                    $"Edited parameter '{edit.Id}' disappeared after flush.");
            }

            var expected = edit.Normalized ?? 0.0;
            var actualValue = ParameterSnapshotComparer.Numeric(actual) ?? double.NaN;
            if (!WithinTolerance(expected, actualValue))
            {
                throw new ClapProbeException(
                    ClapProbeProtocol.ApplyFailed,
                    $"Parameter '{edit.Id}' reads back {ParameterSnapshotComparer.FormatNumber(actualValue)} after applying {ParameterSnapshotComparer.FormatNumber(expected)}.");
            }
        }

        return reread;
    }

    public byte[] SaveState()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_state is null || _state->Save is null)
        {
            throw new ClapProbeException(ClapProbeProtocol.Unsupported, "The plugin does not expose clap.state.save.");
        }

        using var stream = new ClapOStream();
        if (_state->Save(_plugin, stream.Native) == 0)
        {
            throw new ClapProbeException(ClapProbeProtocol.ApplyFailed, "clap.state.save returned false.");
        }

        return stream.ToArray();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        var plugin = _plugin;
        _plugin = null;
        _state = null;
        _params = null;
        _audioPorts = null;
        _notePorts = null;
        if (plugin is not null && plugin->Destroy is not null)
        {
            plugin->Destroy(plugin);
        }

        _host.Dispose();
        _library.Dispose();
        GC.SuppressFinalize(this);
    }

    private static void* GetExtension(ClapAbi.Plugin* plugin, string extensionId)
    {
        if (plugin->GetExtension is null)
        {
            return null;
        }

        var utf8 = ClapUtf8.ToNullTerminated(extensionId);
        fixed (byte* id = utf8)
        {
            return plugin->GetExtension(plugin, id);
        }
    }

    private List<ParameterBinding> ReadParameterBindings()
    {
        var bindings = new List<ParameterBinding>();
        if (_params is null || _params->GetInfo is null)
        {
            return bindings;
        }

        var count = _params->Count is null ? 0u : _params->Count(_plugin);
        for (uint index = 0; index < count; index++)
        {
            var info = new ClapAbi.ParamInfo();
            if (_params->GetInfo(_plugin, index, &info) == 0)
            {
                continue;
            }

            var name = ClapUtf8.FromFixedBuffer(info.Name, ClapAbi.ParamNameSize);
            var module = ClapUtf8.FromFixedBuffer(info.Module, ClapAbi.ParamPathSize);
            bindings.Add(new ParameterBinding(
                info.Id,
                info.Id.ToString(CultureInfo.InvariantCulture),
                info.Flags,
                (IntPtr)info.Cookie,
                name,
                module));
        }

        return bindings;
    }

    private double GetValue(ulong id)
    {
        if (_params is null || _params->GetValue is null)
        {
            throw new ClapProbeException(ClapProbeProtocol.Unsupported, "The plugin does not expose clap.params.get_value.");
        }

        var value = 0.0;
        if (_params->GetValue(_plugin, id, &value) == 0)
        {
            throw new ClapProbeException(
                ClapProbeProtocol.Unsupported,
                $"clap.params.get_value failed for parameter {id.ToString(CultureInfo.InvariantCulture)}.");
        }

        return value;
    }

    private string? ValueToText(ulong id, double value)
    {
        if (_params is null || _params->ValueToText is null)
        {
            return null;
        }

        var buffer = stackalloc byte[DisplayCapacity];
        if (_params->ValueToText(_plugin, id, value, buffer, DisplayCapacity) == 0)
        {
            return null;
        }

        return ClapUtf8.FromNullTerminated(buffer);
    }

    private static ParameterFlags MapFlags(uint flags)
    {
        var mapped = ParameterFlags.None;
        if ((flags & ClapAbi.ParamIsStepped) != 0)
        {
            mapped |= ParameterFlags.Stepped;
        }

        if ((flags & ClapAbi.ParamIsPeriodic) != 0)
        {
            mapped |= ParameterFlags.Periodic;
        }

        if ((flags & ClapAbi.ParamIsHidden) != 0)
        {
            mapped |= ParameterFlags.Hidden;
        }

        if ((flags & ClapAbi.ParamIsReadOnly) != 0)
        {
            mapped |= ParameterFlags.ReadOnly;
        }

        if ((flags & ClapAbi.ParamIsBypass) != 0)
        {
            mapped |= ParameterFlags.Bypass;
        }

        if ((flags & ClapAbi.ParamIsModulatable) != 0)
        {
            mapped |= ParameterFlags.Modulatable;
        }

        if ((flags & ClapAbi.ParamIsModulatablePerNoteId) != 0)
        {
            mapped |= ParameterFlags.PerNote;
        }

        return mapped;
    }

    private static bool WithinTolerance(double expected, double actual)
    {
        if (double.IsNaN(expected) || double.IsNaN(actual))
        {
            return double.IsNaN(expected) && double.IsNaN(actual);
        }

        if (double.IsInfinity(expected) || double.IsInfinity(actual))
        {
            return expected.Equals(actual);
        }

        var tolerance = Math.Max(
            ParameterSnapshotComparer.AbsoluteTolerance,
            ParameterSnapshotComparer.RelativeTolerance * Math.Max(Math.Abs(expected), Math.Abs(actual)));
        return Math.Abs(expected - actual) <= tolerance;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static uint InputEventsSize(ClapAbi.InputEvents* list)
    {
        try
        {
            if (list is null || list->Ctx is null)
            {
                return 0;
            }

            return GCHandle.FromIntPtr((IntPtr)list->Ctx).Target is EventListContext context
                ? (uint)context.Count
                : 0u;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static ClapAbi.EventHeader* InputEventsGet(ClapAbi.InputEvents* list, uint index)
    {
        try
        {
            if (list is null || list->Ctx is null)
            {
                return null;
            }

            if (GCHandle.FromIntPtr((IntPtr)list->Ctx).Target is not EventListContext context
                || index >= (uint)context.Count)
            {
                return null;
            }

            return (ClapAbi.EventHeader*)((byte*)context.Events + ((long)index * context.Stride));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static byte OutputEventsTryPush(ClapAbi.OutputEvents* list, ClapAbi.EventHeader* header)
    {
        _ = list;
        _ = header;
        return 1;
    }

    private sealed class EventListContext
    {
        public EventListContext(IntPtr events, int count, int stride)
        {
            Events = events;
            Count = count;
            Stride = stride;
        }

        public IntPtr Events { get; }

        public int Stride { get; }

        public int Count { get; set; }
    }

    private sealed record ParameterBinding(
        ulong Id,
        string IdText,
        uint Flags,
        IntPtr Cookie,
        string Name,
        string Module);
}
