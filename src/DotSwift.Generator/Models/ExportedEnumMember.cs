namespace DotSwift.Generator.Models;

/// <summary>
/// Semantic model of a single constant member in an <see cref="ExportedEnum"/>.
/// </summary>
internal sealed record ExportedEnumMember
{
    /// <summary>Gets the original C# enum member name.</summary>
    public string CSharpName { get; }

    /// <summary>Gets the Swift-idiomatic <c>lowerCamelCase</c> enum case name.</summary>
    public string SwiftName { get; }

    /// <summary>Gets the invariant-culture string representation of the integral constant value (supports full <see cref="ulong"/> range).</summary>
    public string RawValueLiteral { get; }

    /// <summary>Gets the optional plain-text summary extracted from XML documentation.</summary>
    public string? DocComment { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedEnumMember"/> class.
    /// </summary>
    /// <param name="cSharpName">The original C# member name.</param>
    /// <param name="swiftName">The Swift enum case name.</param>
    /// <param name="rawValueLiteral">The invariant string literal of the underlying integral value.</param>
    /// <param name="docComment">Optional XML doc summary.</param>
    public ExportedEnumMember(string cSharpName, string swiftName, string rawValueLiteral, string? docComment = null)
    {
        CSharpName = cSharpName;
        SwiftName = swiftName;
        RawValueLiteral = rawValueLiteral;
        DocComment = docComment;
    }
}
