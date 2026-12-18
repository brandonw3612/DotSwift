using System.Text;
using DotSwift.Tool.Models;

namespace DotSwift.Tool.Generators.Swift;

/// <summary>
/// Pure Swift identifier escaping, type name mapping, DocC comment formatting, and wire helper lookup utilities.
/// </summary>
internal static class SwiftFormatting
{
    private static readonly HashSet<string> SwiftKeywords = new(StringComparer.Ordinal)
    {
        "associatedtype", "class", "deinit", "enum", "extension", "fileprivate", "func", "import",
        "init", "inout", "internal", "let", "open", "operator", "private", "protocol", "public",
        "rethrows", "static", "struct", "subscript", "typealias", "var", "break", "case", "continue",
        "default", "defer", "do", "else", "fallthrough", "for", "guard", "if", "in", "repeat",
        "return", "switch", "where", "while", "as", "false", "is", "nil", "self", "Self", "super",
        "throw", "throws", "true", "try"
    };

    /// <summary>
    /// Appends <paramref name="body"/> (Swift statements emitted at <paramref name="indent"/> + 4 spaces)
    /// wrapped in <c>_dotSwiftAutoreleasepool { () -&gt; ReturnType in ... }</c> at <paramref name="indent"/>.
    /// Used for every <c>@convention(c)</c> trampoline .NET calls back into, since .NET threads drain no autorelease pool.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="body">The trampoline body; its <c>return</c> statements return from the pool closure.</param>
    /// <param name="indent">Indentation of the wrapper lines.</param>
    /// <param name="swiftReturnType">The trampoline's Swift return type; <c>Void</c> emits no leading <c>return</c>.</param>
    public static void AppendAutoreleasepoolWrapped(StringBuilder sb, StringBuilder body, string indent, string swiftReturnType = "Void")
    {
        string returnPrefix = swiftReturnType == "Void" ? string.Empty : "return ";
        sb.AppendLine($"{indent}{returnPrefix}_dotSwiftAutoreleasepool {{ () -> {swiftReturnType} in");
        foreach (string line in body.ToString().Split('\n'))
        {
            string trimmed = line.TrimEnd('\r');
            if (trimmed.Length == 0) continue;
            sb.Append("    ").AppendLine(trimmed);
        }
        sb.AppendLine($"{indent}}}");
    }

    /// <summary>
    /// Wraps <paramref name="name"/> in Swift backticks if it matches a reserved Swift keyword.
    /// </summary>
    /// <param name="name">The raw Swift identifier.</param>
    /// <returns>The backtick-escaped identifier if reserved, or <paramref name="name"/> unchanged.</returns>
    public static string EscapeIdentifier(string name)
        => SwiftKeywords.Contains(name) ? $"`{name}`" : name;

    /// <summary>
    /// Capitalizes the first character of <paramref name="name"/> using invariant casing (used for <c>setFoo</c> mutator names).
    /// </summary>
    /// <param name="name">The input identifier.</param>
    /// <returns>The capitalized identifier, or <paramref name="name"/> if empty.</returns>
    public static string ToUpperCamelCase(string name)
        => name.Length > 0 ? char.ToUpperInvariant(name[0]) + name.Substring(1) : name;

    /// <summary>
    /// Lowercases the first character of <paramref name="name"/> using invariant casing.
    /// </summary>
    /// <param name="name">The input identifier.</param>
    /// <returns>The lowerCamelCase identifier, or <paramref name="name"/> if empty.</returns>
    public static string ToLowerCamelCase(string name)
        => name.Length > 0 ? char.ToLowerInvariant(name[0]) + name.Substring(1) : name;

