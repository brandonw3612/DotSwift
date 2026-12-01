namespace DotSwift.Generator.Models;

/// <summary>
/// Semantic model of a serialized property or field on an <see cref="ExportedDto"/>.
/// </summary>
internal sealed record ExportedDtoMember
{
    /// <summary>Gets the original C# property or field name.</summary>
    public string CSharpName { get; }

    /// <summary>Gets the Swift-idiomatic <c>lowerCamelCase</c> property name.</summary>
    public string SwiftName { get; }

    /// <summary>Gets the resolved type descriptor of this member.</summary>
    public TypeRef Type { get; }

    /// <summary>Gets a value indicating whether this member can be assigned directly in a C# object initializer.</summary>
    public bool CanSetDirectly { get; }

    /// <summary>Gets the optional plain-text summary extracted from XML documentation.</summary>
    public string? DocComment { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedDtoMember"/> class.
    /// </summary>
    /// <param name="cSharpName">The original C# member name.</param>
    /// <param name="swiftName">The generated Swift property name.</param>
    /// <param name="type">The resolved member type.</param>
    /// <param name="canSetDirectly">Whether the member has a public setter or is a mutable public field.</param>
    /// <param name="docComment">Optional XML doc summary.</param>
    public ExportedDtoMember(string cSharpName, string swiftName, TypeRef type, bool canSetDirectly, string? docComment = null)
    {
        CSharpName = cSharpName;
        SwiftName = swiftName;
        Type = type;
        CanSetDirectly = canSetDirectly;
        DocComment = docComment;
    }
}
