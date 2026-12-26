using System.Reflection;
using System.Runtime.InteropServices;
using ConflictResolutionEngine.PluginState.Clap;
using ConflictResolutionEngine.Tests.Fixtures;

namespace ConflictResolutionEngine.Tests.PluginState;

/// <summary>
/// Guards the CLAP ABI mirror: constants and field counts always run; sizes/offsets are compared
/// with <c>dawmerge_abi_layout</c> exported by the synthetic native test plugin and skip with a
/// clear reason when the binary is absent.
/// </summary>
public sealed class ClapAbiLayoutTests
{
    [Fact]
    public void Constants_MatchTheDocumentedClapAbi()
    {
        Assert.Equal("clap.plugin-factory", ClapAbi.PluginFactoryId);
        Assert.Equal("clap.state", ClapAbi.StateExtensionId);
        Assert.Equal("clap.params", ClapAbi.ParamsExtensionId);
        Assert.Equal("clap.audio-ports", ClapAbi.AudioPortsExtensionId);
        Assert.Equal("clap.note-ports", ClapAbi.NotePortsExtensionId);
        Assert.Equal(0, ClapAbi.CoreEventSpaceId);
        Assert.Equal(6, ClapAbi.EventTypeParamValue);
        Assert.Equal(1u, ClapAbi.ParamIsStepped);
        Assert.Equal(4u, ClapAbi.ParamIsHidden);
        Assert.Equal(1u << 6, ClapAbi.ParamIsModulatablePerNoteId);
        Assert.Equal(256, ClapAbi.ParamNameSize);
        Assert.Equal(1024, ClapAbi.ParamPathSize);
        Assert.Equal(1u, ClapAbi.VersionMajor);
        Assert.Equal(2u, ClapAbi.VersionMinor);
    }

    [Fact]
    public void ManagedStructs_HaveTheMirroredFieldCounts()
    {
        Assert.Equal(3, CountFields(typeof(ClapAbi.Version)));
        Assert.Equal(4, CountFields(typeof(ClapAbi.PluginEntry)));
        Assert.Equal(10, CountFields(typeof(ClapAbi.PluginDescriptor)));
        Assert.Equal(12, CountFields(typeof(ClapAbi.Plugin)));
        Assert.Equal(3, CountFields(typeof(ClapAbi.PluginFactory)));
        Assert.Equal(10, CountFields(typeof(ClapAbi.Host)));
        Assert.Equal(2, CountFields(typeof(ClapAbi.PluginState)));
        Assert.Equal(1, CountFields(typeof(ClapAbi.HostState)));
        Assert.Equal(2, CountFields(typeof(ClapAbi.IStream)));
        Assert.Equal(2, CountFields(typeof(ClapAbi.OStream)));
        Assert.Equal(6, CountFields(typeof(ClapAbi.PluginParams)));
        Assert.Equal(3, CountFields(typeof(ClapAbi.HostParams)));
        Assert.Equal(8, CountFields(typeof(ClapAbi.ParamInfo)));
        Assert.Equal(3, CountFields(typeof(ClapAbi.InputEvents)));
        Assert.Equal(2, CountFields(typeof(ClapAbi.OutputEvents)));
        Assert.Equal(5, CountFields(typeof(ClapAbi.EventHeader)));
        Assert.Equal(8, CountFields(typeof(ClapAbi.EventParamValue)));
        Assert.Equal(5, CountFields(typeof(ClapAbi.AudioBuffer)));
        Assert.Equal(9, CountFields(typeof(ClapAbi.Process)));
        Assert.Equal(6, CountFields(typeof(ClapAbi.AudioPortInfo)));
        Assert.Equal(2, CountFields(typeof(ClapAbi.PluginAudioPorts)));
        Assert.Equal(4, CountFields(typeof(ClapAbi.NotePortInfo)));
        Assert.Equal(2, CountFields(typeof(ClapAbi.PluginNotePorts)));
        Assert.Equal(6, CountFields(typeof(ClapAbi.EventNote)));
    }

