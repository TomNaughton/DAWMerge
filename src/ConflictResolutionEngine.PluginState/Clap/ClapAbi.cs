using System.Runtime.InteropServices;

namespace ConflictResolutionEngine.PluginState.Clap;

/// <summary>
/// Mirrors the vendored CLAP 1.2.6 C ABI subset (MIT, see <c>third_party/clap</c>) exactly:
/// <c>[StructLayout(LayoutKind.Sequential)]</c> structs with unmanaged function pointers and the
/// documented ids, event constants and parameter flags. <c>ClapAbiLayoutTests</c> compares every size
/// and field offset against <c>dawmerge_abi_layout</c> exported by the synthetic test plugin.
/// </summary>
public static unsafe class ClapAbi
{
    public const uint VersionMajor = 1;
    public const uint VersionMinor = 2;
    public const uint VersionRevision = 6;

    public const string PluginFactoryId = "clap.plugin-factory";
    public const string StateExtensionId = "clap.state";
    public const string ParamsExtensionId = "clap.params";
    public const string AudioPortsExtensionId = "clap.audio-ports";
    public const string NotePortsExtensionId = "clap.note-ports";

    public const ushort CoreEventSpaceId = 0;
    public const ushort EventTypeNoteOn = 1;
    public const ushort EventTypeNoteOff = 2;
    public const ushort EventTypeParamValue = 6;

    public const uint ParamIsStepped = 1 << 0;
    public const uint ParamIsPeriodic = 1 << 1;
    public const uint ParamIsHidden = 1 << 2;
    public const uint ParamIsReadOnly = 1 << 3;
    public const uint ParamIsBypass = 1 << 4;
    public const uint ParamIsModulatable = 1 << 5;
    public const uint ParamIsModulatablePerNoteId = 1 << 6;
    public const uint ParamIsModulatablePerKey = 1 << 7;
    public const uint ParamIsModulatablePerChannel = 1 << 8;
    public const uint ParamIsModulatablePerPort = 1 << 9;
    public const uint ParamIsEnum = 1 << 10;

    public const int ParamNameSize = 256;
    public const int ParamPathSize = 1024;

    /// <summary>CLAP <c>CLAP_NAME_SIZE</c> from <c>clap/string-sizes.h</c>.</summary>
    public const int NameSize = 256;

    /// <summary>CLAP <c>CLAP_AUDIO_PORT_IS_MAIN</c> from <c>clap/audio-buffer.h</c>.</summary>
    public const uint AudioPortIsMain = 1 << 0;

    /// <summary>CLAP <c>CLAP_PROCESS_CONTINUE</c> from <c>clap/process.h</c>.</summary>
    public const int ProcessContinue = 1;

    public const string PortTypeMono = "mono";
    public const string PortTypeStereo = "stereo";

    public static Version HostVersion => new() { Major = VersionMajor, Minor = VersionMinor, Revision = VersionRevision };

