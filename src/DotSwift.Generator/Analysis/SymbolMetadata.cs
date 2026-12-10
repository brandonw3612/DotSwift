using System.Xml.Linq;
using DotSwift.Generator.Diagnostics;
using DotSwift.Generator.Models;
using Microsoft.CodeAnalysis;

namespace DotSwift.Generator.Analysis;

/// <summary>
/// Roslyn symbol inspection helpers for reading DotSwift attributes, XML documentation comments,
/// type hierarchy relationships, async return wrappers, and primitive type mappings.
/// </summary>
internal static class SymbolMetadata
{
    private static readonly SymbolDisplayFormat ExactCSharpTypeFormat =
        SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(
            SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

    /// <summary>
    /// Formats <paramref name="type"/> as a fully qualified C# type syntax preserving nullable reference type
    /// annotations (including nested generic type arguments), suitable for explicit interface implementations.
    /// </summary>
    /// <param name="type">The Roslyn type symbol to format.</param>
    /// <returns>The exact C# type syntax string.</returns>
    public static string FormatExactCSharpType(ITypeSymbol type)
        => type.ToDisplayString(ExactCSharpTypeFormat);

    /// <summary>
    /// Returns <paramref name="preferred"/> when it refers to a syntax location in source;
    /// otherwise falls back to <paramref name="fallback"/> (preventing referenced-assembly metadata locations
    /// from hiding source-level attribute diagnostics).
    /// </summary>
    /// <param name="preferred">The primary symbol location to check.</param>
    /// <param name="fallback">The fallback source location used when <paramref name="preferred"/> is not in source.</param>
    /// <returns><paramref name="preferred"/> if it is in source; otherwise, <paramref name="fallback"/>.</returns>
    public static Location? PickSourceLocation(Location? preferred, Location? fallback)
        => preferred is { IsInSource: true } ? preferred : fallback;

    /// <summary>
    /// Returns the <c>[SwiftExport]</c> attribute applied to <paramref name="symbol"/>, if present.
    /// </summary>
    /// <param name="symbol">The Roslyn symbol to inspect.</param>
    /// <returns>The matching <see cref="AttributeData"/>, or <see langword="null"/> if not decorated.</returns>
    public static AttributeData? GetSwiftExportAttribute(ISymbol symbol) =>
        symbol.GetAttributes().FirstOrDefault(
            attribute => attribute.AttributeClass?.ToDisplayString() == WellKnownTypes.SwiftExportAttribute
        );

    /// <summary>
    /// Resolves the Swift namespace or type name for <paramref name="containingType"/>,
    /// using <c>[SwiftExport(Name = ...)]</c> when specified or falling back to its C# name.
    /// </summary>
    /// <param name="containingType">The C# type symbol.</param>
    /// <returns>The resolved Swift name.</returns>
    public static string GetTypeSwiftName(INamedTypeSymbol containingType) =>
        GetNamedStringArgument(GetSwiftExportAttribute(containingType), "Name") ?? containingType.Name;

    /// <summary>
    /// Determines whether <paramref name="symbol"/> is excluded from export
    /// via <c>[SwiftIgnore]</c> or <c>[JsonIgnore]</c>.
    /// </summary>
    /// <param name="symbol">The property, field, constructor, method, or event symbol to check.</param>
    /// <returns><see langword="true"/> if the member should be ignored; otherwise, <see langword="false"/>.</returns>
    public static bool HasIgnoreAttribute(ISymbol symbol) =>
        symbol.GetAttributes().Any(attribute =>
            attribute.AttributeClass?.ToDisplayString() == WellKnownTypes.SwiftIgnoreAttribute
            || attribute.AttributeClass?.Name == WellKnownTypes.JsonIgnoreAttributeName
        );

    /// <summary>
    /// Determines whether <paramref name="enumType"/> is decorated with <see cref="System.FlagsAttribute"/>.
    /// </summary>
    /// <param name="enumType">The enum type symbol to inspect.</param>
    /// <returns><see langword="true"/> if <c>[Flags]</c> is applied; otherwise, <see langword="false"/>.</returns>
    public static bool HasFlagsAttribute(INamedTypeSymbol enumType) =>
        enumType.GetAttributes().Any(attribute =>
            attribute.AttributeClass?.ToDisplayString() == WellKnownTypes.FlagsAttribute
        );

    /// <summary>
    /// Determines whether <paramref name="constructor"/> is decorated with
    /// <c>[System.Diagnostics.CodeAnalysis.SetsRequiredMembers]</c>.
    /// </summary>
    /// <param name="constructor">The constructor method symbol to inspect.</param>
    /// <returns><see langword="true"/> if the constructor sets all required members; otherwise, <see langword="false"/>.</returns>
    public static bool HasSetsRequiredMembersAttribute(IMethodSymbol constructor) =>
        constructor.GetAttributes().Any(attribute =>
            attribute.AttributeClass?.ToDisplayString() == WellKnownTypes.SetsRequiredMembersAttribute
        );

    /// <summary>
    /// Collects all C# <c>required</c> instance properties and fields declared across <paramref name="type"/>
    /// and its ancestor classes in base-to-derived declaration order, deduplicating overridden members by name.
    /// </summary>
    /// <param name="type">The concrete class or struct symbol to inspect.</param>
    /// <returns>
    /// Ordered tuples containing each required member symbol, its resolved type symbol, and whether it can be
    /// assigned in a public object initializer from generated bridge code.
    /// </returns>
    public static List<(ISymbol Member, ITypeSymbol Type, bool IsPubliclySettable)> CollectRequiredMembers(INamedTypeSymbol type)
    {
        var hierarchy = new List<INamedTypeSymbol>();
        for (var current = type;
             current is not null && current.SpecialType == SpecialType.None;
             current = current.BaseType)
        {
            hierarchy.Add(current);
        }
        hierarchy.Reverse();

        var ordered = new List<(ISymbol Member, ITypeSymbol Type, bool IsPubliclySettable)>();
        var indexByName = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var current in hierarchy)
        {
            foreach (var member in current.GetMembers())
            {
                if (member.IsStatic) continue;

                if (member is IPropertySymbol { IsRequired: true, IsIndexer: false } property)
                {
                    bool isPubliclySettable = property.DeclaredAccessibility == Accessibility.Public
                        && property.SetMethod is { DeclaredAccessibility: Accessibility.Public };
                    var entry = ((ISymbol)property, property.Type, isPubliclySettable);
                    if (indexByName.TryGetValue(property.Name, out int existingIndex))
                    {
                        ordered[existingIndex] = entry;
                    }
                    else
                    {
                        indexByName[property.Name] = ordered.Count;
                        ordered.Add(entry);
                    }
                }
                else if (member is IFieldSymbol { IsRequired: true, IsImplicitlyDeclared: false, IsConst: false } field)
                {
                    bool isPubliclySettable = field.DeclaredAccessibility == Accessibility.Public && !field.IsReadOnly;
                    var entry = ((ISymbol)field, field.Type, isPubliclySettable);
                    if (indexByName.TryGetValue(field.Name, out int existingIndex))
                    {
                        ordered[existingIndex] = entry;
                    }
                    else
                    {
                        indexByName[field.Name] = ordered.Count;
                        ordered.Add(entry);
                    }
                }
            }
        }

        return ordered;
    }