    [Fact]
    public void ManagedLayout_MatchesDocumentedSizesAndOffsets()
    {
        if (IntPtr.Size != 8)
        {
            Assert.Skip("The managed layout assertions assume a 64-bit process.");
            return;
        }

        Assert.Equal(12, Marshal.SizeOf<ClapAbi.Version>());
        Assert.Equal(40, Marshal.SizeOf<ClapAbi.PluginEntry>());
        Assert.Equal(88, Marshal.SizeOf<ClapAbi.PluginDescriptor>());
        Assert.Equal(96, Marshal.SizeOf<ClapAbi.Plugin>());
        Assert.Equal(24, Marshal.SizeOf<ClapAbi.PluginFactory>());
        Assert.Equal(88, Marshal.SizeOf<ClapAbi.Host>());
        Assert.Equal(16, Marshal.SizeOf<ClapAbi.PluginState>());
        Assert.Equal(8, Marshal.SizeOf<ClapAbi.HostState>());
        Assert.Equal(16, Marshal.SizeOf<ClapAbi.IStream>());
        Assert.Equal(16, Marshal.SizeOf<ClapAbi.OStream>());
        Assert.Equal(48, Marshal.SizeOf<ClapAbi.PluginParams>());
        Assert.Equal(24, Marshal.SizeOf<ClapAbi.HostParams>());
        Assert.Equal(1328, Marshal.SizeOf<ClapAbi.ParamInfo>());
        Assert.Equal(24, Marshal.SizeOf<ClapAbi.InputEvents>());
        Assert.Equal(16, Marshal.SizeOf<ClapAbi.OutputEvents>());
        Assert.Equal(16, Marshal.SizeOf<ClapAbi.EventHeader>());
        Assert.Equal(56, Marshal.SizeOf<ClapAbi.EventParamValue>());
        Assert.Equal(32, Marshal.SizeOf<ClapAbi.AudioBuffer>());
        Assert.Equal(64, Marshal.SizeOf<ClapAbi.Process>());
        Assert.Equal(288, Marshal.SizeOf<ClapAbi.AudioPortInfo>());
        Assert.Equal(16, Marshal.SizeOf<ClapAbi.PluginAudioPorts>());
        Assert.Equal(272, Marshal.SizeOf<ClapAbi.NotePortInfo>());
        Assert.Equal(16, Marshal.SizeOf<ClapAbi.PluginNotePorts>());
        Assert.Equal(40, Marshal.SizeOf<ClapAbi.EventNote>());

        Assert.Equal(16L, OffsetOf<ClapAbi.PluginDescriptor>(nameof(ClapAbi.PluginDescriptor.Id)));
        Assert.Equal(24L, OffsetOf<ClapAbi.ParamInfo>(nameof(ClapAbi.ParamInfo.Name)));
        Assert.Equal(280L, OffsetOf<ClapAbi.ParamInfo>(nameof(ClapAbi.ParamInfo.Module)));
        Assert.Equal(1304L, OffsetOf<ClapAbi.ParamInfo>(nameof(ClapAbi.ParamInfo.MinValue)));
        Assert.Equal(48L, OffsetOf<ClapAbi.EventParamValue>(nameof(ClapAbi.EventParamValue.Value)));
        Assert.Equal(16L, OffsetOf<ClapAbi.Process>(nameof(ClapAbi.Process.Transport)));
        Assert.Equal(24L, OffsetOf<ClapAbi.Process>(nameof(ClapAbi.Process.AudioInputs)));
        Assert.Equal(48L, OffsetOf<ClapAbi.Process>(nameof(ClapAbi.Process.InEvents)));
        Assert.Equal(272L, OffsetOf<ClapAbi.AudioPortInfo>(nameof(ClapAbi.AudioPortInfo.PortType)));
        Assert.Equal(280L, OffsetOf<ClapAbi.AudioPortInfo>(nameof(ClapAbi.AudioPortInfo.InPlacePair)));
        Assert.Equal(16L, OffsetOf<ClapAbi.NotePortInfo>(nameof(ClapAbi.NotePortInfo.Name)));
        Assert.Equal(32L, OffsetOf<ClapAbi.EventNote>(nameof(ClapAbi.EventNote.Velocity)));
    }

