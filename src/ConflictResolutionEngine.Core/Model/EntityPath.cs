using System.Text;

namespace ConflictResolutionEngine.Core.Model;

/// <summary>
/// Immutable linked path from the session root to an entity.
/// </summary>
public sealed record EntityPath
{
    public EntityPath(EntityPath? Parent, EntityId Id)
    {
        this.Parent = Parent;
        this.Id = Id;
    }

    public EntityPath? Parent { get; }

    public EntityId Id { get; }

    public int Depth => Parent is null ? 1 : Parent.Depth + 1;

    /// <summary>Root-to-leaf entity identifiers.</summary>
    public IReadOnlyList<EntityId> Segments
    {
        get
        {
            var segments = new EntityId[Depth];
            var current = this;
            for (var index = Depth - 1; index >= 0; index--)
            {
                segments[index] = current.Id;
                current = current.Parent ?? current;
            }

            return segments;
        }
    }

    /// <summary>Stable key: every segment's <see cref="EntityId.ToString"/> joined with <c>/</c>.</summary>
    public string KeyString()
    {
        var builder = new StringBuilder();
        foreach (var segment in Segments)
        {
            if (builder.Length > 0)
            {
                builder.Append('/');
            }

            builder.Append(segment.ToString());
        }

        return builder.ToString();
    }
}
