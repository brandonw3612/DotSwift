namespace DotSwift.Generator.Models;

/// <summary>
/// Semantic model of a single concrete variant case within an <see cref="ExportedUnion"/>.
/// </summary>
internal sealed record ExportedUnionVariant
{
    /// <summary>Gets the integer wire tag identifying this variant during binary serialization.</summary>
    public int Tag { get; }

    /// <summary>Gets the fully qualified C# name of the concrete variant type.</summary>
    public string CSharpFullName { get; }

    /// <summary>Gets the Swift enum case name.</summary>
    public string SwiftCaseName { get; }

    /// <summary>Gets the DTO payload type, or <see langword="null"/> when the variant has no serialized fields.</summary>
    public TypeRef? PayloadType { get; }

    /// <summary>Gets a value indicating whether the variant can be constructed in C# during deserialization.</summary>
    public bool CanConstruct { get; }

    /// <summary>Gets the inheritance depth of the variant type for most-derived-first runtime matching.</summary>
    public int ClassDepth { get; }

    /// <summary>Gets the optional plain-text summary extracted from XML documentation.</summary>
    public string? DocComment { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedUnionVariant"/> record.
    /// </summary>
    /// <param name="tag">The zero-based wire discriminator tag written before the variant payload.</param>
    /// <param name="cSharpFullName">The fully qualified C# type name of the concrete variant.</param>
    /// <param name="swiftCaseName">The Swift <c>lowerCamelCase</c> enum case identifier.</param>
    /// <param name="payloadType">The resolved DTO payload type, or <see langword="null"/> for a payload-less marker variant.</param>
    /// <param name="canConstruct">Whether the variant can be constructed during Swift-to-.NET deserialization.</param>
    /// <param name="classDepth">Inheritance depth used to check more-derived variants first during runtime type dispatch.</param>
    /// <param name="docComment">Optional XML doc summary.</param>
    public ExportedUnionVariant(
        int tag,
        string cSharpFullName,
        string swiftCaseName,
        TypeRef? payloadType,
        bool canConstruct,
        int classDepth,
        string? docComment = null)
    {
        Tag = tag;
        CSharpFullName = cSharpFullName;
        SwiftCaseName = swiftCaseName;
        PayloadType = payloadType;
        CanConstruct = canConstruct;
        ClassDepth = classDepth;
        DocComment = docComment;
    }
}
