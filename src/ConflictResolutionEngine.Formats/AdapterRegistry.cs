using ConflictResolutionEngine.Core.Abstractions;
using ConflictResolutionEngine.Formats.Ableton;
using ConflictResolutionEngine.Formats.DawProject;
using ConflictResolutionEngine.Formats.Reaper;

namespace ConflictResolutionEngine.Formats;

/// <summary>
/// Ordered registry of format adapters. <see cref="CreateDefault"/> registers the Ableton ALS,
/// REAPER RPP and DAWproject adapters and resolves a codec by sniffing the input bytes.
/// </summary>
public sealed class AdapterRegistry
{
    private readonly IReadOnlyList<IProjectAdapter> _adapters;

    public AdapterRegistry(IEnumerable<IProjectAdapter> adapters)
    {
        ArgumentNullException.ThrowIfNull(adapters);
        _adapters = adapters.ToArray();
    }

    public IReadOnlyList<IProjectAdapter> Adapters => _adapters;

    public static AdapterRegistry CreateDefault()
    {
        return new AdapterRegistry([new AbletonAlsAdapter(), new ReaperRppAdapter(), new DawProjectAdapter()]);
    }

    public IProjectAdapter? ResolveByFormatId(string formatId)
    {
        ArgumentNullException.ThrowIfNull(formatId);
        foreach (var adapter in _adapters)
        {
            if (string.Equals(adapter.FormatId, formatId, StringComparison.Ordinal))
            {
                return adapter;
            }
        }

        return null;
    }

    public IProjectAdapter? Resolve(ReadOnlySpan<byte> bytes, string? fileName)
    {
        foreach (var adapter in _adapters)
        {
            if (adapter.Codec.CanHandle(bytes, fileName))
            {
                return adapter;
            }
        }

        return null;
    }

    public IProjectAdapter? Resolve(byte[] bytes, string? fileName)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        return Resolve(bytes.AsSpan(), fileName);
    }
}
