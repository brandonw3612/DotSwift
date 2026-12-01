namespace DotSwift.Generator.Models;

/// <summary>
/// Maps an integer runtime type tag returned by C# to a concrete exported Swift subclass
/// so polymorphic handles can be wrapped as their most-derived Swift type.
/// </summary>
internal sealed record ExportedObjectSubtype
{
    /// <summary>Gets the one-based runtime dispatch tag checked by Swift wrapper functions.</summary>
    public int Tag { get; }

    /// <summary>Gets the fully qualified C# type name tested with the <c>is</c> operator.</summary>
    public string CSharpFullName { get; }

    /// <summary>Gets the Swift class name instantiated when <see cref="Tag"/> matches.</summary>
    public string SwiftName { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedObjectSubtype"/> class.
    /// </summary>
    /// <param name="tag">The unique one-based subtype tag.</param>
    /// <param name="cSharpFullName">The fully qualified C# subtype name.</param>
    /// <param name="swiftName">The corresponding Swift class name.</param>
    public ExportedObjectSubtype(int tag, string cSharpFullName, string swiftName)
    {
        Tag = tag;
        CSharpFullName = cSharpFullName;
        SwiftName = swiftName;
    }
}
