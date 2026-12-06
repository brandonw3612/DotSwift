namespace DotSwift.Generator.Models;

/// <summary>
/// Categorizes every .NET type supported by the DotSwift C ABI and binary wire protocol.
/// </summary>
internal enum SwiftTypeKind
{
    /// <summary>No return value (<c>void</c> / <c>Void</c>).</summary>
    Void,

    /// <summary>Boolean value (<c>bool</c> / <c>Bool</c>).</summary>
    Bool,

    /// <summary>Signed 8-bit integer (<c>sbyte</c> / <c>Int8</c>).</summary>
    Int8,

    /// <summary>Unsigned 8-bit integer (<c>byte</c> / <c>UInt8</c>).</summary>
    UInt8,

    /// <summary>Signed 16-bit integer (<c>short</c> / <c>Int16</c>).</summary>
    Int16,

    /// <summary>Unsigned 16-bit integer (<c>ushort</c> / <c>UInt16</c>).</summary>
    UInt16,

    /// <summary>Signed 32-bit integer (<c>int</c> / <c>Int32</c>).</summary>
    Int32,

    /// <summary>Unsigned 32-bit integer (<c>uint</c> / <c>UInt32</c>).</summary>
    UInt32,

    /// <summary>Signed 64-bit integer (<c>long</c> / <c>Int64</c>).</summary>
    Int64,

    /// <summary>Unsigned 64-bit integer (<c>ulong</c> / <c>UInt64</c>).</summary>
    UInt64,

    /// <summary>Single-precision IEEE 754 floating-point number (<c>float</c> / <c>Float</c>).</summary>
    Float,

    /// <summary>Double-precision IEEE 754 floating-point number (<c>double</c> / <c>Double</c>).</summary>
    Double,

    /// <summary>UTF-8 string (<c>string</c> / <c>String</c>).</summary>
    String,

    /// <summary>RFC 4122 globally unique identifier (<c>Guid</c> / <c>UUID</c>).</summary>
    Guid,

    /// <summary>UTC timestamp (<c>DateTime</c> / <c>Date</c>).</summary>
    DateTime,

    /// <summary>UTC offset timestamp (<c>DateTimeOffset</c> / <c>Date</c>).</summary>
    DateTimeOffset,

    /// <summary>Elapsed duration in seconds (<c>TimeSpan</c> / <c>TimeInterval</c>).</summary>
    TimeSpan,

    /// <summary>Base-10 floating-point decimal (<c>decimal</c> / <c>Decimal</c>).</summary>
    Decimal,

    /// <summary>Uniform resource identifier (<c>Uri</c> / <c>URL</c>).</summary>
    Uri,

    /// <summary>Opaque binary byte buffer (<c>byte[]</c> or <c>ReadOnlyMemory&lt;byte&gt;</c> / <c>Data</c>).</summary>
    Data,

    /// <summary>Cooperative cancellation token bridged to Swift structured concurrency.</summary>
    CancellationToken,

    /// <summary>Nullable value or reference type (<c>T?</c>).</summary>
    Optional,

    /// <summary>Ordered sequence (<c>T[]</c>, <c>List&lt;T&gt;</c>, or list/enumerable interface / <c>[T]</c>).</summary>
    List,

    /// <summary>Unordered unique set (<c>HashSet&lt;T&gt;</c> / <c>Set&lt;T&gt;</c>).</summary>
    Set,

    /// <summary>Key-value map (<c>Dictionary&lt;K, V&gt;</c> / <c>[K: V]</c>).</summary>
    Dictionary,

    /// <summary>User-defined .NET enum mapped to an open <c>RawRepresentable</c> Swift <c>enum</c> or <c>OptionSet</c> (<c>[Flags]</c>).</summary>
    Enum,

    /// <summary>User-defined .NET data transfer object mapped to a Swift <c>struct</c>.</summary>
    Dto,

    /// <summary>Closed polymorphic DTO hierarchy mapped to a Swift associated-value <c>enum</c>.</summary>
    Union,

    /// <summary>Stateful .NET reference type or interface backed by a <c>GCHandle</c>.</summary>
    Object,

    /// <summary>Swift closure bridged to a .NET delegate (<c>Action</c>, <c>Func</c>, or custom <c>delegate</c>).</summary>
    Delegate,

    /// <summary>Swift type implementing a <c>[SwiftProtocol]</c> .NET interface passed back into .NET.</summary>
    CallbackInterface
}
