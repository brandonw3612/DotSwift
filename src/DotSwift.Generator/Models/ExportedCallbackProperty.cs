namespace DotSwift.Generator.Models;

/// <summary>
/// Semantic model of a property declared on a <c>[SwiftProtocol]</c> reverse interface.
/// </summary>
internal sealed record ExportedCallbackProperty
{
    /// <summary>Gets the original C# property name.</summary>
    public string CSharpName { get; }

    /// <summary>Gets the lowerCamelCase Swift property name.</summary>
    public string SwiftName { get; }

    /// <summary>Gets the fully qualified C# interface declaring this property.</summary>
    public string DeclaringInterfaceFullName { get; }

    /// <summary>Gets the resolved DotSwift type descriptor.</summary>
    public TypeRef Type { get; }

    /// <summary>Gets the exact C# property type syntax (including nullable annotations) for explicit interface implementation.</summary>
    public string ExactCSharpType { get; }

    /// <summary>Gets the sync dispatch method ID for reading the property, or <see langword="null"/> if write-only.</summary>
    public int? GetterMethodId { get; }

    /// <summary>Gets the sync dispatch method ID for writing the property, or <see langword="null"/> if read-only.</summary>
    public int? SetterMethodId { get; }

    /// <summary>Gets a value indicating whether this property is already declared on an exported refined ancestor protocol.</summary>
    public bool IsInherited { get; }

    /// <summary>Gets the optional plain-text XML documentation summary.</summary>
    public string? DocComment { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedCallbackProperty"/> record.
    /// </summary>
    /// <param name="cSharpName">The original C# property name.</param>
    /// <param name="swiftName">The Swift <c>lowerCamelCase</c> property name.</param>
    /// <param name="declaringInterfaceFullName">The fully qualified C# interface declaring this property.</param>
    /// <param name="type">The resolved DotSwift type descriptor.</param>
    /// <param name="exactCSharpType">The exact C# property type syntax for explicit interface implementation.</param>
    /// <param name="getterMethodId">The sync dispatch ID for the getter, or <see langword="null"/> if write-only.</param>
    /// <param name="setterMethodId">The sync dispatch ID for the setter, or <see langword="null"/> if read-only.</param>
    /// <param name="isInherited">Whether the property is already declared on an exported ancestor protocol.</param>
    /// <param name="docComment">Optional XML doc summary.</param>
    public ExportedCallbackProperty(
        string cSharpName,
        string swiftName,
        string declaringInterfaceFullName,
        TypeRef type,
        string exactCSharpType,
        int? getterMethodId,
        int? setterMethodId,
        bool isInherited,
        string? docComment = null)
    {
        CSharpName = cSharpName;
        SwiftName = swiftName;
        DeclaringInterfaceFullName = declaringInterfaceFullName;
        Type = type;
        ExactCSharpType = exactCSharpType;
        GetterMethodId = getterMethodId;
        SetterMethodId = setterMethodId;
        IsInherited = isInherited;
        DocComment = docComment;
    }
}