    /// <summary>
    /// Reads a named <see cref="bool"/> property from <paramref name="attribute"/>.
    /// </summary>
    /// <param name="attribute">The attribute data to inspect, or <see langword="null"/>.</param>
    /// <param name="argumentName">The attribute property name.</param>
    /// <param name="defaultValue">The value returned when the attribute or argument is absent.</param>
    /// <returns>The configured boolean value, or <paramref name="defaultValue"/>.</returns>
    public static bool GetNamedBoolArgument(AttributeData? attribute, string argumentName, bool defaultValue)
    {
        if (attribute is null) return defaultValue;
        foreach (var entry in attribute.NamedArguments)
        {
            if (entry.Key == argumentName && entry.Value.Value is bool boolValue)
            {
                return boolValue;
            }
        }
        return defaultValue;
    }

    /// <summary>
    /// Reads a non-whitespace named <see cref="string"/> property from <paramref name="attribute"/>.
    /// </summary>
    /// <param name="attribute">The attribute data to inspect, or <see langword="null"/>.</param>
    /// <param name="argumentName">The attribute property name.</param>
    /// <returns>The configured string value, or <see langword="null"/> if absent or whitespace.</returns>
    public static string? GetNamedStringArgument(AttributeData? attribute, string argumentName)
    {
        if (attribute is null) return null;
        foreach (var entry in attribute.NamedArguments)
        {
            if (entry.Key == argumentName
                && entry.Value.Value is string stringValue
                && !string.IsNullOrWhiteSpace(stringValue)
            )
                return stringValue;
        }
        return null;
    }

