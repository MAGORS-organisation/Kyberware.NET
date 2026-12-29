using System.ComponentModel;
using System.Text;

namespace Kyberware.Domain.WellKnown;

/// <summary>
/// A generated well-known document, ready to be written to the response.
/// </summary>
/// <remarks>
/// The largest one that the control plane permits has about 2 MB. So the document has only one copy of its content, and
/// <see cref="ImmutableObjectAttribute"/> lets <c>HybridCache</c> give the same object to each request.
/// </remarks>
[ImmutableObject(true)]
public sealed class WellKnownDocument
{
    /// <summary>The only content type these documents may be served with.</summary>
    public const string JsonContentType = "application/json";

    /// <summary>Creates a document from the bytes of its content.</summary>
    /// <param name="utf8">The value of <see cref="Utf8"/>.</param>
    /// <param name="eTag">The value of <see cref="ETag"/>.</param>
    /// <param name="contentType">The value of <see cref="ContentType"/>.</param>
    public WellKnownDocument(ReadOnlyMemory<byte> utf8, string eTag, string contentType)
    {
        Utf8 = utf8;
        ETag = eTag;
        ContentType = contentType;
    }

    /// <summary>Reads a document from the shared cache.</summary>
    /// <param name="json">The value of <see cref="Json"/>.</param>
    /// <param name="eTag">The value of <see cref="ETag"/>.</param>
    /// <param name="contentType">The value of <see cref="ContentType"/>.</param>
    [JsonConstructor]
    public WellKnownDocument(string json, string eTag, string contentType)
        : this(Encoding.UTF8.GetBytes(json), eTag, contentType)
    {
    }

    /// <summary>The serialized document. It is served verbatim: no reformatting, no BOM.</summary>
    [JsonIgnore]
    public ReadOnlyMemory<byte> Utf8 { get; }

    /// <summary>The content as a text, for the entry in the shared cache. Each call makes a new text.</summary>
    public string Json => Encoding.UTF8.GetString(Utf8.Span);

    /// <summary>
    /// Strong validator over the content, already quoted so it can be assigned to the
    /// <c>ETag</c> header as-is. It is a content hash, so two nodes generating the same document from the
    /// same configuration agree on it without coordination.
    /// </summary>
    public string ETag { get; }

    /// <summary>
    /// Always <see cref="JsonContentType"/>. Apple and Google both require it, and neither tolerates a
    /// redirect on the way to the file.
    /// </summary>
    public string ContentType { get; }
}
