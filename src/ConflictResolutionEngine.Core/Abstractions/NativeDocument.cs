using System.Diagnostics.CodeAnalysis;

namespace ConflictResolutionEngine.Core.Abstractions;

/// <summary>A named text stream inside a native document (for example <c>als:xml</c> or <c>zip:project.xml</c>).</summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Plan-defined DTO name for an in-document text stream; it is not a System.IO.Stream.")]
public sealed record NativeTextStream(string Id, string Text);

/// <summary>
/// Format-owned native document. The native project (step 2) supplies concrete lossless implementations;
/// Core only contracts them. <see cref="Apply"/> returns a new document; <see cref="Encode"/> writes bytes.
/// </summary>
public abstract class NativeDocument
{
    public abstract string FormatId { get; }

    public abstract string ContainerKind { get; }

    public abstract IReadOnlyList<NativeTextStream> Streams { get; }

    public abstract NativeDocument Apply(IReadOnlyList<TextSplice> splices);

    public abstract byte[] Encode();
}