    /// <summary>
    /// Reads a named <c>string[]</c> property from <paramref name="attribute"/>
    /// into an ordinal <see cref="HashSet{T}"/>.
    /// </summary>
    /// <param name="attribute">The attribute data to inspect, or <see langword="null"/>.</param>
    /// <param name="argumentName">The attribute property name (such as <c>Include</c> or <c>Exclude</c>).</param>
    /// <returns>A non-empty set of configured names, or <see langword="null"/> when omitted or empty.</returns>
    public static HashSet<string>? GetNamedStringArrayArgument(AttributeData? attribute, string argumentName)
    {
        if (attribute is null) return null;
        foreach (var entry in attribute.NamedArguments)
        {
            if (entry.Key == argumentName && entry.Value.Kind == TypedConstantKind.Array && !entry.Value.IsNull)
            {
                var values = new HashSet<string>(StringComparer.Ordinal);
                foreach (var item in entry.Value.Values)
                {
                    if (item.Value is string stringValue && !string.IsNullOrWhiteSpace(stringValue))
                    {
                        values.Add(stringValue);
                    }
                }
                return values.Count > 0 ? values : null;
            }
        }
        return null;
    }

    /// <summary>
    /// Extracts polymorphic variant types declared via <c>[System.Text.Json.Serialization.JsonDerivedType]</c>
    /// on <paramref name="type"/>.
    /// </summary>
    /// <param name="type">The candidate base class or interface symbol.</param>
    /// <param name="derivedTypes">
    /// When this method returns <see langword="true"/>, contains the discovered derived type symbols.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if at least one <c>[JsonDerivedType]</c> attribute was found;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    public static bool TryExtractJsonDerivedTypes(INamedTypeSymbol type, out List<INamedTypeSymbol> derivedTypes)
    {
        derivedTypes = [];
        if (type.TypeKind is not (TypeKind.Class or TypeKind.Interface)) return false;
        if (type.IsStatic || type.IsUnboundGenericType) return false;

        foreach (var attribute in type.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() == WellKnownTypes.JsonDerivedTypeAttribute
                && attribute.ConstructorArguments.Length > 0
                && attribute.ConstructorArguments[0].Value is INamedTypeSymbol derivedType)
            {
                derivedTypes.Add(derivedType);
            }
        }

