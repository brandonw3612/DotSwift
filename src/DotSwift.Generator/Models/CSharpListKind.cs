namespace DotSwift.Generator.Models;

/// <summary>
/// Identifies the concrete C# representation backing a <see cref="SwiftTypeKind.List"/>
/// or <see cref="SwiftTypeKind.Data"/> type.
/// </summary>
internal enum CSharpListKind
{
    /// <summary>
    /// Not a sequence or buffer type.
    /// </summary>
    None,

    /// <summary>
    /// Single-dimensional C# array (<c>T[]</c> or <c>byte[]</c>).
    /// </summary>
    Array,

    /// <summary>
    /// Concrete <see cref="System.Collections.Generic.List{T}"/>.
    /// </summary>
    List,

    /// <summary>
    /// Collection interface such as <c>IList&lt;T&gt;</c>, <c>IReadOnlyList&lt;T&gt;</c>,
    /// or <c>IEnumerable&lt;T&gt;</c>.
    /// </summary>
    InterfaceList,

    /// <summary>
    /// <c>System.ReadOnlyMemory&lt;byte&gt;</c> mapped to Swift <c>Foundation.Data</c>.
    /// </summary>
    ReadOnlyMemory
}
