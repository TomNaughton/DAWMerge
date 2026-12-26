namespace ConflictResolutionEngine.PluginState.Vst3;

/// <summary>
/// The four chunk ids documented by the VST3 <c>.vstpreset</c> container (<c>vstpresetfile.h</c>).
/// Ids are identifiers only: chunk contents are never interpreted.
/// </summary>
public static class Vst3ChunkIds
{
    public const string Comp = "Comp";
    public const string Cont = "Cont";
    public const string Prog = "Prog";
    public const string Info = "Info";

    /// <summary>The documented chunk ids in header order.</summary>
    public static IReadOnlyList<string> Known { get; } = [Comp, Cont, Prog, Info];

    /// <summary>True when <paramref name="id"/> is one of the four documented chunk ids.</summary>
    public static bool IsKnown(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return id is Comp or Cont or Prog or Info;
    }
}