        return derivedTypes.Count > 0;
    }

    /// <summary>
    /// Parses the <c>&lt;summary&gt;</c> element from a symbol's XML documentation comment into normalized plain text
    /// suitable for emitting Swift DocC <c>///</c> comments.
    /// </summary>
    /// <param name="symbol">The Roslyn symbol whose XML documentation should be extracted.</param>
    /// <returns>The trimmed multi-line summary text, or <see langword="null"/> if absent or malformed.</returns>
    public static string? ExtractDocSummary(ISymbol symbol)
    {
        string? xml = symbol.GetDocumentationCommentXml();
        if (string.IsNullOrWhiteSpace(xml)) return null;

        try
        {
            var document = XElement.Parse(xml);
            var summaryElement = document.Element("summary");
            if (summaryElement is null) return null;

            var lines = summaryElement.Value
                .Replace("\r\n", "\n")
                .Split('\n')
                .Select(line => line.Trim())
                .Where(line => line.Length > 0);
            string text = string.Join("\n", lines);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Determines whether <paramref name="candidate"/> strictly derives from or implements <paramref name="target"/>.
    /// </summary>
    /// <param name="candidate">The candidate subtype symbol.</param>
    /// <param name="target">The target base class or interface symbol.</param>
    /// <returns>
    /// <see langword="true"/> if <paramref name="candidate"/> is assignable to <paramref name="target"/>;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    public static bool IsAssignableTo(INamedTypeSymbol candidate, INamedTypeSymbol target)
    {
        if (target.TypeKind == TypeKind.Interface)
        {
            return candidate.AllInterfaces.Any(iface =>
                SymbolEqualityComparer.Default.Equals(iface, target)
            );
        }

        for (
            var current = candidate.BaseType;
            current is not null && current.SpecialType == SpecialType.None;
            current = current.BaseType
        )
        {
            if (SymbolEqualityComparer.Default.Equals(current, target))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Computes the non-system base class inheritance depth of <paramref name="type"/>,
    /// used to order runtime <c>is</c> checks from most-derived to least-derived.
    /// </summary>
    /// <param name="type">The type symbol to measure.</param>
    /// <returns>The number of user-defined ancestor classes above <paramref name="type"/>.</returns>
    public static int GetClassDepth(INamedTypeSymbol type)
    {
        int depth = 0;
        for (
            var current = type.BaseType;
            current is not null && current.SpecialType == SpecialType.None;
            current = current.BaseType
        )
        {
            depth++;
        }
        return depth;
    }

    /// <summary>
    /// Validates a parameter's <see cref="RefKind"/> modifier, accepting by-value and <c>in</c> parameters
    /// while reporting <see cref="DiagnosticDescriptors.UnsupportedParameterModifier"/> (<c>DSW005</c>)
    /// for <c>ref</c>/<c>out</c>.
    /// </summary>
    /// <param name="parameter">The parameter symbol to validate.</param>
    /// <param name="contextName">Display name of the owning method or constructor for diagnostic formatting.</param>
    /// <param name="fallbackLocation">Fallback source location if the parameter symbol lacks one.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting unsupported modifiers.</param>
    /// <param name="isInParameter">
    /// Receives <see langword="true"/> when the parameter uses <c>in</c> or <c>ref readonly</c>.
    /// </param>
    /// <returns><see langword="true"/> if the modifier is supported; otherwise, <see langword="false"/>.</returns>
    public static bool TryValidateParameterModifier(
        IParameterSymbol parameter,
        string contextName,
        Location? fallbackLocation,
        DiagnosticCollector diagnostics,
        out bool isInParameter)
    {
        switch (parameter.RefKind)
        {
            case RefKind.None:
                isInParameter = false;
                return true;
            case RefKind.In:
            case RefKind.RefReadOnlyParameter:
                isInParameter = true;
                return true;
            default:
            {
                string modifier = parameter.RefKind == RefKind.Out ? "out" : "ref";
                diagnostics.Report(
                    DiagnosticDescriptors.UnsupportedParameterModifier,
                    parameter.Locations.FirstOrDefault() ?? fallbackLocation,
                    parameter.Name,
                    contextName,
                    modifier);
                isInParameter = false;
                return false;
            }
        }
    }

    /// <summary>
    /// Checks whether <paramref name="returnType"/> is <c>IAsyncEnumerable&lt;T&gt;</c>
    /// and extracts its yielded item type <c>T</c>.
    /// </summary>
    /// <param name="returnType">The method's declared return type symbol.</param>
    /// <param name="elementType">
    /// When this method returns <see langword="true"/>, contains the stream item type symbol.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if <paramref name="returnType"/> is an async stream; otherwise, <see langword="false"/>.
    /// </returns>
    public static bool TryUnwrapAsyncStreamReturnType(ITypeSymbol returnType, out ITypeSymbol? elementType)
    {
        if (returnType is INamedTypeSymbol namedType
            && namedType.OriginalDefinition.ToDisplayString() == WellKnownTypes.AsyncEnumerable
            && namedType.TypeArguments.Length == 1)
        {
            elementType = namedType.TypeArguments[0];
            return true;
        }

        elementType = null;
        return false;
    }

    /// <summary>
    /// Checks whether <paramref name="returnType"/> is <c>Task</c>, <c>Task&lt;T&gt;</c>,
    /// <c>ValueTask</c>, or <c>ValueTask&lt;T&gt;</c>
    /// and extracts its inner result type if generic.
    /// </summary>
    /// <param name="returnType">The method's declared return type symbol.</param>
    /// <param name="resultType">
    /// When this method returns <see langword="true"/>, contains the inner <c>TResult</c> symbol,
    /// or <see langword="null"/> for non-generic <c>Task</c>/<c>ValueTask</c>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if <paramref name="returnType"/> is a task-like async type;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    public static bool TryUnwrapAsyncReturnType(ITypeSymbol returnType, out ITypeSymbol? resultType)
        => TryUnwrapAsyncReturnType(returnType, out resultType, out _);

    /// <summary>
    /// Checks whether <paramref name="returnType"/> is <c>Task</c>, <c>Task&lt;T&gt;</c>,
    /// <c>ValueTask</c>, or <c>ValueTask&lt;T&gt;</c>, extracting its inner result type and whether it is a <c>ValueTask</c>.
    /// </summary>
    /// <param name="returnType">The method's declared return type symbol.</param>
    /// <param name="resultType">
    /// When this method returns <see langword="true"/>, contains the inner <c>TResult</c> symbol,
    /// or <see langword="null"/> for non-generic <c>Task</c>/<c>ValueTask</c>.
    /// </param>
    /// <param name="isValueTask">
    /// When this method returns <see langword="true"/>, receives <see langword="true"/> for
    /// <c>ValueTask</c>/<c>ValueTask&lt;T&gt;</c> and <see langword="false"/> for <c>Task</c>/<c>Task&lt;T&gt;</c>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if <paramref name="returnType"/> is a task-like async type;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    public static bool TryUnwrapAsyncReturnType(ITypeSymbol returnType, out ITypeSymbol? resultType, out bool isValueTask)
    {
        if (returnType is INamedTypeSymbol namedType)
        {
            string definitionName = namedType.OriginalDefinition.ToDisplayString();
            if (definitionName is WellKnownTypes.Task or WellKnownTypes.ValueTask)
            {
                resultType = null;
                isValueTask = definitionName == WellKnownTypes.ValueTask;
                return true;
            }

            if (definitionName is WellKnownTypes.GenericTask or WellKnownTypes.GenericValueTask
                && namedType.TypeArguments.Length == 1)
            {
                resultType = namedType.TypeArguments[0];
                isValueTask = definitionName == WellKnownTypes.GenericValueTask;
                return true;
            }
        }

        resultType = null;
        isValueTask = false;
        return false;
    }

    /// <summary>
    /// Attempts to map a primitive or well-known .NET built-in type (<see cref="decimal"/>, <see cref="DateTime"/>,
    /// <see cref="Guid"/>, <see cref="DateTimeOffset"/>, <see cref="TimeSpan"/>,
    /// <see cref="Uri"/>) to its <see cref="SwiftTypeKind"/>.
    /// </summary>
    /// <param name="type">The type symbol to classify.</param>
    /// <param name="allowVoid">Whether <c>void</c> should be accepted as <see cref="SwiftTypeKind.Void"/>.</param>
    /// <param name="kind">
    /// When this method returns <see langword="true"/>, contains the mapped <see cref="SwiftTypeKind"/>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if <paramref name="type"/> is a supported built-in type;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    public static bool TryMapBuiltInType(ITypeSymbol type, bool allowVoid, out SwiftTypeKind kind)
    {
        if (TryMapPrimitive(type, allowVoid, out kind))
        {
            return true;
        }

        if (type.SpecialType == SpecialType.System_Decimal)
        {
            kind = SwiftTypeKind.Decimal;
            return true;
        }

        if (type.SpecialType == SpecialType.System_DateTime)
        {
            kind = SwiftTypeKind.DateTime;
            return true;
        }

        if (type is INamedTypeSymbol namedType)
        {
            switch (namedType.ToDisplayString())
            {
                case "System.Guid":
                    kind = SwiftTypeKind.Guid;
                    return true;
                case "System.DateTimeOffset":
                    kind = SwiftTypeKind.DateTimeOffset;
                    return true;
                case "System.TimeSpan":
                    kind = SwiftTypeKind.TimeSpan;
                    return true;
                case "System.Uri":
                    kind = SwiftTypeKind.Uri;
                    return true;
            }
        }

        kind = SwiftTypeKind.Void;
        return false;
    }

    /// <summary>
    /// Attempts to map a C# primitive or <see cref="string"/> special type to its <see cref="SwiftTypeKind"/>.
    /// </summary>
    /// <param name="type">The type symbol to classify.</param>
    /// <param name="allowVoid">Whether <see cref="SpecialType.System_Void"/> is permitted.</param>
    /// <param name="kind">
    /// When this method returns <see langword="true"/>, contains the mapped <see cref="SwiftTypeKind"/>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if <paramref name="type"/> is a primitive or string;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    public static bool TryMapPrimitive(ITypeSymbol type, bool allowVoid, out SwiftTypeKind kind)
    {
        switch (type.SpecialType)
        {
            case SpecialType.System_Void when allowVoid:
                kind = SwiftTypeKind.Void;
                return true;
            case SpecialType.System_Boolean:
                kind = SwiftTypeKind.Bool;
                return true;
            case SpecialType.System_SByte:
                kind = SwiftTypeKind.Int8;
                return true;
            case SpecialType.System_Byte:
                kind = SwiftTypeKind.UInt8;
                return true;
            case SpecialType.System_Int16:
                kind = SwiftTypeKind.Int16;
                return true;
            case SpecialType.System_UInt16:
                kind = SwiftTypeKind.UInt16;
                return true;
            case SpecialType.System_Int32:
                kind = SwiftTypeKind.Int32;
                return true;
            case SpecialType.System_UInt32:
                kind = SwiftTypeKind.UInt32;
                return true;
            case SpecialType.System_Int64:
                kind = SwiftTypeKind.Int64;
                return true;
            case SpecialType.System_UInt64:
                kind = SwiftTypeKind.UInt64;
                return true;
            case SpecialType.System_Single:
                kind = SwiftTypeKind.Float;
                return true;
            case SpecialType.System_Double:
                kind = SwiftTypeKind.Double;
                return true;
            case SpecialType.System_String:
                kind = SwiftTypeKind.String;
                return true;
            default:
                kind = SwiftTypeKind.Void;
                return false;
        }
    }
}
