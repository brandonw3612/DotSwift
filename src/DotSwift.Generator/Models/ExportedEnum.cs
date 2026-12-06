namespace DotSwift.Generator.Models;

/// <summary>
/// Semantic model of an exported .NET enum type and its raw-value members.
/// </summary>
internal sealed record ExportedEnum
{
    /// <summary>Gets the fully qualified C# type name of the enum.</summary>
    public string CSharpFullName { get; }

    /// <summary>Gets the exported Swift enum name.</summary>
    public string SwiftName { get; }

    /// <summary>Gets the primitive integral type backing the enum's raw values.</summary>
    public SwiftTypeKind UnderlyingKind { get; }

    /// <summary>Gets a value indicating whether the .NET enum is decorated with <see cref="System.FlagsAttribute"/>.</summary>
    public bool IsFlags { get; }

    /// <summary>Gets the computed data-flow direction(s) across the C ABI boundary.</summary>
    public DataFlowDirection Direction { get; }

    /// <summary>Gets a value indicating whether this enum is serialized from .NET to Swift.</summary>
    public bool FlowsToSwift => (Direction & DataFlowDirection.ToSwift) != 0;

    /// <summary>Gets a value indicating whether this enum is deserialized from Swift to .NET.</summary>
    public bool FlowsFromSwift => (Direction & DataFlowDirection.FromSwift) != 0;

    /// <summary>Gets the optional plain-text summary extracted from XML documentation.</summary>
    public string? DocComment { get; }

    /// <summary>Gets the ordered list of constant enum members.</summary>
    public EquatableArray<ExportedEnumMember> Members { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedEnum"/> record.
    /// </summary>
    /// <param name="cSharpFullName">The fully qualified C# enum name.</param>
    /// <param name="swiftName">The generated Swift enum name.</param>
    /// <param name="underlyingKind">The integral underlying primitive kind.</param>
    /// <param name="members">The enum constant members.</param>
    /// <param name="docComment">Optional XML doc summary.</param>
    /// <param name="direction">The ABI data-flow direction(s).</param>
    /// <param name="isFlags">Whether the enum is decorated with <see cref="System.FlagsAttribute"/>.</param>
    public ExportedEnum(
        string cSharpFullName,
        string swiftName,
        SwiftTypeKind underlyingKind,
        EquatableArray<ExportedEnumMember> members,
        string? docComment = null,
        DataFlowDirection direction = DataFlowDirection.Both,
        bool isFlags = false)
    {
        CSharpFullName = cSharpFullName;
        SwiftName = swiftName;
        UnderlyingKind = underlyingKind;
        Members = members;
        DocComment = docComment;
        Direction = direction;
        IsFlags = isFlags;
    }

    /// <summary>
    /// Creates a copy of this enum descriptor with an updated <see cref="Direction"/>.
    /// </summary>
    /// <param name="direction">The computed data-flow direction flags.</param>
    /// <returns>A new <see cref="ExportedEnum"/> instance with <paramref name="direction"/> applied.</returns>
    public ExportedEnum WithDirection(DataFlowDirection direction)
        => new(CSharpFullName, SwiftName, UnderlyingKind, Members, DocComment, direction, IsFlags);
}