    /// <summary>
    /// Replaces characters invalid in internal helper function suffixes with underscores (<c>_</c>).
    /// </summary>
    /// <param name="name">The Swift type name to sanitize.</param>
    /// <returns>An identifier-safe helper suffix.</returns>
    public static string SanitizeHelperName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        }
        return sb.ToString();
    }

    /// <summary>
    /// Replaces characters illegal in host file names with underscores (<c>_</c>).
    /// </summary>
    /// <param name="name">The candidate Swift file base name.</param>
    /// <returns>A filesystem-safe base name.</returns>
    public static string SanitizeFileName(string name)
    {
        char[] invalidChars = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            sb.Append(invalidChars.Contains(c) ? '_' : c);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Emits Swift DocC <c>///</c> lines for <paramref name="doc"/> at the specified indentation.
    /// Does nothing when <paramref name="doc"/> is <see langword="null"/> or whitespace.
    /// </summary>
    /// <param name="sb">The destination Swift source builder.</param>
    /// <param name="doc">Plain-text documentation summary, possibly multi-line.</param>
    /// <param name="indent">Leading whitespace indentation.</param>
    public static void EmitDocComment(StringBuilder sb, string? doc, string indent)
    {
        if (string.IsNullOrWhiteSpace(doc)) return;
        foreach (string line in doc.Replace("\r\n", "\n").Split('\n'))
        {
            sb.AppendLine($"{indent}/// {line}");
        }
    }

    /// <summary>
    /// Formats a Swift function or initializer parameter declaration (with optional default value clause).
    /// </summary>
    /// <param name="parameter">The parameter manifest descriptor.</param>
    /// <param name="includeDefaultValue">
    /// <see langword="true"/> to emit <c>= defaultValue</c> when present; <see langword="false"/> for protocol requirements
    /// where Swift disallows default parameter values.
    /// </param>
    /// <returns>The formatted Swift parameter declaration.</returns>
    public static string FormatParameter(ExportedParameterManifest parameter, bool includeDefaultValue = true)
    {
        string typeSyntax = parameter.Type.Kind == "Delegate"
            ? $"@escaping {ToSwiftType(parameter.Type)}"
            : ToSwiftType(parameter.Type);
        string declaration = $"{EscapeIdentifier(parameter.Name)}: {typeSyntax}";
        return includeDefaultValue && !string.IsNullOrWhiteSpace(parameter.DefaultValue)
            ? $"{declaration} = {parameter.DefaultValue}"
            : declaration;
    }

    /// <summary>
    /// Formats the Swift expression that acquires a scoped <c>_DotSwiftHandleLease</c> from an exported object or protocol existential.
    /// </summary>
    /// <param name="type">The object type reference.</param>
    /// <param name="expression">The Swift expression evaluating to the object or existential.</param>
    /// <returns>A throwing Swift expression returning <c>_DotSwiftHandleLease</c>.</returns>
    public static string FormatBorrowHandleLeaseExpression(TypeRefManifest type, string expression)
        => type.IsInterface
            ? $"try _dotSwiftBorrowHandleLease({expression}, typeName: \"{type.Name}\")"
            : $"try {expression}._borrowHandleLease()";

    /// <summary>
    /// Formats the Swift expression that acquires a scoped <c>_DotSwiftHandleLease</c> from <c>self</c> inside either
    /// a concrete class method or a protocol extension method.
    /// </summary>
    /// <param name="protocolSelfTypeName">
    /// The Swift protocol name when emitting inside a <c>public extension Protocol</c>, or <see langword="null"/> inside a class.
    /// </param>
    /// <returns>A throwing Swift expression returning <c>_DotSwiftHandleLease</c>.</returns>
    public static string FormatSelfBorrowLeaseExpression(string? protocolSelfTypeName)
        => protocolSelfTypeName is not null
            ? $"try _dotSwiftBorrowHandleLease(self, typeName: \"{protocolSelfTypeName}\")"
            : "try self._borrowHandleLease()";

    /// <summary>
    /// Formats the Swift expression that borrows a handle into <paramref name="scopeVar"/> from an exported object or protocol existential.
    /// </summary>
    /// <param name="scopeVar">The local <c>_DotSwiftBorrowScope</c> variable name.</param>
    /// <param name="type">The object type reference.</param>
    /// <param name="expression">The Swift expression evaluating to the object or existential.</param>
    /// <returns>A throwing Swift expression returning <c>UnsafeMutableRawPointer</c>.</returns>
    public static string FormatScopeBorrowExpression(string scopeVar, TypeRefManifest type, string expression)
        => type.IsInterface
            ? $"try {scopeVar}.borrow({expression}, typeName: \"{type.Name}\")"
            : $"try {scopeVar}.borrow({expression})";

    /// <summary>
    /// Formats the Swift expression that borrows <c>self</c>'s handle into <paramref name="scopeVar"/> inside either
    /// a concrete class method or a protocol extension method.
    /// </summary>
    /// <param name="scopeVar">The local <c>_DotSwiftBorrowScope</c> variable name.</param>
    /// <param name="protocolSelfTypeName">
    /// The Swift protocol name when emitting inside a <c>public extension Protocol</c>, or <see langword="null"/> inside a class.
    /// </param>
    /// <returns>A throwing Swift expression returning <c>UnsafeMutableRawPointer</c>.</returns>
    public static string FormatScopeSelfBorrowExpression(string scopeVar, string? protocolSelfTypeName)
        => protocolSelfTypeName is not null
            ? $"try {scopeVar}.borrow(self, typeName: \"{protocolSelfTypeName}\")"
            : $"try {scopeVar}.borrow(self)";

    /// <summary>
    /// Determines whether <paramref name="type"/> is an integer, <c>String</c>, or <c>UUID</c> type eligible
    /// for automatic SwiftUI <c>Identifiable</c> conformance.
    /// </summary>
    /// <param name="type">The candidate identifier property type.</param>
    /// <returns><see langword="true"/> if suitable as an <c>Identifiable.ID</c> type; otherwise, <see langword="false"/>.</returns>
    public static bool IsHashableIdType(TypeRefManifest type) => type.Kind is
        "Int8" or "UInt8" or "Int16" or "UInt16" or "Int32" or "UInt32" or "Int64" or "UInt64"
        or "String" or "Guid";

    /// <summary>
    /// Builds a canonical Swift constructor signature key used to detect matching ancestor initializers requiring <c>override</c>.
    /// </summary>
    /// <param name="constructor">The constructor descriptor.</param>
    /// <returns>A normalized parameter label/type signature string.</returns>
    public static string BuildConstructorSignature(ExportedObjectConstructorManifest constructor)
        => string.Join(",", constructor.Parameters.Select(p => $"{EscapeIdentifier(p.Name)}:{ToSwiftType(p.Type)}"));

    /// <summary>
    /// Builds a canonical Swift protocol method signature key for the first <paramref name="parameterCount"/> parameters,
    /// used to prevent generating duplicate default-argument convenience overloads.
    /// </summary>
    /// <param name="method">The protocol method descriptor.</param>
    /// <param name="parameterCount">The number of leading parameters included in the overload.</param>
    /// <returns>A normalized signature key distinguishing sync, async, and stream overloads.</returns>
    public static string BuildProtocolMethodSignatureKey(ExportedMethodManifest method, int parameterCount)
    {
        string args = string.Join(",", method.Parameters.Take(parameterCount).Select(p => $"{EscapeIdentifier(p.Name)}:{ToSwiftType(p.Type)}"));
        string kindPrefix = method.IsStream ? "S" : method.IsAsync ? "A" : "Y";
        return $"{kindPrefix}:{method.SwiftMethodName}({args})";
    }

    /// <summary>
    /// Formats the Swift stream element type for an exported C# event:
    /// <c>Void</c> for signal events, the single element type for 1-payload events,
    /// or a (labeled or unlabeled) Swift tuple for multi-parameter events.
    /// </summary>
    /// <param name="exportedEvent">The exported event descriptor.</param>
    /// <returns>The formatted Swift element type syntax.</returns>
    public static string FormatEventElementType(ExportedEventManifest exportedEvent)
    {
        if (exportedEvent.Payload.Count == 0)
        {
            return "Void";
        }
        if (exportedEvent.Payload.Count == 1)
        {
            return ToSwiftType(exportedEvent.Payload[0].Type);
        }

        var parts = new List<string>(exportedEvent.Payload.Count);
        foreach (var item in exportedEvent.Payload)
        {
            string swiftType = ToSwiftType(item.Type);
            parts.Add(!string.IsNullOrWhiteSpace(item.Label)
                ? $"{EscapeIdentifier(item.Label!)}: {swiftType}"
                : swiftType);
        }
        return $"({string.Join(", ", parts)})";
    }

    /// <summary>
    /// Formats a recursive <see cref="TypeRefManifest"/> into idiomatic Swift type syntax
    /// (including <c>any Protocol</c>, <c>(any Protocol)?</c>, <c>@Sendable (...) [async] throws -&gt; R</c>,
    /// <c>[T]</c>, <c>Set&lt;T&gt;</c>, and <c>[K: V]</c>).
    /// </summary>
    /// <param name="type">The type descriptor to format.</param>
    /// <returns>The Swift type syntax.</returns>
    public static string ToSwiftType(TypeRefManifest type) => type.Kind switch
    {
        "Optional" => NeedsOptionalParens(type.ElementType!)
            ? $"({ToSwiftType(type.ElementType!)})?"
            : $"{ToSwiftType(type.ElementType!)}?",
        "List" => $"[{ToSwiftType(type.ElementType!)}]",
        "Set" => $"Set<{ToSwiftType(type.ElementType!)}>",
        "Dictionary" => $"[{ToSwiftType(type.KeyType!)}: {ToSwiftType(type.ValueType!)}]",
        "Object" when type.IsInterface => $"any {EscapeIdentifier(type.Name!)}",
        "CallbackInterface" => $"any {EscapeIdentifier(type.Name!)}",
        "Delegate" => FormatDelegateType(type),
        "Enum" or "Dto" or "Union" or "Object" => EscapeIdentifier(type.Name!),
        _ => ToPrimitiveSwiftType(type.Kind)
    };

    private static bool NeedsOptionalParens(TypeRefManifest elementType)
        => (elementType.Kind == "Object" && elementType.IsInterface)
           || elementType.Kind is "CallbackInterface" or "Delegate";

    private static string FormatDelegateType(TypeRefManifest delegateType)
    {
        string paramTypes = delegateType.Parameters is { Count: > 0 }
            ? string.Join(", ", delegateType.Parameters.Select(p => ToSwiftType(p.Type)))
            : string.Empty;
        string asyncClause = delegateType.IsAsync ? " async" : string.Empty;
        string returnType = delegateType.ReturnType is null || delegateType.ReturnType.Kind == "Void"
            ? "Void"
            : ToSwiftType(delegateType.ReturnType);
        return $"@Sendable ({paramTypes}){asyncClause} throws -> {returnType}";
    }

    /// <summary>
    /// Maps a primitive or built-in DotSwift kind string to its Swift Standard Library or Foundation type name.
    /// </summary>
    /// <param name="kind">The DotSwift type kind name.</param>
    /// <returns>The Swift type name.</returns>
    /// <exception cref="NotSupportedException">Thrown when <paramref name="kind"/> is not a recognized primitive or built-in kind.</exception>
    public static string ToPrimitiveSwiftType(string kind) => kind switch
    {
        "Void" => "Void",
        "Bool" => "Bool",
        "Int8" => "Int8",
        "UInt8" => "UInt8",
        "Int16" => "Int16",
        "UInt16" => "UInt16",
        "Int32" => "Int32",
        "UInt32" => "UInt32",
        "Int64" => "Int64",
        "UInt64" => "UInt64",
        "Float" => "Float",
        "Double" => "Double",
        "String" => "String",
        "Guid" => "UUID",
        "DateTime" => "Date",
        "DateTimeOffset" => "Date",
        "TimeSpan" => "TimeInterval",
        "Decimal" => "Decimal",
        "Uri" => "URL",
        "Data" => "Data",
        _ => throw new NotSupportedException($"Unsupported DotSwift Swift type kind: '{kind}'.")
    };

    /// <summary>
    /// Returns the Swift <c>DotSwiftWireWriter</c> method name corresponding to a primitive or built-in <paramref name="kind"/>.
    /// </summary>
    /// <param name="kind">The DotSwift type kind name.</param>
    /// <returns>The Swift <c>write*</c> method name.</returns>
    /// <exception cref="NotSupportedException">Thrown when <paramref name="kind"/> has no primitive wire writer method.</exception>
    public static string GetPrimitiveWriteMethod(string kind) => kind switch
    {
        "Bool" => "writeBool",
        "Int8" => "writeInt8",
        "UInt8" => "writeUInt8",
        "Int16" => "writeInt16",
        "UInt16" => "writeUInt16",
        "Int32" => "writeInt32",
        "UInt32" => "writeUInt32",
        "Int64" => "writeInt64",
        "UInt64" => "writeUInt64",
        "Float" => "writeFloat",
        "Double" => "writeDouble",
        "String" => "writeString",
        "Guid" => "writeUUID",
        "DateTime" => "writeDate",
        "DateTimeOffset" => "writeDate",
        "TimeSpan" => "writeTimeInterval",
        "Decimal" => "writeDecimal",
        "Uri" => "writeURL",
        "Data" => "writeData",
        _ => throw new NotSupportedException($"Unsupported primitive write kind: '{kind}'.")
    };

    /// <summary>
    /// Returns the Swift <c>DotSwiftWireReader</c> method name corresponding to a primitive or built-in <paramref name="kind"/>.
    /// </summary>
    /// <param name="kind">The DotSwift type kind name.</param>
    /// <returns>The Swift <c>read*</c> method name.</returns>
    /// <exception cref="NotSupportedException">Thrown when <paramref name="kind"/> has no primitive wire reader method.</exception>
    public static string GetPrimitiveReadMethod(string kind) => kind switch
    {
        "Bool" => "readBool",
        "Int8" => "readInt8",
        "UInt8" => "readUInt8",
        "Int16" => "readInt16",
        "UInt16" => "readUInt16",
        "Int32" => "readInt32",
        "UInt32" => "readUInt32",
        "Int64" => "readInt64",
        "UInt64" => "readUInt64",
        "Float" => "readFloat",
        "Double" => "readDouble",
        "String" => "readString",
        "Guid" => "readUUID",
        "DateTime" => "readDate",
        "DateTimeOffset" => "readDate",
        "TimeSpan" => "readTimeInterval",
        "Decimal" => "readDecimal",
        "Uri" => "readURL",
        "Data" => "readData",
        _ => throw new NotSupportedException($"Unsupported primitive read kind: '{kind}'.")
    };
}
