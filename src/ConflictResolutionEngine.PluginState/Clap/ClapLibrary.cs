using System.Runtime.InteropServices;
using ConflictResolutionEngine.Native.Io;

namespace ConflictResolutionEngine.PluginState.Clap;

/// <summary>
/// Loads a CLAP shared library, resolves its exported <c>clap_entry</c>, calls
/// <c>init(plugin_path)</c> and exposes the plugin factory. Loading is allowed only for paths
/// inside an explicit allowed root (defence in depth on top of the policy checks) and never for
/// paths inside a Git work tree. Only the isolated worker process calls this type.
/// </summary>
public sealed unsafe class ClapLibrary : IDisposable
{
    private readonly ClapEntry _entry;
    private IntPtr _handle;
    private bool _initialized;
    private bool _disposed;

    private ClapLibrary(IntPtr handle, ClapEntry entry, string pluginPath)
    {
        _handle = handle;
        _entry = entry;
        _initialized = true;
        PluginPath = pluginPath;
    }

    public string PluginPath { get; }

    public ClapEntry Entry => _entry;

    /// <summary>
    /// Loads <paramref name="pluginPath"/> after re-checking it resolves under
    /// <paramref name="allowedRoot"/>, resolves <c>clap_entry</c>, validates the ABI version and calls
    /// <c>init(plugin_path)</c>. Failures throw <see cref="ClapProbeException"/> with a protocol code.
    /// </summary>
    public static ClapLibrary Load(string pluginPath, string allowedRoot)
    {
        ArgumentException.ThrowIfNullOrEmpty(pluginPath);
        ArgumentException.ThrowIfNullOrEmpty(allowedRoot);
        string resolved;
        try
        {
            resolved = PathSafety.EnsureUnder(allowedRoot, pluginPath);
        }
        catch (ArgumentException exception)
        {
            throw new ClapProbeException(ClapProbeProtocol.ProbeDenied, exception.Message);
        }

        if (ClapProbePolicy.IsInsideGitWorkTree(resolved))
        {
            throw new ClapProbeException(
                ClapProbeProtocol.ProbeDenied,
                $"Plugin path '{resolved}' is inside a Git work tree; repository paths are never probed.");
        }

        if (!File.Exists(resolved))
        {
            throw new ClapProbeException(
                ClapProbeProtocol.Unsupported,
                $"CLAP plugin '{resolved}' does not exist.");
        }

        IntPtr handle;
        try
        {
            handle = NativeLibrary.Load(resolved);
        }
        catch (Exception exception) when (exception is DllNotFoundException
            or BadImageFormatException
            or FileNotFoundException
            or IOException)
        {
            throw new ClapProbeException(
                ClapProbeProtocol.Unsupported,
                $"Could not load CLAP plugin '{resolved}': {exception.Message}");
        }

        try
        {
            if (!NativeLibrary.TryGetExport(handle, "clap_entry", out var entryAddress)
                && !NativeLibrary.TryGetExport(handle, "_clap_entry", out entryAddress))
            {
                throw new ClapProbeException(
                    ClapProbeProtocol.Unsupported,
                    $"'{resolved}' does not export a clap_entry symbol.");
            }

            var entryPointer = (ClapAbi.PluginEntry*)entryAddress;
            var entry = new ClapEntry(entryPointer);
            if (!entry.IsCompatible)
            {
                var version = entry.Version;
                throw new ClapProbeException(
                    ClapProbeProtocol.Unsupported,
                    $"CLAP entry version {version.Major}.{version.Minor}.{version.Revision} is not compatible.");
            }

            if (!entry.Init(resolved))
            {
                throw new ClapProbeException(
                    ClapProbeProtocol.LoadFailed,
                    $"CLAP entry init failed for '{resolved}'.");
            }

            return new ClapLibrary(handle, entry, resolved);
        }
        catch
        {
            NativeLibrary.Free(handle);
            throw;
        }
    }

    /// <summary>Returns the plugin factory (<c>clap.plugin-factory</c>) of the loaded plugin.</summary>
    public ClapPluginFactory GetPluginFactory()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var pointer = _entry.GetFactory(ClapAbi.PluginFactoryId);
        if (pointer is null)
        {
            throw new ClapProbeException(
                ClapProbeProtocol.Unsupported,
                "The plugin does not expose the clap.plugin-factory factory.");
        }

        return new ClapPluginFactory((ClapAbi.PluginFactory*)pointer);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_initialized)
        {
            _initialized = false;
            try
            {
                _entry.Deinit();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // Plugin deinit must never take the worker process down.
            }
        }

        if (_handle != IntPtr.Zero)
        {
            NativeLibrary.Free(_handle);
            _handle = IntPtr.Zero;
        }

        GC.SuppressFinalize(this);
    }
}
