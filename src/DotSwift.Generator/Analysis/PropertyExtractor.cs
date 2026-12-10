using DotSwift.Generator.Diagnostics;
using DotSwift.Generator.Models;
using Microsoft.CodeAnalysis;

namespace DotSwift.Generator.Analysis;

/// <summary>
/// Extracts and validates exported public static properties from <c>[SwiftStatic]</c>, <c>[SwiftExport]</c>,
/// and <c>[SwiftObject]</c> types.
/// </summary>
internal static class PropertyExtractor
{
    /// <summary>
    /// Extracts all eligible public static properties from the target type specified by a <c>[SwiftStatic]</c> attribute,
    /// applying optional <c>Include</c>, <c>Exclude</c>, and <c>[SwiftIgnore]</c> filters.
    /// </summary>
    /// <param name="attribute">The <c>[SwiftStatic]</c> attribute data.</param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="registry">The type registry used to resolve property types.</param>
    /// <param name="properties">The output list receiving extracted static properties.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry points to prevent collisions.</param>
    /// <param name="processedPropertySymbols">Set of already processed property symbols to avoid duplicate exports.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting extraction errors.</param>
    public static void ExtractSwiftStaticAttribute(
        AttributeData attribute,
        string symbolPrefix,
        TypeRegistry registry,
        List<ExportedStaticProperty> properties,
        HashSet<string> usedEntryPoints,
        HashSet<ISymbol> processedPropertySymbols,
        DiagnosticCollector diagnostics)
    {
        if (attribute.ConstructorArguments.Length == 0
            || attribute.ConstructorArguments[0].Value is not INamedTypeSymbol targetType)
            return;

        string? typeSwiftName = SymbolMetadata.GetNamedStringArgument(attribute, "Name");
        HashSet<string>? includedNames = SymbolMetadata.GetNamedStringArrayArgument(attribute, "Include");
        HashSet<string>? excludedNames = SymbolMetadata.GetNamedStringArrayArgument(attribute, "Exclude");

        foreach (var property in targetType.GetMembers().OfType<IPropertySymbol>())
        {
            if (!property.IsStatic || property.IsAbstract || property.IsIndexer) continue;
            if (property.DeclaredAccessibility != Accessibility.Public) continue;
            if (!HasPublicGetter(property) && !HasPublicSetter(property)) continue;
            if (SymbolMetadata.HasIgnoreAttribute(property)) continue;
            if (includedNames is not null && !includedNames.Contains(property.Name)) continue;
            if (excludedNames is not null && excludedNames.Contains(property.Name)) continue;
            if (!processedPropertySymbols.Add(property)) continue;

            var propertyAttribute = SymbolMetadata.GetSwiftExportAttribute(property);
            ExtractStaticProperty(
                property,
                propertyAttribute,
                typeSwiftName,
                symbolPrefix,
                registry,
                properties,
                usedEntryPoints,
                diagnostics);
        }
    }

    /// <summary>
    /// Validates and extracts a top-level static property marked with <c>[SwiftExport]</c> or discovered via <c>[SwiftStatic]</c>.
    /// Reports <see cref="DiagnosticDescriptors.MustBePublicStatic"/> (<c>DSW002</c>) if the property is not public and static.
    /// </summary>
    /// <param name="property">The Roslyn property symbol to extract.</param>
    /// <param name="propertyAttribute">Optional <c>[SwiftExport]</c> attribute directly on <paramref name="property"/>.</param>
    /// <param name="typeSwiftNameOverride">Optional Swift container name overriding the declaring type's default Swift name.</param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="registry">The type registry used to resolve types.</param>
    /// <param name="properties">The output list receiving the extracted <see cref="ExportedStaticProperty"/>.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry points.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting extraction errors.</param>
    public static void ExtractStaticProperty(
        IPropertySymbol property,
        AttributeData? propertyAttribute,
        string? typeSwiftNameOverride,
        string symbolPrefix,
        TypeRegistry registry,
        List<ExportedStaticProperty> properties,
        HashSet<string> usedEntryPoints,
        DiagnosticCollector diagnostics)
    {
        if (property.DeclaredAccessibility != Accessibility.Public
            || !property.IsStatic
            || property.IsAbstract
            || property.IsIndexer
            || (!HasPublicGetter(property) && !HasPublicSetter(property)))
        {
            diagnostics.Report(
                DiagnosticDescriptors.MustBePublicStatic,
                property.Locations.FirstOrDefault(),
                property.Name);
            return;
        }

        string typeSwiftName = !string.IsNullOrWhiteSpace(typeSwiftNameOverride)
            ? typeSwiftNameOverride!
            : SymbolMetadata.GetTypeSwiftName(property.ContainingType);

        ExtractStaticPropertyCore(
            property,
            propertyAttribute,
            typeSwiftName,
            symbolPrefix,
            registry,
            properties,
            usedEntryPoints);
    }