    [Fact]
    public void Native_LayoutMatchesManagedMirror()
    {
        if (IntPtr.Size != 8)
        {
            Assert.Skip("The native ABI layout comparison assumes a 64-bit process.");
            return;
        }

        var pluginPath = SyntheticClapPluginLocator.Find();
        if (pluginPath is null)
        {
            Assert.Skip(SyntheticClapPluginLocator.SkipReason);
            return;
        }

        var handle = NativeLibrary.Load(pluginPath);
        try
        {
            Assert.True(
                NativeLibrary.TryGetExport(handle, "dawmerge_abi_layout", out var export),
                "The test plugin does not export dawmerge_abi_layout.");
            var layout = Marshal.GetDelegateForFunctionPointer<AbiLayoutDelegate>(export);
            var entries = ExpectedLayout();
            var buffer = Marshal.AllocHGlobal(entries.Count * sizeof(ulong));
            try
            {
                var count = layout(buffer);
                Assert.Equal((uint)entries.Count, count);
                for (var index = 0; index < entries.Count; index++)
                {
                    var native = Marshal.ReadInt64(buffer, index * sizeof(ulong));
                    Assert.True(
                        entries[index].Value == native,
                        $"Layout mismatch at {index} ({entries[index].Name}): native {native}, managed {entries[index].Value}.");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    private static int CountFields(Type type)
    {
        return type.GetFields(BindingFlags.Public | BindingFlags.Instance).Length;
    }

    private static long OffsetOf<T>(string field)
    {
        return Marshal.OffsetOf<T>(field).ToInt64();
    }

    private static void AddSize<T>(List<(string Name, long Value)> entries, string owner)
    {
        entries.Add((owner + ".size", Marshal.SizeOf<T>()));
    }

    private static void AddOffset<T>(List<(string Name, long Value)> entries, string owner, string field)
    {
        entries.Add((owner + "." + field, Marshal.OffsetOf<T>(field).ToInt64()));
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate uint AbiLayoutDelegate(IntPtr output);

    private static List<(string Name, long Value)> ExpectedLayout()
    {
        var entries = new List<(string Name, long Value)>();
        AddVersion(entries);
        AddEntry(entries);
        AddDescriptor(entries);
        AddPlugin(entries);
        AddFactory(entries);
        AddHost(entries);
        AddState(entries);
        AddStreams(entries);
        AddParams(entries);
        AddEvents(entries);
        return entries;
    }

    private static void AddVersion(List<(string Name, long Value)> entries)
    {
        AddSize<ClapAbi.Version>(entries, "version");
        AddOffset<ClapAbi.Version>(entries, "version", nameof(ClapAbi.Version.Major));
        AddOffset<ClapAbi.Version>(entries, "version", nameof(ClapAbi.Version.Minor));
        AddOffset<ClapAbi.Version>(entries, "version", nameof(ClapAbi.Version.Revision));
    }

    private static void AddEntry(List<(string Name, long Value)> entries)
    {
        AddSize<ClapAbi.PluginEntry>(entries, "entry");
        AddOffset<ClapAbi.PluginEntry>(entries, "entry", nameof(ClapAbi.PluginEntry.ClapVersion));
        AddOffset<ClapAbi.PluginEntry>(entries, "entry", nameof(ClapAbi.PluginEntry.Init));
        AddOffset<ClapAbi.PluginEntry>(entries, "entry", nameof(ClapAbi.PluginEntry.Deinit));
        AddOffset<ClapAbi.PluginEntry>(entries, "entry", nameof(ClapAbi.PluginEntry.GetFactory));
    }

    private static void AddDescriptor(List<(string Name, long Value)> entries)
    {
        AddSize<ClapAbi.PluginDescriptor>(entries, "descriptor");
        AddOffset<ClapAbi.PluginDescriptor>(entries, "descriptor", nameof(ClapAbi.PluginDescriptor.ClapVersion));
        AddOffset<ClapAbi.PluginDescriptor>(entries, "descriptor", nameof(ClapAbi.PluginDescriptor.Id));
        AddOffset<ClapAbi.PluginDescriptor>(entries, "descriptor", nameof(ClapAbi.PluginDescriptor.Name));
        AddOffset<ClapAbi.PluginDescriptor>(entries, "descriptor", nameof(ClapAbi.PluginDescriptor.Vendor));
        AddOffset<ClapAbi.PluginDescriptor>(entries, "descriptor", nameof(ClapAbi.PluginDescriptor.Url));
        AddOffset<ClapAbi.PluginDescriptor>(entries, "descriptor", nameof(ClapAbi.PluginDescriptor.ManualUrl));
        AddOffset<ClapAbi.PluginDescriptor>(entries, "descriptor", nameof(ClapAbi.PluginDescriptor.SupportUrl));
        AddOffset<ClapAbi.PluginDescriptor>(entries, "descriptor", nameof(ClapAbi.PluginDescriptor.Version));
        AddOffset<ClapAbi.PluginDescriptor>(entries, "descriptor", nameof(ClapAbi.PluginDescriptor.Description));
        AddOffset<ClapAbi.PluginDescriptor>(entries, "descriptor", nameof(ClapAbi.PluginDescriptor.Features));
    }

    private static void AddPlugin(List<(string Name, long Value)> entries)
    {
        AddSize<ClapAbi.Plugin>(entries, "plugin");
        AddOffset<ClapAbi.Plugin>(entries, "plugin", nameof(ClapAbi.Plugin.Desc));
        AddOffset<ClapAbi.Plugin>(entries, "plugin", nameof(ClapAbi.Plugin.PluginData));
        AddOffset<ClapAbi.Plugin>(entries, "plugin", nameof(ClapAbi.Plugin.Init));
        AddOffset<ClapAbi.Plugin>(entries, "plugin", nameof(ClapAbi.Plugin.Destroy));
        AddOffset<ClapAbi.Plugin>(entries, "plugin", nameof(ClapAbi.Plugin.Activate));
        AddOffset<ClapAbi.Plugin>(entries, "plugin", nameof(ClapAbi.Plugin.Deactivate));
        AddOffset<ClapAbi.Plugin>(entries, "plugin", nameof(ClapAbi.Plugin.StartProcessing));
        AddOffset<ClapAbi.Plugin>(entries, "plugin", nameof(ClapAbi.Plugin.StopProcessing));
        AddOffset<ClapAbi.Plugin>(entries, "plugin", nameof(ClapAbi.Plugin.Reset));
        AddOffset<ClapAbi.Plugin>(entries, "plugin", nameof(ClapAbi.Plugin.Process));
        AddOffset<ClapAbi.Plugin>(entries, "plugin", nameof(ClapAbi.Plugin.GetExtension));
        AddOffset<ClapAbi.Plugin>(entries, "plugin", nameof(ClapAbi.Plugin.OnMainThread));
    }

    private static void AddFactory(List<(string Name, long Value)> entries)
    {
        AddSize<ClapAbi.PluginFactory>(entries, "factory");
        AddOffset<ClapAbi.PluginFactory>(entries, "factory", nameof(ClapAbi.PluginFactory.GetPluginCount));
        AddOffset<ClapAbi.PluginFactory>(entries, "factory", nameof(ClapAbi.PluginFactory.GetPluginDescriptor));
        AddOffset<ClapAbi.PluginFactory>(entries, "factory", nameof(ClapAbi.PluginFactory.CreatePlugin));
    }

    private static void AddHost(List<(string Name, long Value)> entries)
    {
        AddSize<ClapAbi.Host>(entries, "host");
        AddOffset<ClapAbi.Host>(entries, "host", nameof(ClapAbi.Host.ClapVersion));
        AddOffset<ClapAbi.Host>(entries, "host", nameof(ClapAbi.Host.HostData));
        AddOffset<ClapAbi.Host>(entries, "host", nameof(ClapAbi.Host.Name));
        AddOffset<ClapAbi.Host>(entries, "host", nameof(ClapAbi.Host.Vendor));
        AddOffset<ClapAbi.Host>(entries, "host", nameof(ClapAbi.Host.Url));
        AddOffset<ClapAbi.Host>(entries, "host", nameof(ClapAbi.Host.Version));
        AddOffset<ClapAbi.Host>(entries, "host", nameof(ClapAbi.Host.GetExtension));
        AddOffset<ClapAbi.Host>(entries, "host", nameof(ClapAbi.Host.RequestRestart));
        AddOffset<ClapAbi.Host>(entries, "host", nameof(ClapAbi.Host.RequestProcess));
        AddOffset<ClapAbi.Host>(entries, "host", nameof(ClapAbi.Host.RequestCallback));
    }

    private static void AddState(List<(string Name, long Value)> entries)
    {
        AddSize<ClapAbi.PluginState>(entries, "state");
        AddOffset<ClapAbi.PluginState>(entries, "state", nameof(ClapAbi.PluginState.Save));
        AddOffset<ClapAbi.PluginState>(entries, "state", nameof(ClapAbi.PluginState.Load));
        AddSize<ClapAbi.HostState>(entries, "host_state");
        AddOffset<ClapAbi.HostState>(entries, "host_state", nameof(ClapAbi.HostState.MarkDirty));
    }

    private static void AddStreams(List<(string Name, long Value)> entries)
    {
        AddSize<ClapAbi.IStream>(entries, "istream");
        AddOffset<ClapAbi.IStream>(entries, "istream", nameof(ClapAbi.IStream.Ctx));
        AddOffset<ClapAbi.IStream>(entries, "istream", nameof(ClapAbi.IStream.Read));
        AddSize<ClapAbi.OStream>(entries, "ostream");
        AddOffset<ClapAbi.OStream>(entries, "ostream", nameof(ClapAbi.OStream.Ctx));
        AddOffset<ClapAbi.OStream>(entries, "ostream", nameof(ClapAbi.OStream.Write));
    }

    private static void AddParams(List<(string Name, long Value)> entries)
    {
        AddSize<ClapAbi.PluginParams>(entries, "params");
        AddOffset<ClapAbi.PluginParams>(entries, "params", nameof(ClapAbi.PluginParams.Count));
        AddOffset<ClapAbi.PluginParams>(entries, "params", nameof(ClapAbi.PluginParams.GetInfo));
        AddOffset<ClapAbi.PluginParams>(entries, "params", nameof(ClapAbi.PluginParams.GetValue));
        AddOffset<ClapAbi.PluginParams>(entries, "params", nameof(ClapAbi.PluginParams.ValueToText));
        AddOffset<ClapAbi.PluginParams>(entries, "params", nameof(ClapAbi.PluginParams.TextToValue));
        AddOffset<ClapAbi.PluginParams>(entries, "params", nameof(ClapAbi.PluginParams.Flush));
        AddSize<ClapAbi.HostParams>(entries, "host_params");
        AddOffset<ClapAbi.HostParams>(entries, "host_params", nameof(ClapAbi.HostParams.Rescan));
        AddOffset<ClapAbi.HostParams>(entries, "host_params", nameof(ClapAbi.HostParams.Clear));
        AddOffset<ClapAbi.HostParams>(entries, "host_params", nameof(ClapAbi.HostParams.RequestFlush));
        AddSize<ClapAbi.ParamInfo>(entries, "param_info");
        AddOffset<ClapAbi.ParamInfo>(entries, "param_info", nameof(ClapAbi.ParamInfo.Id));
        AddOffset<ClapAbi.ParamInfo>(entries, "param_info", nameof(ClapAbi.ParamInfo.Flags));
        AddOffset<ClapAbi.ParamInfo>(entries, "param_info", nameof(ClapAbi.ParamInfo.Cookie));
        AddOffset<ClapAbi.ParamInfo>(entries, "param_info", nameof(ClapAbi.ParamInfo.Name));
        AddOffset<ClapAbi.ParamInfo>(entries, "param_info", nameof(ClapAbi.ParamInfo.Module));
        AddOffset<ClapAbi.ParamInfo>(entries, "param_info", nameof(ClapAbi.ParamInfo.MinValue));
        AddOffset<ClapAbi.ParamInfo>(entries, "param_info", nameof(ClapAbi.ParamInfo.MaxValue));
        AddOffset<ClapAbi.ParamInfo>(entries, "param_info", nameof(ClapAbi.ParamInfo.DefaultValue));
    }

    private static void AddEvents(List<(string Name, long Value)> entries)
    {
        AddSize<ClapAbi.InputEvents>(entries, "input_events");
        AddOffset<ClapAbi.InputEvents>(entries, "input_events", nameof(ClapAbi.InputEvents.Ctx));
        AddOffset<ClapAbi.InputEvents>(entries, "input_events", nameof(ClapAbi.InputEvents.Size));
        AddOffset<ClapAbi.InputEvents>(entries, "input_events", nameof(ClapAbi.InputEvents.Get));
        AddSize<ClapAbi.OutputEvents>(entries, "output_events");
        AddOffset<ClapAbi.OutputEvents>(entries, "output_events", nameof(ClapAbi.OutputEvents.Ctx));
        AddOffset<ClapAbi.OutputEvents>(entries, "output_events", nameof(ClapAbi.OutputEvents.TryPush));
        AddSize<ClapAbi.EventHeader>(entries, "event_header");
        AddOffset<ClapAbi.EventHeader>(entries, "event_header", nameof(ClapAbi.EventHeader.Size));
        AddOffset<ClapAbi.EventHeader>(entries, "event_header", nameof(ClapAbi.EventHeader.Time));
        AddOffset<ClapAbi.EventHeader>(entries, "event_header", nameof(ClapAbi.EventHeader.SpaceId));
        AddOffset<ClapAbi.EventHeader>(entries, "event_header", nameof(ClapAbi.EventHeader.Type));
        AddOffset<ClapAbi.EventHeader>(entries, "event_header", nameof(ClapAbi.EventHeader.Flags));
        AddSize<ClapAbi.EventParamValue>(entries, "event_param_value");
        AddOffset<ClapAbi.EventParamValue>(entries, "event_param_value", nameof(ClapAbi.EventParamValue.Header));
        AddOffset<ClapAbi.EventParamValue>(entries, "event_param_value", nameof(ClapAbi.EventParamValue.ParamId));
        AddOffset<ClapAbi.EventParamValue>(entries, "event_param_value", nameof(ClapAbi.EventParamValue.Cookie));
        AddOffset<ClapAbi.EventParamValue>(entries, "event_param_value", nameof(ClapAbi.EventParamValue.NoteId));
        AddOffset<ClapAbi.EventParamValue>(entries, "event_param_value", nameof(ClapAbi.EventParamValue.PortIndex));
        AddOffset<ClapAbi.EventParamValue>(entries, "event_param_value", nameof(ClapAbi.EventParamValue.Channel));
        AddOffset<ClapAbi.EventParamValue>(entries, "event_param_value", nameof(ClapAbi.EventParamValue.Key));
        AddOffset<ClapAbi.EventParamValue>(entries, "event_param_value", nameof(ClapAbi.EventParamValue.Value));
    }
}
