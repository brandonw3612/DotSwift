namespace DotSwift.Generator.Models;

/// <summary>
/// Semantic model of a public static property exported on a static namespace (<c>[SwiftStatic]</c> / <c>[SwiftExport]</c>)
/// or on a stateful <see cref="ExportedObject"/> class.
/// </summary>
internal sealed record ExportedStaticProperty
{
    /// <summary>Gets the fully qualified C# type name declaring this static property.</summary>
    public string ContainingTypeFullName { get; }

    /// <summary>Gets the Swift namespace enum or object class name owning this static property.</summary>
    public string ContainingTypeSwiftName { get; }

    /// <summary>Gets the original C# property name.</summary>
    public string CSharpName { get; }

    /// <summary>Gets the Swift-idiomatic <c>lowerCamelCase</c> (or explicitly overridden) property name.</summary>
    public string SwiftName { get; }

    /// <summary>Gets the resolved type descriptor of the property.</summary>
    public TypeRef Type { get; }

    /// <summary>Gets the C ABI entry point for reading the property, or <see langword="null"/> if the property is write-only.</summary>
    public string? GetterEntryPoint { get; }

    /// <summary>Gets the C ABI entry point for writing the property, or <see langword="null"/> if the property is read-only.</summary>
    public string? SetterEntryPoint { get; }

    /// <summary>Gets a value indicating whether to emit non-throwing Swift accessors (trapping on unexpected .NET exceptions).</summary>
    public bool NoThrow { get; }

    /// <summary>Gets the optional plain-text summary extracted from XML documentation.</summary>
    public string? DocComment { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedStaticProperty"/> record.
    /// </summary>
    /// <param name="containingTypeFullName">The fully qualified C# declaring type name.</param>
    /// <param name="containingTypeSwiftName">The Swift owning namespace or class name.</param>
    /// <param name="cSharpName">The original C# property name.</param>
    /// <param name="swiftName">The exported Swift property name.</param>
    /// <param name="type">The resolved property type.</param>
    /// <param name="getterEntryPoint">C ABI entry point for the getter, or <see langword="null"/> if write-only.</param>
    /// <param name="setterEntryPoint">C ABI entry point for the setter, or <see langword="null"/> if read-only.</param>
    /// <param name="noThrow">Whether to generate non-throwing Swift accessors when eligible.</param>
    /// <param name="docComment">Optional XML doc summary.</param>
    public ExportedStaticProperty(
        string containingTypeFullName,
        string containingTypeSwiftName,
        string cSharpName,
        string swiftName,
        TypeRef type,
        string? getterEntryPoint,
        string? setterEntryPoint,
        bool noThrow = false,
        string? docComment = null)
    {
        ContainingTypeFullName = containingTypeFullName;
        ContainingTypeSwiftName = containingTypeSwiftName;
        CSharpName = cSharpName;
        SwiftName = swiftName;
        Type = type;
        GetterEntryPoint = getterEntryPoint;
        SetterEntryPoint = setterEntryPoint;
        NoThrow = noThrow;
        DocComment = docComment;
    }
}