    /// <summary>
    /// Extracts a concrete public static property declared directly on a <c>[SwiftObject]</c> class or abstract class.
    /// </summary>
    /// <param name="property">The Roslyn property symbol to extract.</param>
    /// <param name="propertyAttribute">Optional <c>[SwiftExport]</c> attribute on <paramref name="property"/>.</param>
    /// <param name="objectSwiftName">The Swift name of the owning stateful object class.</param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="registry">The type registry used to resolve types.</param>
    /// <param name="properties">The output list receiving the extracted <see cref="ExportedStaticProperty"/>.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry points.</param>
    public static void ExtractObjectStaticProperty(
        IPropertySymbol property,
        AttributeData? propertyAttribute,
        string objectSwiftName,
        string symbolPrefix,
        TypeRegistry registry,
        List<ExportedStaticProperty> properties,
        HashSet<string> usedEntryPoints)
    {
        ExtractStaticPropertyCore(
            property,
            propertyAttribute,
            objectSwiftName,
            symbolPrefix,
            registry,
            properties,
            usedEntryPoints);
    }

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="property"/> declares a publicly accessible getter.
    /// </summary>
    public static bool HasPublicGetter(IPropertySymbol property)
        => property.GetMethod is { DeclaredAccessibility: Accessibility.Public };

    /// <summary>
    /// Returns <see langword="true"/> if <paramref name="property"/> declares a publicly accessible mutable setter.
    /// </summary>
    public static bool HasPublicSetter(IPropertySymbol property)
        => property.SetMethod is { DeclaredAccessibility: Accessibility.Public, IsInitOnly: false };

    /// <summary>
    /// Returns the deterministic ordinal sort key for an <see cref="ExportedStaticProperty"/>.
    /// </summary>
    public static string GetSortKey(ExportedStaticProperty property)
        => property.GetterEntryPoint ?? property.SetterEntryPoint ?? property.SwiftName;

    private static void ExtractStaticPropertyCore(
        IPropertySymbol property,
        AttributeData? propertyAttribute,
        string containingTypeSwiftName,
        string symbolPrefix,
        TypeRegistry registry,
        List<ExportedStaticProperty> properties,
        HashSet<string> usedEntryPoints)
    {
        bool hasPublicGetter = HasPublicGetter(property);
        bool hasPublicSetter = HasPublicSetter(property);
        if (!hasPublicGetter && !hasPublicSetter) return;

        Location? propertyLocation = property.Locations.FirstOrDefault();
        string contextName = $"{property.ContainingType.Name}.{property.Name}";

        if (!registry.TryResolve(
            property.Type,
            allowVoid: false,
            requireConstructible: hasPublicSetter,
            propertyLocation,
            contextName,
            out var propertyType))
            return;

        if (hasPublicGetter && hasPublicSetter)
        {
            if (!registry.TryResolve(
                property.Type,
                allowVoid: false,
                requireConstructible: false,
                propertyLocation,
                contextName,
                out _))
                return;
        }

        string containingTypeFullName = property.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string? explicitSwiftName = SymbolMetadata.GetNamedStringArgument(propertyAttribute, "Name");
        string swiftName = explicitSwiftName ?? SwiftNaming.ToLowerCamelCase(property.Name);
        bool noThrow = SymbolMetadata.GetNamedBoolArgument(propertyAttribute, "NoThrow", defaultValue: false);

        string typeSnakeName = SwiftNaming.ToSnakeCase(containingTypeSwiftName);
        string propSnakeName = SwiftNaming.ToSnakeCase(property.Name);
        string? explicitEntryPoint = SymbolMetadata.GetNamedStringArgument(propertyAttribute, "EntryPoint");

        string? getterEntryPoint = null;
        if (hasPublicGetter)
        {
            string baseGetter = !string.IsNullOrEmpty(explicitEntryPoint)
                ? (hasPublicSetter ? $"{explicitEntryPoint}_get" : explicitEntryPoint!)
                : $"{symbolPrefix}_{typeSnakeName}_get_{propSnakeName}";
            getterEntryPoint = SwiftNaming.AllocateUniqueEntryPoint(baseGetter, usedEntryPoints);
        }

        string? setterEntryPoint = null;
        if (hasPublicSetter)
        {
            string baseSetter = !string.IsNullOrEmpty(explicitEntryPoint)
                ? (hasPublicGetter ? $"{explicitEntryPoint}_set" : explicitEntryPoint!)
                : $"{symbolPrefix}_{typeSnakeName}_set_{propSnakeName}";
            setterEntryPoint = SwiftNaming.AllocateUniqueEntryPoint(baseSetter, usedEntryPoints);
        }

        properties.Add(new ExportedStaticProperty(
            containingTypeFullName,
            containingTypeSwiftName,
            property.Name,
            swiftName,
            propertyType,
            getterEntryPoint,
            setterEntryPoint,
            noThrow,
            SymbolMetadata.ExtractDocSummary(property)));
    }
}
