namespace DotSwift.Generator.Models;

/// <summary>
/// Semantic model of a user-defined .NET DTO (class, struct, or record) serialized across the binary wire protocol.
/// </summary>
internal sealed record ExportedDto
{
    /// <summary>Gets the fully qualified C# type name of the DTO.</summary>
    public string CSharpFullName { get; }

    /// <summary>Gets the exported Swift struct name (with closed generic arguments flattened if applicable).</summary>
    public string SwiftName { get; }

    /// <summary>Gets the sanitized C# identifier suffix used for generated <c>Write_*</c> and <c>Read_*</c> codec methods.</summary>
    public string CodecId { get; }

    /// <summary>Gets a value indicating whether the underlying .NET DTO is a value type (<c>struct</c>).</summary>
    public bool IsValueType { get; }

    /// <summary>Gets a value indicating whether the DTO can be reconstructed in C# during Swift-to-.NET deserialization.</summary>
    public bool CanConstruct { get; }

    /// <summary>Gets the computed data-flow direction(s) across the C ABI boundary.</summary>
    public DataFlowDirection Direction { get; }

    /// <summary>Gets a value indicating whether this DTO is serialized from .NET to Swift.</summary>
    public bool FlowsToSwift => (Direction & DataFlowDirection.ToSwift) != 0;

    /// <summary>Gets a value indicating whether this DTO is deserialized from Swift to .NET.</summary>
    public bool FlowsFromSwift => (Direction & DataFlowDirection.FromSwift) != 0;

    /// <summary>Gets the optional plain-text summary extracted from XML documentation.</summary>
    public string? DocComment { get; }

    /// <summary>Gets the ordered public properties and fields serialized for this DTO.</summary>
    public EquatableArray<ExportedDtoMember> Members { get; }

    /// <summary>
    /// Gets the member indices passed to the chosen constructor in parameter order.
    /// Empty when deserialization uses the parameterless constructor combined with an object initializer.
    /// </summary>
    public EquatableArray<int> ConstructorMemberIndices { get; }

    /// <summary>
    /// Gets the ordered member indices assigned in the C# object initializer block after invoking the constructor.
    /// Includes unmatched settable members as well as any <c>required</c> members when the chosen constructor
    /// is not decorated with <c>[SetsRequiredMembers]</c>.
    /// </summary>
    public EquatableArray<int> InitializerMemberIndices { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedDto"/> record.
    /// </summary>
    /// <param name="cSharpFullName">The fully qualified C# DTO type name.</param>
    /// <param name="swiftName">The exported Swift struct name.</param>
    /// <param name="codecId">The unique identifier suffix used in generated wire codec method names.</param>
    /// <param name="isValueType">Whether the DTO is a C# value type.</param>
    /// <param name="canConstruct">Whether a valid construction strategy exists for deserialization.</param>
    /// <param name="members">The ordered DTO members.</param>
    /// <param name="constructorMemberIndices">Indices into <paramref name="members"/> passed to the selected constructor.</param>
    /// <param name="initializerMemberIndices">Indices into <paramref name="members"/> assigned in the object initializer.</param>
    /// <param name="docComment">Optional XML doc summary.</param>
    /// <param name="direction">The ABI data-flow direction(s).</param>
    public ExportedDto(
        string cSharpFullName,
        string swiftName,
        string codecId,
        bool isValueType,
        bool canConstruct,
        EquatableArray<ExportedDtoMember> members,
        EquatableArray<int> constructorMemberIndices,
        EquatableArray<int> initializerMemberIndices,
        string? docComment = null,
        DataFlowDirection direction = DataFlowDirection.Both)
    {
        CSharpFullName = cSharpFullName;
        SwiftName = swiftName;
        CodecId = codecId;
        IsValueType = isValueType;
        CanConstruct = canConstruct;
        Members = members;
        ConstructorMemberIndices = constructorMemberIndices;
        InitializerMemberIndices = initializerMemberIndices;
        DocComment = docComment;
        Direction = direction;
    }

    /// <summary>
    /// Creates a copy of this DTO descriptor with an updated <see cref="Direction"/>.
    /// </summary>
    /// <param name="direction">The computed data-flow direction flags.</param>
    /// <returns>A new <see cref="ExportedDto"/> instance with <paramref name="direction"/> applied.</returns>
    public ExportedDto WithDirection(DataFlowDirection direction)
        => new(CSharpFullName, SwiftName, CodecId, IsValueType, CanConstruct, Members, ConstructorMemberIndices, InitializerMemberIndices, DocComment, direction);
}
