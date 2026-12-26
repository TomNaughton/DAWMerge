using ConflictResolutionEngine.Engine;

namespace ConflictResolutionEngine.Vcs.Git;

/// <summary>Result of one textconv run: the projection plus whether the input was understood.</summary>
public sealed record GitTextConvResult(bool Supported, string FormatId, string Text, string FileName)
{
    public string Diagnostic => "unsupported format (" + FileName + ")";
}

/// <summary>
/// Git textconv: reads a project file, decodes and lifts it, and projects the graph into
/// <c>SemanticTextProjection</c>. Unsupported or corrupt input is reported as unsupported (never an
/// exception) so <c>git diff</c> keeps working.
/// </summary>
public static class GitTextConvCommand
{
    public static GitTextConvResult Run(string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(path);
        var fileName = Path.GetFileName(path);
        byte[] bytes;
        try
        {
            bytes = File.ReadAllBytes(path);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            return new GitTextConvResult(false, string.Empty, string.Empty, fileName);
        }

        return Run(bytes, fileName, cancellationToken);
    }

    public static GitTextConvResult Run(byte[] bytes, string fileName, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ArgumentNullException.ThrowIfNull(fileName);
        var projection = SemanticProjectionService.TryProject(bytes, fileName, cancellationToken);
        return new GitTextConvResult(projection.Supported, projection.FormatId, projection.Text, fileName);
    }
}