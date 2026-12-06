using System.Globalization;
using System.Text;
using DotSwift.Generator.Models;
using Microsoft.CodeAnalysis;

namespace DotSwift.Generator.Analysis;

/// <summary>
/// Pure identifier conversion, C ABI entry-point allocation, signature keying, and Swift literal formatting helpers.
/// </summary>
internal static class SwiftNaming
{
    /// <summary>
    /// Converts a PascalCase identifier into Swift-idiomatic <c>lowerCamelCase</c>.
    /// </summary>
    /// <param name="name">The identifier to convert.</param>
    /// <returns>
    /// The <c>lowerCamelCase</c> identifier, or <paramref name="name"/> unchanged if already lowercase or empty.
    /// </returns>
    public static string ToLowerCamelCase(string name)
    {
        if (string.IsNullOrEmpty(name)) return name;
        if (char.IsLower(name[0])) return name;
        if (name.Length == 1) return name.ToLowerInvariant();
        return char.ToLowerInvariant(name[0]) + name.Substring(1);
    }

    /// <summary>
    /// Converts a PascalCase, camelCase, or punctuation-delimited identifier into lowercase <c>snake_case</c>
    /// suitable for C ABI symbol names.
    /// </summary>
    /// <param name="value">The input identifier.</param>
    /// <returns>
    /// The normalized lowercase <c>snake_case</c> string trimmed of leading and trailing underscores.
    /// </returns>
    public static string ToSnakeCase(string value)
    {
        if (string.IsNullOrEmpty(value)) return value;

        var builder = new StringBuilder(value.Length + 4);
        for (int i = 0; i < value.Length; i++)
        {
            char c = value[i];
            if (char.IsUpper(c))
            {
                if (i > 0 && value[i - 1] != '_' && (char.IsLower(value[i - 1]) || char.IsDigit(value[i - 1])))
                {
                    builder.Append('_');
                }
                builder.Append(char.ToLowerInvariant(c));
            }
            else if (char.IsLetterOrDigit(c))
            {
                builder.Append(c);
            }
            else if (builder.Length > 0 && builder[builder.Length - 1] != '_')
            {
                builder.Append('_');
            }
        }

        return builder.ToString().Trim('_');
    }

    /// <summary>
    /// Replaces any non-alphanumeric character in <paramref name="value"/> with an underscore (<c>_</c>).
    /// </summary>
    /// <param name="value">The raw string to sanitize.</param>
    /// <returns>A valid identifier-safe string containing only letters, digits, and underscores.</returns>
    public static string SanitizeIdentifier(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (char c in value)
        {
            builder.Append(char.IsLetterOrDigit(c) ? c : '_');
        }
        return builder.ToString();
    }

    /// <summary>
    /// Strips a conventional C# leading <c>I</c> prefix from an interface name when followed by an uppercase letter
    /// (for example, <c>IAlbumStore</c> becomes <c>AlbumStore</c>, while <c>Item</c> remains <c>Item</c>).
    /// </summary>
    /// <param name="name">The C# interface name.</param>
    /// <returns>The Swift-idiomatic protocol name.</returns>
    public static string StripInterfacePrefix(string name)
    {
        if (name.Length >= 2 && name[0] == 'I' && char.IsUpper(name[1]))
        {
            return name.Substring(1);
        }
        return name;
    }

    /// <summary>
    /// Computes the default Swift type name for <paramref name="type"/>,
    /// stripping a leading <c>I</c> prefix for interfaces.
    /// </summary>
    /// <param name="type">The Roslyn type symbol.</param>
    /// <returns>The default Swift type or protocol name.</returns>
    public static string DefaultSwiftNameForType(INamedTypeSymbol type)
        => type.TypeKind == TypeKind.Interface
            ? StripInterfacePrefix(type.Name)
            : type.Name;

    /// <summary>
    /// Reserves a unique C ABI entry point name in <paramref name="usedEntryPoints"/>,
    /// appending numeric suffixes (<c>_2</c>, <c>_3</c>, ...) to disambiguate overloaded methods.
    /// </summary>
    /// <param name="baseEntryPoint">The preferred C ABI symbol name.</param>
    /// <param name="usedEntryPoints">The set of entry point names already claimed in the module.</param>
    /// <returns>The allocated unique entry point name.</returns>
    public static string AllocateUniqueEntryPoint(string baseEntryPoint, HashSet<string> usedEntryPoints)
    {
        if (usedEntryPoints.Add(baseEntryPoint))
        {
            return baseEntryPoint;
        }

        int suffix = 2;
        while (true)
        {
            string candidate = $"{baseEntryPoint}_{suffix}";
            if (usedEntryPoints.Add(candidate))
            {
                return candidate;
            }
            suffix++;
        }
    }

