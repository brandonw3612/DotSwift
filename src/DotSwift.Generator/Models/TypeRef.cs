namespace DotSwift.Generator.Models;

/// <summary>
/// Immutable semantic descriptor of a resolved .NET type and its corresponding Swift representation.
/// </summary>
internal sealed record TypeRef
{
    /// <summary>Gets the DotSwift category of this type.</summary>
    public SwiftTypeKind Kind { get; }

    /// <summary>Gets the fully qualified C# type name (including <c>global::</c> where applicable).</summary>
    public string CSharpFullName { get; }

    /// <summary>Gets the exported Swift type name for named types (enums, DTOs, unions, and stateful objects).</summary>
    public string SwiftName { get; }

    /// <summary>Gets a value indicating whether the underlying .NET type is a value type.</summary>
    public bool IsValueType { get; }

    /// <summary>Gets a value indicating whether an <see cref="SwiftTypeKind.Object"/> reference represents a Swift <c>protocol</c>.</summary>
    public bool IsInterfaceObject { get; }

    /// <summary>Gets the primitive underlying integral kind when <see cref="Kind"/> is <see cref="SwiftTypeKind.Enum"/>.</summary>
    public SwiftTypeKind UnderlyingKind { get; }

    /// <summary>Gets the concrete C# container kind when <see cref="Kind"/> is <see cref="SwiftTypeKind.List"/> or <see cref="SwiftTypeKind.Data"/>.</summary>
    public CSharpListKind ListKind { get; }

    /// <summary>Gets the inner element type for <see cref="SwiftTypeKind.Optional"/>, <see cref="SwiftTypeKind.List"/>, and <see cref="SwiftTypeKind.Set"/>.</summary>
    public TypeRef? ElementType { get; }

    /// <summary>Gets the key type when <see cref="Kind"/> is <see cref="SwiftTypeKind.Dictionary"/>.</summary>
    public TypeRef? KeyType { get; }

    /// <summary>Gets the value type when <see cref="Kind"/> is <see cref="SwiftTypeKind.Dictionary"/>.</summary>
    public TypeRef? ValueType { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="TypeRef"/> class.
    /// </summary>
    /// <param name="kind">The DotSwift type category.</param>
    /// <param name="cSharpFullName">The fully qualified C# type name.</param>
    /// <param name="swiftName">The exported Swift type name, if applicable.</param>
    /// <param name="isValueType">Whether the .NET type is a value type.</param>
    /// <param name="isInterfaceObject">Whether an exported object type is a C# interface / Swift protocol.</param>
    /// <param name="underlyingKind">The underlying primitive kind for enums.</param>
    /// <param name="listKind">The C# collection or buffer representation kind.</param>
    /// <param name="elementType">The element type for optionals, lists, and sets.</param>
    /// <param name="keyType">The key type for dictionaries.</param>
    /// <param name="valueType">The value type for dictionaries.</param>
    public TypeRef(
        SwiftTypeKind kind,
        string cSharpFullName,
        string swiftName = "",
        bool isValueType = false,
        bool isInterfaceObject = false,
        SwiftTypeKind underlyingKind = SwiftTypeKind.Int32,
        CSharpListKind listKind = CSharpListKind.None,
        TypeRef? elementType = null,
        TypeRef? keyType = null,
        TypeRef? valueType = null)
    {
        Kind = kind;
        CSharpFullName = cSharpFullName;
        SwiftName = swiftName;
        IsValueType = isValueType;
        IsInterfaceObject = isInterfaceObject;
        UnderlyingKind = underlyingKind;
        ListKind = listKind;
        ElementType = elementType;
        KeyType = keyType;
        ValueType = valueType;
    }

    /// <summary>
    /// Gets a value indicating whether this type crosses the C ABI serialized in a binary <c>DotSwiftBuffer</c>
    /// rather than as a direct scalar C parameter or return value.
    /// </summary>
    public bool UsesBinaryWire => Kind is SwiftTypeKind.Dto
        or SwiftTypeKind.Union
        or SwiftTypeKind.Optional
        or SwiftTypeKind.List
        or SwiftTypeKind.Set
        or SwiftTypeKind.Dictionary
        or SwiftTypeKind.Guid
        or SwiftTypeKind.DateTime
        or SwiftTypeKind.DateTimeOffset
        or SwiftTypeKind.TimeSpan
        or SwiftTypeKind.Decimal
        or SwiftTypeKind.Uri
        or SwiftTypeKind.Data;
}
