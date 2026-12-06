using DotSwift.Generator.Models;

namespace DotSwift.Generator.Emitters;

/// <summary>
/// Formats DotSwift <see cref="TypeRef"/> descriptors into managed C# type expressions,
/// NativeAOT C ABI parameter/return types, and <c>DotSwiftWireReader</c>/<c>DotSwiftWireWriter</c> method names.
/// </summary>
internal static class CSharpTypeFormatter
{
    /// <summary>
    /// Formats <paramref name="type"/> as a fully qualified managed C# type expression
    /// suitable for local variables and managed async runner parameters.
    /// </summary>
    /// <param name="type">The resolved type descriptor.</param>
    /// <returns>The C# managed type syntax.</returns>
    public static string FormatManagedType(TypeRef type) => type.Kind switch
    {
        SwiftTypeKind.Void => "void",
        SwiftTypeKind.Bool => "bool",
        SwiftTypeKind.Int8 => "sbyte",
        SwiftTypeKind.UInt8 => "byte",
        SwiftTypeKind.Int16 => "short",
        SwiftTypeKind.UInt16 => "ushort",
        SwiftTypeKind.Int32 => "int",
        SwiftTypeKind.UInt32 => "uint",
        SwiftTypeKind.Int64 => "long",
        SwiftTypeKind.UInt64 => "ulong",
        SwiftTypeKind.Float => "float",
        SwiftTypeKind.Double => "double",
        SwiftTypeKind.String => "string",
        SwiftTypeKind.Guid => "global::System.Guid",
        SwiftTypeKind.DateTime => "global::System.DateTime",
        SwiftTypeKind.DateTimeOffset => "global::System.DateTimeOffset",
        SwiftTypeKind.TimeSpan => "global::System.TimeSpan",
        SwiftTypeKind.Decimal => "decimal",
        SwiftTypeKind.Uri => "global::System.Uri",
        SwiftTypeKind.Data => type.ListKind == CSharpListKind.ReadOnlyMemory
            ? "global::System.ReadOnlyMemory<byte>"
            : "byte[]",
        SwiftTypeKind.CancellationToken => "global::System.Threading.CancellationToken",
        SwiftTypeKind.Enum or SwiftTypeKind.Dto or SwiftTypeKind.Union or SwiftTypeKind.Object
            or SwiftTypeKind.Delegate or SwiftTypeKind.CallbackInterface => type.CSharpFullName,
        SwiftTypeKind.Optional => $"{FormatManagedType(type.ElementType!)}?",
        SwiftTypeKind.List => type.ListKind == CSharpListKind.Array
            ? $"{FormatManagedType(type.ElementType!)}[]"
            : $"List<{FormatManagedType(type.ElementType!)}>",
        SwiftTypeKind.Set => $"HashSet<{FormatManagedType(type.ElementType!)}>",
        SwiftTypeKind.Dictionary => $"Dictionary<{FormatManagedType(type.KeyType!)}, {FormatManagedType(type.ValueType!)}>",
        _ => type.CSharpFullName
    };

    /// <summary>
    /// Formats <paramref name="type"/> preserving exact declared .NET interface collection types
    /// (such as <c>IReadOnlyList&lt;T&gt;</c>) required for invariant generic type arguments like <c>Task&lt;T&gt;</c>.
    /// </summary>
    /// <param name="type">The resolved type descriptor.</param>
    /// <returns>The exact C# type syntax.</returns>
    public static string FormatExactCSharpType(TypeRef type) => type.Kind switch
    {
        SwiftTypeKind.Optional => $"{FormatExactCSharpType(type.ElementType!)}?",
        SwiftTypeKind.List or SwiftTypeKind.Set or SwiftTypeKind.Dictionary => type.CSharpFullName,
        _ => FormatManagedType(type)
    };

    /// <summary>
    /// Maps <paramref name="type"/> to its blittable C ABI return type for <c>[UnmanagedCallersOnly]</c> entry points
    /// (<c>DotSwiftBuffer</c> for wire-serialized types and strings, or a scalar ABI type otherwise).
    /// </summary>
    /// <param name="type">The resolved return type descriptor.</param>
    /// <returns>The blittable C# return type syntax.</returns>
    public static string ToAbiReturnType(TypeRef type)
        => type.UsesBinaryWire || type.Kind == SwiftTypeKind.String
            ? "global::DotSwift.Wire.DotSwiftBuffer"
            : ToAbiScalarType(type);

