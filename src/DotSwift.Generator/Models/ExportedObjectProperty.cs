namespace DotSwift.Generator.Models;

/// <summary>
/// Semantic model of a public instance property on an <see cref="ExportedObject"/>.
/// </summary>
internal sealed record ExportedObjectProperty
{
    /// <summary>Gets the original C# property name.</summary>
    public string CSharpName { get; }

    /// <summary>Gets the Swift-idiomatic <c>lowerCamelCase</c> property name.</summary>
    public string SwiftName { get; }

    /// <summary>Gets the resolved type descriptor of the property.</summary>
    public TypeRef Type { get; }

    /// <summary>Gets the C ABI entry point for reading the property, or <see cref="string.Empty"/> when <see cref="OmitGetter"/> is <see langword="true"/>.</summary>
    public string GetterEntryPoint { get; }

    /// <summary>Gets the C ABI entry point for writing the property, or <see langword="null"/> if the property is read-only.</summary>
    public string? SetterEntryPoint { get; }

    /// <summary>
    /// Gets a value indicating whether the getter is omitted because an exported ancestor class or single protocol
    /// already provides it while this subtype adds a setter.
    /// </summary>
    public bool OmitGetter { get; }

    /// <summary>Gets the optional plain-text summary extracted from XML documentation.</summary>
    public string? DocComment { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedObjectProperty"/> class.
    /// </summary>
    /// <param name="cSharpName">The original C# property name.</param>
    /// <param name="swiftName">The exported Swift property name.</param>
    /// <param name="type">The resolved property type.</param>
    /// <param name="getterEntryPoint">C ABI entry point for the getter, or empty when omitted.</param>
    /// <param name="setterEntryPoint">C ABI entry point for the setter, or <see langword="null"/> for read-only properties.</param>
    /// <param name="docComment">Optional XML doc summary.</param>
    /// <param name="omitGetter">Whether to omit emitting the getter on this subtype.</param>
    public ExportedObjectProperty(
        string cSharpName,
        string swiftName,
        TypeRef type,
        string getterEntryPoint,
        string? setterEntryPoint,
        string? docComment = null,
        bool omitGetter = false)
    {
        CSharpName = cSharpName;
        SwiftName = swiftName;
        Type = type;
        GetterEntryPoint = getterEntryPoint;
        SetterEntryPoint = setterEntryPoint;
        DocComment = docComment;
        OmitGetter = omitGetter;
    }
}
