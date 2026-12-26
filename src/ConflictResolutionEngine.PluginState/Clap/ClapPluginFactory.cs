namespace ConflictResolutionEngine.PluginState.Clap;

/// <summary>Descriptor fields read from a plugin's <c>clap_plugin_descriptor_t</c>.</summary>
public sealed record ClapPluginDescriptorInfo(
    string Id,
    string Name,
    string Vendor,
    string Url,
    string ManualUrl,
    string SupportUrl,
    string Version,
    string Description,
    IReadOnlyList<string> Features);

/// <summary>
/// Managed wrapper over <c>clap_plugin_factory_t</c>: enumerates plugin descriptors and creates a
/// plugin instance for an explicit plugin id. When the id does not match and the binary exposes
/// exactly one plugin, that single plugin is used; otherwise creation fails with a message naming
/// the available ids.
/// </summary>
public sealed unsafe class ClapPluginFactory
{
    private const int MaxFeatures = 256;

    private readonly ClapAbi.PluginFactory* _factory;

    internal ClapPluginFactory(ClapAbi.PluginFactory* factory)
    {
        _factory = factory;
    }

    public int GetPluginCount()
    {
        if (_factory->GetPluginCount is null)
        {
            return 0;
        }

        var count = _factory->GetPluginCount(_factory);
        return count > int.MaxValue ? int.MaxValue : (int)count;
    }

    public IReadOnlyList<ClapPluginDescriptorInfo> GetDescriptors()
    {
        var count = GetPluginCount();
        var descriptors = new List<ClapPluginDescriptorInfo>(count);
        for (var index = 0; index < count; index++)
        {
            var descriptor = GetDescriptor(index);
            if (descriptor is not null)
            {
                descriptors.Add(descriptor);
            }
        }

        return descriptors;
    }

    public ClapPluginDescriptorInfo? GetDescriptor(int index)
    {
        if (index < 0 || _factory->GetPluginDescriptor is null)
        {
            return null;
        }

        var descriptor = _factory->GetPluginDescriptor(_factory, (uint)index);
        return descriptor is null ? null : ReadDescriptor(descriptor);
    }

    /// <summary>Creates a plugin instance and returns the raw <c>clap_plugin_t</c> pointer.</summary>
    public ClapAbi.Plugin* Create(ClapHost host, string? pluginId)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (_factory->CreatePlugin is null)
        {
            throw new ClapProbeException(
                ClapProbeProtocol.Unsupported,
                "The plugin factory has no create_plugin function.");
        }

        var count = GetPluginCount();
        if (count <= 0)
        {
            throw new ClapProbeException(ClapProbeProtocol.Unsupported, "The plugin factory exposes no plugins.");
        }

        ClapPluginDescriptorInfo? chosen = null;
        var descriptors = new List<ClapPluginDescriptorInfo>(count);
        for (var index = 0; index < count; index++)
        {
            var descriptor = GetDescriptor(index);
            if (descriptor is null)
            {
                continue;
            }

            descriptors.Add(descriptor);
            if (!string.IsNullOrEmpty(pluginId) && string.Equals(descriptor.Id, pluginId, StringComparison.Ordinal))
            {
                chosen = descriptor;
                break;
            }
        }

        if (chosen is null)
        {
            if (descriptors.Count == 1)
            {
                chosen = descriptors[0];
            }
            else
            {
                var available = string.Join(", ", descriptors.ConvertAll(static descriptor => descriptor.Id));
                throw new ClapProbeException(
                    ClapProbeProtocol.Unsupported,
                    string.IsNullOrEmpty(pluginId)
                        ? $"A plugin id is required; available: {available}."
                        : $"Plugin id '{pluginId}' was not found; available: {available}.");
            }
        }

        var utf8 = ClapUtf8.ToNullTerminated(chosen.Id);
        fixed (byte* id = utf8)
        {
            var plugin = _factory->CreatePlugin(_factory, host.Native, id);
            if (plugin is null)
            {
                throw new ClapProbeException(
                    ClapProbeProtocol.Unsupported,
                    $"create_plugin returned null for '{chosen.Id}'.");
            }

            return plugin;
        }
    }

    private static ClapPluginDescriptorInfo ReadDescriptor(ClapAbi.PluginDescriptor* descriptor)
    {
        return new ClapPluginDescriptorInfo(
            ClapUtf8.FromNullTerminated(descriptor->Id),
            ClapUtf8.FromNullTerminated(descriptor->Name),
            ClapUtf8.FromNullTerminated(descriptor->Vendor),
            ClapUtf8.FromNullTerminated(descriptor->Url),
            ClapUtf8.FromNullTerminated(descriptor->ManualUrl),
            ClapUtf8.FromNullTerminated(descriptor->SupportUrl),
            ClapUtf8.FromNullTerminated(descriptor->Version),
            ClapUtf8.FromNullTerminated(descriptor->Description),
            ReadFeatures(descriptor->Features));
    }

    private static List<string> ReadFeatures(byte** features)
    {
        if (features is null)
        {
            return [];
        }

        var result = new List<string>();
        for (var index = 0; index < MaxFeatures; index++)
        {
            var feature = features[index];
            if (feature is null)
            {
                break;
            }

            result.Add(ClapUtf8.FromNullTerminated(feature));
        }

        return result;
    }
}