    [StructLayout(LayoutKind.Sequential)]
    public struct Version
    {
        public uint Major;
        public uint Minor;
        public uint Revision;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PluginDescriptor
    {
        public Version ClapVersion;
        public byte* Id;
        public byte* Name;
        public byte* Vendor;
        public byte* Url;
        public byte* ManualUrl;
        public byte* SupportUrl;
        public byte* Version;
        public byte* Description;
        public byte** Features;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Plugin
    {
        public PluginDescriptor* Desc;
        public void* PluginData;
        public delegate* unmanaged[Cdecl]<Plugin*, byte> Init;
        public delegate* unmanaged[Cdecl]<Plugin*, void> Destroy;
        public delegate* unmanaged[Cdecl]<Plugin*, double, uint, uint, byte> Activate;
        public delegate* unmanaged[Cdecl]<Plugin*, void> Deactivate;
        public delegate* unmanaged[Cdecl]<Plugin*, byte> StartProcessing;
        public delegate* unmanaged[Cdecl]<Plugin*, void> StopProcessing;
        public delegate* unmanaged[Cdecl]<Plugin*, void> Reset;
        public delegate* unmanaged[Cdecl]<Plugin*, void*, int> Process;
        public delegate* unmanaged[Cdecl]<Plugin*, byte*, void*> GetExtension;
        public delegate* unmanaged[Cdecl]<Plugin*, void> OnMainThread;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PluginFactory
    {
        public delegate* unmanaged[Cdecl]<PluginFactory*, uint> GetPluginCount;
        public delegate* unmanaged[Cdecl]<PluginFactory*, uint, PluginDescriptor*> GetPluginDescriptor;
        public delegate* unmanaged[Cdecl]<PluginFactory*, Host*, byte*, Plugin*> CreatePlugin;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct Host
    {
        public Version ClapVersion;
        public void* HostData;
        public byte* Name;
        public byte* Vendor;
        public byte* Url;
        public byte* Version;
        public delegate* unmanaged[Cdecl]<Host*, byte*, void*> GetExtension;
        public delegate* unmanaged[Cdecl]<Host*, void> RequestRestart;
        public delegate* unmanaged[Cdecl]<Host*, void> RequestProcess;
        public delegate* unmanaged[Cdecl]<Host*, void> RequestCallback;
    }

#pragma warning disable CA1711 // Mirrors of the CLAP clap_istream_t / clap_ostream_t C struct names.
    [StructLayout(LayoutKind.Sequential)]
    public struct IStream
    {
        public void* Ctx;
        public delegate* unmanaged[Cdecl]<IStream*, void*, ulong, long> Read;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OStream
    {
        public void* Ctx;
        public delegate* unmanaged[Cdecl]<OStream*, void*, ulong, long> Write;
    }
#pragma warning restore CA1711

    [StructLayout(LayoutKind.Sequential)]
    public struct PluginState
    {
        public delegate* unmanaged[Cdecl]<Plugin*, OStream*, byte> Save;
        public delegate* unmanaged[Cdecl]<Plugin*, IStream*, byte> Load;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HostState
    {
        public delegate* unmanaged[Cdecl]<Host*, void> MarkDirty;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PluginParams
    {
        public delegate* unmanaged[Cdecl]<Plugin*, uint> Count;
        public delegate* unmanaged[Cdecl]<Plugin*, uint, ParamInfo*, byte> GetInfo;
        public delegate* unmanaged[Cdecl]<Plugin*, ulong, double*, byte> GetValue;
        public delegate* unmanaged[Cdecl]<Plugin*, ulong, double, byte*, uint, byte> ValueToText;
        public delegate* unmanaged[Cdecl]<Plugin*, ulong, byte*, double*, byte> TextToValue;
        public delegate* unmanaged[Cdecl]<Plugin*, InputEvents*, OutputEvents*, void> Flush;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HostParams
    {
        public delegate* unmanaged[Cdecl]<Host*, uint, void> Rescan;
        public delegate* unmanaged[Cdecl]<Host*, ulong, uint, void> Clear;
        public delegate* unmanaged[Cdecl]<Host*, void> RequestFlush;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ParamInfo
    {
        public ulong Id;
        public uint Flags;
        public void* Cookie;
        public fixed byte Name[ParamNameSize];
        public fixed byte Module[ParamPathSize];
        public double MinValue;
        public double MaxValue;
        public double DefaultValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct InputEvents
    {
        public void* Ctx;
        public delegate* unmanaged[Cdecl]<InputEvents*, uint> Size;
        public delegate* unmanaged[Cdecl]<InputEvents*, uint, EventHeader*> Get;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct OutputEvents
    {
        public void* Ctx;
        public delegate* unmanaged[Cdecl]<OutputEvents*, EventHeader*, byte> TryPush;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct EventHeader
    {
        public uint Size;
        public uint Time;
        public ushort SpaceId;
        public ushort Type;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct EventParamValue
    {
        public EventHeader Header;
        public ulong ParamId;
        public void* Cookie;
        public int NoteId;
        public short PortIndex;
        public short Channel;
        public short Key;
        public double Value;
    }

    /// <summary>Mirror of <c>clap_audio_buffer_t</c> (<c>clap/audio-buffer.h</c>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct AudioBuffer
    {
        public float** Data32;
        public double** Data64;
        public uint ChannelCount;
        public uint Latency;
        public ulong ConstantMask;
    }

    /// <summary>
    /// Mirror of <c>clap_process_t</c> (<c>clap/process.h</c>). The transport event is always
    /// <c>null</c> in the render probe; the host fills frames, buffers and events per block.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct Process
    {
        public long SteadyTime;
        public uint FramesCount;
        public void* Transport;
        public AudioBuffer* AudioInputs;
        public AudioBuffer* AudioOutputs;
        public uint AudioInputsCount;
        public uint AudioOutputsCount;
        public InputEvents* InEvents;
        public OutputEvents* OutEvents;
    }

    /// <summary>Mirror of <c>clap_audio_port_info_t</c> (<c>clap/ext/audio-ports.h</c>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct AudioPortInfo
    {
        public ulong Id;
        public fixed byte Name[NameSize];
        public uint Flags;
        public uint ChannelCount;
        public byte* PortType;
        public ulong InPlacePair;
    }

    /// <summary>Mirror of <c>clap_plugin_audio_ports_t</c> (<c>clap/ext/audio-ports.h</c>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct PluginAudioPorts
    {
        public delegate* unmanaged[Cdecl]<Plugin*, byte, uint> Count;
        public delegate* unmanaged[Cdecl]<Plugin*, uint, byte, AudioPortInfo*, byte> Get;
    }

    /// <summary>Mirror of <c>clap_note_port_info_t</c> (<c>clap/ext/note-ports.h</c>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct NotePortInfo
    {
        public ulong Id;
        public uint SupportedDialects;
        public uint PreferredDialect;
        public fixed byte Name[NameSize];
    }

    /// <summary>Mirror of <c>clap_plugin_note_ports_t</c> (<c>clap/ext/note-ports.h</c>).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct PluginNotePorts
    {
        public delegate* unmanaged[Cdecl]<Plugin*, byte, uint> Count;
        public delegate* unmanaged[Cdecl]<Plugin*, uint, byte, NotePortInfo*, byte> Get;
    }

    /// <summary>
    /// Mirror of <c>clap_event_note_t</c> (CLAP 1.2 <c>clap/events.h</c>): the payload of both
    /// <c>CLAP_EVENT_NOTE_ON</c> and <c>CLAP_EVENT_NOTE_OFF</c>. The vendored header subset omits
    /// the note struct; the layout follows the public CLAP 1.2 specification.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct EventNote
    {
        public EventHeader Header;
        public int NoteId;
        public short PortIndex;
        public short Channel;
        public short Key;
        public double Velocity;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PluginEntry
    {
        public Version ClapVersion;
        public delegate* unmanaged[Cdecl]<byte*, byte> Init;
        public delegate* unmanaged[Cdecl]<void> Deinit;
        public delegate* unmanaged[Cdecl]<byte*, void*> GetFactory;
    }
}