    /// <summary>
    /// Builds a canonical signature key from a Roslyn <see cref="IMethodSymbol"/>
    /// for overload and inheritance deduplication.
    /// </summary>
    /// <param name="method">The C# method symbol.</param>
    /// <returns>
    /// A normalized signature string combining method name and non-annotated fully qualified parameter types.
    /// </returns>
    public static string BuildMethodSignatureKey(IMethodSymbol method)
    {
        var builder = new StringBuilder();
        builder.Append(method.Name);
        builder.Append('(');
        for (int i = 0; i < method.Parameters.Length; i++)
        {
            if (i > 0) builder.Append(',');
            var parameterType = method.Parameters[i].Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
            builder.Append(parameterType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
        }
        builder.Append(')');
        return builder.ToString();
    }

    /// <summary>
    /// Builds a canonical signature key from an already extracted <see cref="ExportedMethod"/>
    /// matching the format produced by <see cref="BuildMethodSignatureKey"/>.
    /// </summary>
    /// <param name="method">The exported method model.</param>
    /// <returns>A normalized signature string for cross-hierarchy deduplication.</returns>
    public static string BuildExportedMethodSignatureKey(ExportedMethod method)
    {
        var builder = new StringBuilder();
        builder.Append(method.CSharpMethodName);
        builder.Append('(');
        for (int i = 0; i < method.Parameters.Length; i++)
        {
            if (i > 0) builder.Append(',');
            string rawTypeName = method.Parameters[i].Type.CSharpFullName;
            if (rawTypeName.EndsWith("?", StringComparison.Ordinal))
            {
                rawTypeName = rawTypeName.Substring(0, rawTypeName.Length - 1);
            }
            builder.Append(rawTypeName);
        }
        builder.Append(')');
        return builder.ToString();
    }

    /// <summary>
    /// Strips the redundant C# <c>Async</c> suffix from Swift async and streaming method names
    /// whenever the shortened name does not collide with an existing method on the same Swift type.
    /// </summary>
    /// <param name="methods">The list of extracted methods to normalize.</param>
    /// <returns>A new list containing methods with Swift-idiomatic async names.</returns>
    public static List<ExportedMethod> NormalizeAsyncMethodNames(List<ExportedMethod> methods)
    {
        var usedNamesByType = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var method in methods)
        {
            if (!usedNamesByType.TryGetValue(method.ContainingTypeSwiftName, out var usedNames))
            {
                usedNames = new HashSet<string>(StringComparer.Ordinal);
                usedNamesByType[method.ContainingTypeSwiftName] = usedNames;
            }
            usedNames.Add(method.SwiftMethodName);
        }

        var normalized = new List<ExportedMethod>(methods.Count);
        foreach (var method in methods)
        {
            string finalName = method.SwiftMethodName;
            if ((method.IsAsync || method.IsStream)
                && finalName.EndsWith("Async", StringComparison.Ordinal)
                && finalName.Length > 5)
            {
                string stripped = finalName.Substring(0, finalName.Length - 5);
                var usedNames = usedNamesByType[method.ContainingTypeSwiftName];
                if (!usedNames.Contains(stripped))
                {
                    usedNames.Remove(finalName);
                    usedNames.Add(stripped);
                    finalName = stripped;
                }
            }

            normalized.Add(finalName == method.SwiftMethodName
                ? method
                : method.WithSwiftMethodName(finalName));
        }

        return normalized;
    }

    /// <summary>
    /// Builds the exported Swift struct name for a DTO type, honoring explicit <c>[SwiftExport(Name = ...)]</c>
    /// overrides and flattening closed generic instantiations (such as <c>PagedResultOfAlbum</c>).
    /// </summary>
    /// <param name="dtoType">The Roslyn symbol for the DTO type.</param>
    /// <returns>The Swift type name.</returns>
    public static string BuildDtoSwiftName(INamedTypeSymbol dtoType)
    {
        string? explicitName = SymbolMetadata.GetNamedStringArgument(
            SymbolMetadata.GetSwiftExportAttribute(dtoType),
            "Name");
        if (!string.IsNullOrWhiteSpace(explicitName))
        {
            return explicitName!;
        }

        if (!dtoType.IsGenericType)
        {
            return dtoType.Name;
        }

        var argumentNames = dtoType.TypeArguments.Select(FormatTypeArgumentForSwiftName);
        return $"{dtoType.Name}Of{string.Join("And", argumentNames)}";
    }

