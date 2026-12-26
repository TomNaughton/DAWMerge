using System.Text;

namespace ConflictResolutionEngine.PluginState.Clap;

/// <summary>
/// Managed view over the exported <c>clap_entry</c> symbol: <see cref="Init"/>,
/// <see cref="Deinit"/> and <see cref="GetFactory"/>. The pointer targets the plugin's read-only
/// entry struct and stays valid until the owning <see cref="ClapLibrary"/> is disposed.
/// </summary>
public sealed unsafe class ClapEntry
{
    private readonly ClapAbi.PluginEntry* _entry;

    internal ClapEntry(ClapAbi.PluginEntry* entry)
    {
        _entry = entry;
    }

    public ClapAbi.Version Version => _entry->ClapVersion;

    public bool IsCompatible => _entry->ClapVersion.Major >= ClapAbi.VersionMajor;

    /// <summary>Calls <c>init(plugin_path)</c>; returns <c>false</c> when the plugin rejects the path.</summary>
    public bool Init(string pluginPath)
    {
        ArgumentNullException.ThrowIfNull(pluginPath);
        if (_entry->Init is null)
        {
            return false;
        }

        var utf8 = ClapUtf8.ToNullTerminated(pluginPath);
        fixed (byte* path = utf8)
        {
            return _entry->Init(path) != 0;
        }
    }

    /// <summary>Calls <c>deinit()</c> when the plugin exported one.</summary>
    public void Deinit()
    {
        if (_entry->Deinit is not null)
        {
            _entry->Deinit();
        }
    }

    /// <summary>Calls <c>get_factory(factory_id)</c>; returns <c>null</c> when the factory is absent.</summary>
    public void* GetFactory(string factoryId)
    {
        ArgumentNullException.ThrowIfNull(factoryId);
        if (_entry->GetFactory is null)
        {
            return null;
        }

        var utf8 = ClapUtf8.ToNullTerminated(factoryId);
        fixed (byte* id = utf8)
        {
            return _entry->GetFactory(id);
        }
    }
}

/// <summary>UTF-8 helpers for the null-terminated strings crossing the CLAP C ABI.</summary>
internal static unsafe class ClapUtf8
{
    public static byte[] ToNullTerminated(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var bytes = Encoding.UTF8.GetBytes(value);
        var buffer = new byte[bytes.Length + 1];
        bytes.CopyTo(buffer, 0);
        return buffer;
    }

    public static string FromNullTerminated(byte* pointer)
    {
        if (pointer is null)
        {
            return string.Empty;
        }

        var length = 0;
        while (pointer[length] != 0)
        {
            length++;
        }

        return length == 0 ? string.Empty : Encoding.UTF8.GetString(pointer, length);
    }

    /// <summary>Reads a NUL-terminated string out of a fixed-size buffer, bounded by <paramref name="capacity"/>.</summary>
    public static string FromFixedBuffer(byte* pointer, int capacity)
    {
        if (pointer is null || capacity <= 0)
        {
            return string.Empty;
        }

        var length = 0;
        while (length < capacity && pointer[length] != 0)
        {
            length++;
        }

        return length == 0 ? string.Empty : Encoding.UTF8.GetString(pointer, length);
    }

    public static bool Equals(byte* pointer, string value)
    {
        if (pointer is null)
        {
            return false;
        }

        var expected = Encoding.UTF8.GetBytes(value);
        for (var index = 0; index < expected.Length; index++)
        {
            if (pointer[index] != expected[index])
            {
                return false;
            }
        }

        return pointer[expected.Length] == 0;
    }
}
