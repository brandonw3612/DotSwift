namespace DotSwift.Generator.Models;

/// <summary>
/// Semantic model of a closed polymorphic DTO union mapped to a Swift associated-value <c>enum</c>.
/// </summary>
internal sealed record ExportedUnion
{
    /// <summary>Gets the fully qualified C# name of the union base type.</summary>
    public string CSharpFullName { get; }

    /// <summary>Gets the exported Swift enum name.</summary>
    public string SwiftName { get; }

    /// <summary>Gets the sanitized C# identifier suffix used for generated <c>Write_*</c> and <c>Read_*</c> codec methods.</summary>
    public string CodecId { get; }

    /// <summary>Gets a value indicating whether all variants can be reconstructed during Swift-to-.NET deserialization.</summary>
    public bool CanConstruct { get; }

    /// <summary>Gets the computed data-flow direction(s) across the C ABI boundary.</summary>
    public DataFlowDirection Direction { get; }

    /// <summary>Gets a value indicating whether this union is serialized from .NET to Swift.</summary>
    public bool FlowsToSwift => (Direction & DataFlowDirection.ToSwift) != 0;

    /// <summary>Gets a value indicating whether this union is deserialized from Swift to .NET.</summary>
    public bool FlowsFromSwift => (Direction & DataFlowDirection.FromSwift) != 0;

    /// <summary>Gets the concrete variants belonging to this union.</summary>
    public EquatableArray<ExportedUnionVariant> Variants { get; }

    /// <summary>Gets the base-type properties shared across all variants and forwarded onto the Swift enum.</summary>
    public EquatableArray<ExportedUnionSharedProperty> SharedProperties { get; }

    /// <summary>Gets the optional plain-text summary extracted from XML documentation.</summary>
    public string? DocComment { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedUnion"/> record.
    /// </summary>
    /// <param name="cSharpFullName">The fully qualified C# name of the union base class or interface.</param>
    /// <param name="swiftName">The exported Swift enum name.</param>
    /// <param name="codecId">The sanitized C# identifier suffix used in generated wire codec methods.</param>
    /// <param name="canConstruct">Whether every variant in this union can be reconstructed during deserialization.</param>
    /// <param name="variants">The ordered concrete variant descriptors belonging to this union.</param>
    /// <param name="sharedProperties">Properties common to the base type and all variants that are forwarded onto the Swift enum.</param>
    /// <param name="docComment">Optional XML doc summary.</param>
    /// <param name="direction">The ABI data-flow direction(s).</param>
    public ExportedUnion(
        string cSharpFullName,
        string swiftName,
        string codecId,
        bool canConstruct,
        EquatableArray<ExportedUnionVariant> variants,
        EquatableArray<ExportedUnionSharedProperty> sharedProperties,
        string? docComment = null,
        DataFlowDirection direction = DataFlowDirection.Both)
    {
        CSharpFullName = cSharpFullName;
        SwiftName = swiftName;
        CodecId = codecId;
        CanConstruct = canConstruct;
        Variants = variants;
        SharedProperties = sharedProperties;
        DocComment = docComment;
        Direction = direction;
    }

    /// <summary>
    /// Creates a copy of this union descriptor with an updated <see cref="Direction"/>.
    /// </summary>
    /// <param name="direction">The computed data-flow direction flags.</param>
    /// <returns>A new <see cref="ExportedUnion"/> instance with <paramref name="direction"/> applied.</returns>
    public ExportedUnion WithDirection(DataFlowDirection direction) => new(
        CSharpFullName,
        SwiftName,
        CodecId,
        CanConstruct,
        Variants,
        SharedProperties,
        DocComment,
        direction);
}