    /// <summary>
    /// Maps a non-wire <paramref name="type"/> to its blittable C ABI scalar or callback-struct type
    /// (<c>byte*</c> for C strings, <c>byte</c> for booleans, <c>nint</c> for object handles,
    /// <c>DotSwiftSyncCallback</c>/<c>DotSwiftAsyncCallback</c>/<c>DotSwiftCallbackInterface</c> for callbacks,
    /// or the underlying primitive for enums).
    /// </summary>
    /// <param name="type">The resolved scalar type descriptor.</param>
    /// <returns>The blittable C# scalar type syntax.</returns>
    public static string ToAbiScalarType(TypeRef type) => type.Kind switch
    {
        SwiftTypeKind.Enum => ToPrimitiveType(type.UnderlyingKind),
        SwiftTypeKind.String => "byte*",
        SwiftTypeKind.Bool => "byte",
        SwiftTypeKind.Object => "nint",
        SwiftTypeKind.Delegate => type.DelegateIsAsync
            ? "global::DotSwift.Runtime.DotSwiftAsyncCallback"
            : "global::DotSwift.Runtime.DotSwiftSyncCallback",
        SwiftTypeKind.CallbackInterface => "global::DotSwift.Runtime.DotSwiftCallbackInterface",
        _ => ToPrimitiveType(type.Kind)
    };

    /// <summary>
    /// Maps a primitive <see cref="SwiftTypeKind"/> to its blittable C# keyword type.
    /// </summary>
    /// <param name="kind">The primitive type kind.</param>
    /// <returns>The corresponding C# primitive keyword.</returns>
    public static string ToPrimitiveType(SwiftTypeKind kind) => kind switch
    {
        SwiftTypeKind.Void => "void",
        SwiftTypeKind.Bool => "byte",
        SwiftTypeKind.Int8 => "sbyte",
        SwiftTypeKind.UInt8 => "byte",
        SwiftTypeKind.Int16 => "short",
        SwiftTypeKind.UInt16 => "ushort",
        SwiftTypeKind.Int32 => "int",
        SwiftTypeKind.UInt32 => "uint",
        SwiftTypeKind.Int64 => "long",
        SwiftTypeKind.UInt64 => "ulong",
        SwiftTypeKind.Float => "float",
        SwiftTypeKind.Double => "double",
        _ => "void"
    };

    /// <summary>
    /// Returns the <c>DotSwiftWireWriter</c> method name used to write an enum's integral underlying <paramref name="kind"/>.
    /// </summary>
    /// <param name="kind">The integral enum underlying kind.</param>
    /// <returns>The corresponding <c>Write*</c> method name.</returns>
    public static string GetPrimitiveWriteMethod(SwiftTypeKind kind) => kind switch
    {
        SwiftTypeKind.Int8 => "WriteInt8",
        SwiftTypeKind.UInt8 => "WriteUInt8",
        SwiftTypeKind.Int16 => "WriteInt16",
        SwiftTypeKind.UInt16 => "WriteUInt16",
        SwiftTypeKind.Int32 => "WriteInt32",
        SwiftTypeKind.UInt32 => "WriteUInt32",
        SwiftTypeKind.Int64 => "WriteInt64",
        SwiftTypeKind.UInt64 => "WriteUInt64",
        _ => "WriteInt32"
    };

    /// <summary>
    /// Returns the <c>DotSwiftWireReader</c> method name used to read an enum's integral underlying <paramref name="kind"/>.
    /// </summary>
    /// <param name="kind">The integral enum underlying kind.</param>
    /// <returns>The corresponding <c>Read*</c> method name.</returns>
    public static string GetPrimitiveReadMethod(SwiftTypeKind kind) => kind switch
    {
        SwiftTypeKind.Int8 => "ReadInt8",
        SwiftTypeKind.UInt8 => "ReadUInt8",
        SwiftTypeKind.Int16 => "ReadInt16",
        SwiftTypeKind.UInt16 => "ReadUInt16",
        SwiftTypeKind.Int32 => "ReadInt32",
        SwiftTypeKind.UInt32 => "ReadUInt32",
        SwiftTypeKind.Int64 => "ReadInt64",
        SwiftTypeKind.UInt64 => "ReadUInt64",
        _ => "ReadInt32"
    };

    /// <summary>
    /// Escapes a C# identifier with a leading <c>@</c> prefix to prevent collisions with C# keywords.
    /// </summary>
    /// <param name="name">The raw identifier name.</param>
    /// <returns>The verbatim-escaped C# identifier.</returns>
    public static string EscapeIdentifier(string name) => "@" + name;
}
