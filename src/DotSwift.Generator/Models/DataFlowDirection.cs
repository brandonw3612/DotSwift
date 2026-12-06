namespace DotSwift.Generator.Models;

/// <summary>
/// Bitflags describing the direction(s) in which an exported enum, DTO, or union crosses the C ABI boundary.
/// Used to prune unused serialization codecs and select Swift <c>let</c> vs. <c>var</c> field mutability.
/// </summary>
[Flags]
internal enum DataFlowDirection
{
    /// <summary>Type is not referenced by any surviving exported signature.</summary>
    None = 0,

    /// <summary>Type is serialized by .NET and deserialized by Swift (return values, stream items, event payloads, property getters, and callback/reverse-protocol inputs).</summary>
    ToSwift = 1,

    /// <summary>Type is serialized by Swift and deserialized by .NET (method/constructor parameters, property setters, and callback/reverse-protocol outputs).</summary>
    FromSwift = 2,

    /// <summary>Type flows in both directions across the ABI boundary.</summary>
    Both = ToSwift | FromSwift
}