    /// <summary>
    /// Formats a C# parameter's compile-time explicit default value as an equivalent Swift literal expression.
    /// </summary>
    /// <param name="parameter">The C# parameter symbol to inspect.</param>
    /// <param name="resolvedType">The resolved DotSwift type of <paramref name="parameter"/>.</param>
    /// <returns>
    /// A Swift literal expression (such as <c>nil</c>, <c>true</c>, <c>10</c>, <c>"USD"</c>, or <c>.none</c>),
    /// or <see langword="null"/> if the parameter has no supported explicit default value.
    /// </returns>
    public static string? FormatSwiftDefaultValue(IParameterSymbol parameter, TypeRef resolvedType)
    {
        if (!parameter.HasExplicitDefaultValue) return null;

        object? defaultValue = parameter.ExplicitDefaultValue;
        if (defaultValue is null)
        {
            return resolvedType.Kind == SwiftTypeKind.Optional ? "nil" : null;
        }

        var effectiveType = resolvedType.Kind == SwiftTypeKind.Optional && resolvedType.ElementType is not null
            ? resolvedType.ElementType
            : resolvedType;

        switch (effectiveType.Kind)
        {
            case SwiftTypeKind.Bool when defaultValue is bool boolValue:
                return boolValue ? "true" : "false";
            case SwiftTypeKind.Int8:
            case SwiftTypeKind.UInt8:
            case SwiftTypeKind.Int16:
            case SwiftTypeKind.UInt16:
            case SwiftTypeKind.Int32:
            case SwiftTypeKind.UInt32:
            case SwiftTypeKind.Int64:
            case SwiftTypeKind.UInt64:
            case SwiftTypeKind.Float:
            case SwiftTypeKind.Double:
                return Convert.ToString(defaultValue, CultureInfo.InvariantCulture);
            case SwiftTypeKind.String when defaultValue is string stringValue:
                return FormatSwiftStringLiteral(stringValue);
            case SwiftTypeKind.Enum:
                return FormatSwiftEnumDefaultValue(parameter, defaultValue);
            default:
                return null;
        }
    }

    /// <summary>
    /// Escapes a .NET string into a double-quoted Swift string literal.
    /// </summary>
    /// <param name="value">The raw string value to escape.</param>
    /// <returns>A Swift-escaped string literal enclosed in double quotes.</returns>
    public static string FormatSwiftStringLiteral(string value)
    {
        var builder = new StringBuilder(value.Length + 2);
        builder.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default: builder.Append(c); break;
            }
        }
        builder.Append('"');
        return builder.ToString();
    }

    /// <summary>
    /// Resolves the Swift default value expression for an enum parameter:
    /// a dot-syntax member name (such as <c>.none</c>) when a declared member matches,
    /// <c>[]</c> for zero on <c>[Flags]</c> enums without a zero constant,
    /// or <c>EnumName(rawValue: literal)</c> for undeclared or combined raw values.
    /// </summary>
    /// <param name="parameter">The enum or nullable-enum parameter symbol.</param>
    /// <param name="defaultValue">The constant underlying integral default value.</param>
    /// <returns>
    /// A Swift enum default expression, or <see langword="null"/> if the enum symbol or literal cannot be resolved.
    /// </returns>
    private static string? FormatSwiftEnumDefaultValue(IParameterSymbol parameter, object defaultValue)
    {
        var enumSymbol = parameter.Type is INamedTypeSymbol nullableNamed
            && nullableNamed.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            ? nullableNamed.TypeArguments[0] as INamedTypeSymbol
            : parameter.Type as INamedTypeSymbol;

        if (enumSymbol is null) return null;

        string targetLiteral = Convert.ToString(defaultValue, CultureInfo.InvariantCulture) ?? string.Empty;
        foreach (var field in enumSymbol.GetMembers().OfType<IFieldSymbol>())
        {
            if (field.IsConst && field.HasConstantValue && field.ConstantValue is not null)
            {
                string fieldLiteral = Convert.ToString(field.ConstantValue, CultureInfo.InvariantCulture)
                                      ?? string.Empty;
                if (fieldLiteral == targetLiteral)
                {
                    return "." + ToLowerCamelCase(field.Name);
                }
            }
        }

        if (string.IsNullOrEmpty(targetLiteral))
        {
            return null;
        }

        if (SymbolMetadata.HasFlagsAttribute(enumSymbol) && targetLiteral == "0")
        {
            return "[]";
        }

        string enumSwiftName = SymbolMetadata.GetTypeSwiftName(enumSymbol);
        return $"{enumSwiftName}(rawValue: {targetLiteral})";
    }

    /// <summary>
    /// Formats a generic type argument into an alphanumeric PascalCase fragment for flattened Swift DTO names.
    /// </summary>
    /// <param name="typeArgument">The generic type argument symbol.</param>
    /// <returns>A flattened identifier segment (e.g., <c>Data</c>, <c>StringList</c>, <c>OptionalInt32</c>).</returns>
    private static string FormatTypeArgumentForSwiftName(ITypeSymbol typeArgument)
    {
        if (typeArgument is IArrayTypeSymbol arrayType)
        {
            return arrayType.ElementType.SpecialType == SpecialType.System_Byte
                ? "Data"
                : $"{FormatTypeArgumentForSwiftName(arrayType.ElementType)}List";
        }

        if (typeArgument is INamedTypeSymbol namedType)
        {
            if (namedType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
                && namedType.TypeArguments.Length == 1
            )
            {
                return $"Optional{FormatTypeArgumentForSwiftName(namedType.TypeArguments[0])}";
            }
            if (namedType.IsGenericType)
            {
                return $"{namedType.Name}Of" +
                       string.Join("And", namedType.TypeArguments.Select(FormatTypeArgumentForSwiftName));
            }
            return namedType.Name;
        }

        return SanitizeIdentifier(typeArgument.Name);
    }
}
