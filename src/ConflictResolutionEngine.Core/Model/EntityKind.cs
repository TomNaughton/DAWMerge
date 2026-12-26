namespace ConflictResolutionEngine.Core.Model;

/// <summary>
/// Format-independent entity kinds present in a lifted project graph.
/// </summary>
public enum EntityKind
{
    Session,
    Track,
    Device,
    DeviceParameter,
    Clip,
    MidiNote,
    AutomationEnvelope,
    AutomationEvent,
    Scene,
    Locator,
    MediaRef,
}
