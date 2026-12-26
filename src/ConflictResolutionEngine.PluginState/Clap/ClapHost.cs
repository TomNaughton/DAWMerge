using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ConflictResolutionEngine.PluginState.Clap;

/// <summary>
/// The host side of one CLAP plugin instance: a pinned <c>clap_host_t</c> whose static
/// <see cref="UnmanagedCallersOnlyAttribute"/> callbacks dispatch through a <see cref="GCHandle"/>
/// stored in <c>host_data</c>. Host extensions expose <c>clap.params</c> and <c>clap.state</c>;
/// callbacks only record flags and never let managed exceptions cross the ABI boundary.
/// </summary>
public sealed unsafe class ClapHost : IDisposable
{
    private readonly GCHandle _self;
    private readonly IntPtr _name;
    private readonly IntPtr _vendor;
    private readonly IntPtr _url;
    private readonly IntPtr _version;
    private ClapAbi.Host* _host;
    private bool _disposed;

    public ClapHost()
    {
        _self = GCHandle.Alloc(this);
        _name = Marshal.StringToCoTaskMemUTF8("dawmerge");
        _vendor = Marshal.StringToCoTaskMemUTF8("dawmerge");
        _url = Marshal.StringToCoTaskMemUTF8(string.Empty);
        _version = Marshal.StringToCoTaskMemUTF8("0.1.0");
        _host = (ClapAbi.Host*)NativeMemory.AllocZeroed((nuint)sizeof(ClapAbi.Host));
        _host->ClapVersion = ClapAbi.HostVersion;
        _host->HostData = (void*)GCHandle.ToIntPtr(_self);
        _host->Name = (byte*)_name;
        _host->Vendor = (byte*)_vendor;
        _host->Url = (byte*)_url;
        _host->Version = (byte*)_version;
        _host->GetExtension = &GetExtensionCallback;
        _host->RequestRestart = &RequestRestartCallback;
        _host->RequestProcess = &RequestProcessCallback;
        _host->RequestCallback = &RequestCallbackCallback;
    }

    public ClapAbi.Host* Native
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _host;
        }
    }

    public bool RestartRequested { get; private set; }

    public bool ProcessRequested { get; private set; }

    public bool CallbackRequested { get; private set; }

    public bool FlushRequested { get; private set; }

    public uint RescanFlags { get; private set; }

    public int ClearCount { get; private set; }

    public uint LastClearFlags { get; private set; }

    public bool StateDirtyMarked { get; private set; }

    private static ClapHost? FromHost(ClapAbi.Host* host)
    {
        if (host is null || host->HostData is null)
        {
            return null;
        }

        return GCHandle.FromIntPtr((IntPtr)host->HostData).Target as ClapHost;
    }

    internal void RecordRestart() => RestartRequested = true;

    internal void RecordProcess() => ProcessRequested = true;

    internal void RecordCallback() => CallbackRequested = true;

    internal void RecordRescan(uint flags) => RescanFlags |= flags;

    internal void RecordClear(uint flags)
    {
        ClearCount++;
        LastClearFlags = flags;
    }

    internal void RecordFlushRequest() => FlushRequested = true;

    internal void RecordStateDirty() => StateDirtyMarked = true;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void* GetExtensionCallback(ClapAbi.Host* host, byte* extensionId)
    {
        try
        {
            if (host is null || extensionId is null || FromHost(host) is null)
            {
                return null;
            }

            if (ClapUtf8.Equals(extensionId, ClapAbi.ParamsExtensionId))
            {
                return ClapHostExtensions.ParamsPointer;
            }

            if (ClapUtf8.Equals(extensionId, ClapAbi.StateExtensionId))
            {
                return ClapHostExtensions.StatePointer;
            }

            return null;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void RequestRestartCallback(ClapAbi.Host* host)
    {
        try
        {
            FromHost(host)?.RecordRestart();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Host callbacks never throw across the ABI boundary.
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void RequestProcessCallback(ClapAbi.Host* host)
    {
        try
        {
            FromHost(host)?.RecordProcess();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Host callbacks never throw across the ABI boundary.
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void RequestCallbackCallback(ClapAbi.Host* host)
    {
        try
        {
            FromHost(host)?.RecordCallback();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Host callbacks never throw across the ABI boundary.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_host is not null)
        {
            NativeMemory.Free(_host);
            _host = null;
        }

        Marshal.FreeCoTaskMem(_name);
        Marshal.FreeCoTaskMem(_vendor);
        Marshal.FreeCoTaskMem(_url);
        Marshal.FreeCoTaskMem(_version);
        if (_self.IsAllocated)
        {
            _self.Free();
        }

        GC.SuppressFinalize(this);
    }

}

/// <summary>Process-wide <c>clap_host_params</c> and <c>clap_host_state</c> extension tables.</summary>
internal static unsafe class ClapHostExtensions
{
    private static readonly ClapAbi.HostParams* ParamsExtension;
    private static readonly ClapAbi.HostState* StateExtension;

    static ClapHostExtensions()
    {
        ParamsExtension = (ClapAbi.HostParams*)NativeMemory.AllocZeroed((nuint)sizeof(ClapAbi.HostParams));
        ParamsExtension->Rescan = &RescanCallback;
        ParamsExtension->Clear = &ClearCallback;
        ParamsExtension->RequestFlush = &RequestFlushCallback;
        StateExtension = (ClapAbi.HostState*)NativeMemory.AllocZeroed((nuint)sizeof(ClapAbi.HostState));
        StateExtension->MarkDirty = &MarkDirtyCallback;
    }

    public static void* ParamsPointer => ParamsExtension;

    public static void* StatePointer => StateExtension;

    private static ClapHost? FromHost(ClapAbi.Host* host)
    {
        if (host is null || host->HostData is null)
        {
            return null;
        }

        return GCHandle.FromIntPtr((IntPtr)host->HostData).Target as ClapHost;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void RescanCallback(ClapAbi.Host* host, uint flags)
    {
        try
        {
            FromHost(host)?.RecordRescan(flags);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Host callbacks never throw across the ABI boundary.
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void ClearCallback(ClapAbi.Host* host, ulong paramId, uint flags)
    {
        _ = paramId;
        try
        {
            FromHost(host)?.RecordClear(flags);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Host callbacks never throw across the ABI boundary.
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void RequestFlushCallback(ClapAbi.Host* host)
    {
        try
        {
            FromHost(host)?.RecordFlushRequest();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Host callbacks never throw across the ABI boundary.
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void MarkDirtyCallback(ClapAbi.Host* host)
    {
        try
        {
            FromHost(host)?.RecordStateDirty();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Host callbacks never throw across the ABI boundary.
        }
    }
}
