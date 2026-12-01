namespace DotSwift.Generator.Models;

/// <summary>
/// Semantic model of a property declared on a union's base type and present with an identical type across all variants,
/// emitted as a forwarding computed property on the generated Swift enum.
/// </summary>
internal sealed record ExportedUnionSharedProperty
{
    /// <summary>Gets the Swift property name.</summary>
    public string SwiftName { get; }

    /// <summary>Gets the resolved type descriptor of the shared property.</summary>
    public TypeRef Type { get; }

    /// <summary>Gets the optional plain-text summary extracted from XML documentation.</summary>
    public string? DocComment { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedUnionSharedProperty"/> record.
    /// </summary>
    /// <param name="swiftName">The Swift <c>lowerCamelCase</c> property name.</param>
    /// <param name="type">The resolved type descriptor shared across every variant.</param>
    /// <param name="docComment">Optional XML doc summary.</param>
    public ExportedUnionSharedProperty(
        string swiftName,
        TypeRef type,
        string? docComment = null)
    {
        SwiftName = swiftName;
        Type = type;
        DocComment = docComment;
    }
}
