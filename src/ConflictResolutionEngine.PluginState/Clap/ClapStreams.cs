using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ConflictResolutionEngine.PluginState.Clap;

/// <summary>
/// Output stream over a growing <see cref="MemoryStream"/> exposed as <c>clap_ostream_t</c>.
/// <c>write</c> returns the number of bytes written and <c>-1</c> on error.
/// </summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Mirror of the CLAP clap_ostream_t stream wrapper name.")]
public sealed unsafe class ClapOStream : IDisposable
{
    private readonly MemoryStream _buffer = new();
    private GCHandle _self;
    private ClapAbi.OStream* _stream;
    private bool _disposed;

    public ClapOStream()
    {
        _self = GCHandle.Alloc(this);
        _stream = (ClapAbi.OStream*)NativeMemory.AllocZeroed((nuint)sizeof(ClapAbi.OStream));
        _stream->Ctx = (void*)GCHandle.ToIntPtr(_self);
        _stream->Write = &WriteCallback;
    }

    public ClapAbi.OStream* Native
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _stream;
        }
    }

    public byte[] ToArray()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _buffer.ToArray();
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static long WriteCallback(ClapAbi.OStream* stream, void* buffer, ulong size)
    {
        try
        {
            if (stream is null || stream->Ctx is null)
            {
                return -1;
            }

            if (GCHandle.FromIntPtr((IntPtr)stream->Ctx).Target is not ClapOStream target)
            {
                return -1;
            }

            if (size == 0)
            {
                return 0;
            }

            if (buffer is null || size > int.MaxValue)
            {
                return -1;
            }

            target._buffer.Write(new ReadOnlySpan<byte>(buffer, (int)size));
            return (long)size;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return -1;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_stream is not null)
        {
            NativeMemory.Free(_stream);
            _stream = null;
        }

        if (_self.IsAllocated)
        {
            _self.Free();
        }

        _buffer.Dispose();
        GC.SuppressFinalize(this);
    }
}

/// <summary>
/// Input stream over a pinned state blob exposed as <c>clap_istream_t</c>. <c>read</c> returns the
/// number of bytes read, <c>0</c> at EOF and <c>-1</c> on error.
/// </summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Mirror of the CLAP clap_istream_t stream wrapper name.")]
public sealed unsafe class ClapIStream : IDisposable
{
    private readonly byte[] _data;
    private GCHandle _pinned;
    private GCHandle _self;
    private ClapAbi.IStream* _stream;
    private int _position;
    private bool _disposed;

    public ClapIStream(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        _data = data;
        _pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
        _self = GCHandle.Alloc(this);
        _stream = (ClapAbi.IStream*)NativeMemory.AllocZeroed((nuint)sizeof(ClapAbi.IStream));
        _stream->Ctx = (void*)GCHandle.ToIntPtr(_self);
        _stream->Read = &ReadCallback;
    }

    public ClapAbi.IStream* Native
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _stream;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static long ReadCallback(ClapAbi.IStream* stream, void* buffer, ulong size)
    {
        try
        {
            if (stream is null || stream->Ctx is null)
            {
                return -1;
            }

            if (GCHandle.FromIntPtr((IntPtr)stream->Ctx).Target is not ClapIStream source)
            {
                return -1;
            }

            if (size == 0)
            {
                return 0;
            }

            if (buffer is null)
            {
                return -1;
            }

            var remaining = source._data.Length - source._position;
            if (remaining <= 0)
            {
                return 0;
            }

            var count = (int)Math.Min((ulong)remaining, size);
            source._data.AsSpan(source._position, count).CopyTo(new Span<byte>(buffer, count));
            source._position += count;
            return count;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return -1;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_stream is not null)
        {
            NativeMemory.Free(_stream);
            _stream = null;
        }

        if (_self.IsAllocated)
        {
            _self.Free();
        }

        if (_pinned.IsAllocated)
        {
            _pinned.Free();
        }

        GC.SuppressFinalize(this);
    }
}
