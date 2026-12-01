using System.Collections.Immutable;
using DotSwift.Generator.Diagnostics;
using DotSwift.Generator.Models;
using Microsoft.CodeAnalysis;

namespace DotSwift.Generator.Analysis;

/// <summary>
/// Extracts and validates exported static methods, object member methods, and constructor parameter lists
/// from Roslyn <see cref="IMethodSymbol"/> declarations.
/// </summary>
internal static class MethodExtractor
{
    /// <summary>
    /// Extracts all eligible public static methods from the target type specified by a <c>[SwiftStatic]</c> attribute,
    /// applying optional <c>Include</c>, <c>Exclude</c>, and <c>[SwiftIgnore]</c> filters.
    /// </summary>
    /// <param name="attribute">The <c>[SwiftStatic]</c> attribute data.</param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="registry">The type registry used to resolve parameter and return types.</param>
    /// <param name="methods">The output list receiving extracted methods.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry points for overload disambiguation.</param>
    /// <param name="processedMethodSymbols">Set of already processed method symbols to avoid duplicate exports.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting extraction errors.</param>
    public static void ExtractSwiftStaticAttribute(
        AttributeData attribute,
        string symbolPrefix,
        TypeRegistry registry,
        List<ExportedMethod> methods,
        HashSet<string> usedEntryPoints,
        HashSet<ISymbol> processedMethodSymbols,
        DiagnosticCollector diagnostics
    )
    {
        if (attribute.ConstructorArguments.Length == 0
            || attribute.ConstructorArguments[0].Value is not INamedTypeSymbol targetType)
            return;

        string? typeSwiftName = SymbolMetadata.GetNamedStringArgument(attribute, "Name");
        HashSet<string>? includedNames = SymbolMetadata.GetNamedStringArrayArgument(attribute, "Include");
        HashSet<string>? excludedNames = SymbolMetadata.GetNamedStringArrayArgument(attribute, "Exclude");

        foreach (var member in targetType.GetMembers().OfType<IMethodSymbol>())
        {
            if (member.MethodKind != MethodKind.Ordinary) continue;
            if (member.DeclaredAccessibility != Accessibility.Public || !member.IsStatic || member.IsAbstract) continue;
            if (SymbolMetadata.HasIgnoreAttribute(member)) continue;
            if (includedNames is not null && !includedNames.Contains(member.Name)) continue;
            if (excludedNames is not null && excludedNames.Contains(member.Name)) continue;
            if (!processedMethodSymbols.Add(member)) continue;

            var methodAttribute = SymbolMetadata.GetSwiftExportAttribute(member);
            ExtractStaticMethod(
                member,
                methodAttribute,
                typeSwiftName,
                symbolPrefix,
                registry,
                methods,
                usedEntryPoints,
                diagnostics
            );
        }
    }

    /// <summary>
    /// Validates and extracts a top-level static method marked with <c>[SwiftExport]</c> or discovered via <c>[SwiftStatic]</c>.
    /// Reports <see cref="DiagnosticDescriptors.MustBePublicStatic"/> (<c>DSW002</c>) if the method is not public and static.
    /// </summary>
    /// <param name="method">The Roslyn method symbol to extract.</param>
    /// <param name="methodAttribute">Optional <c>[SwiftExport]</c> attribute directly on <paramref name="method"/>.</param>
    /// <param name="typeSwiftNameOverride">Optional Swift container name overriding the declaring type's default Swift name.</param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="registry">The type registry used to resolve types.</param>
    /// <param name="methods">The output list receiving the extracted <see cref="ExportedMethod"/>.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry points.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting extraction errors.</param>
    public static void ExtractStaticMethod(
        IMethodSymbol method,
        AttributeData? methodAttribute,
        string? typeSwiftNameOverride,
        string symbolPrefix,
        TypeRegistry registry,
        List<ExportedMethod> methods,
        HashSet<string> usedEntryPoints,
        DiagnosticCollector diagnostics
    )
    {
        if (method.DeclaredAccessibility != Accessibility.Public || !method.IsStatic)
        {
            diagnostics.Report(
                DiagnosticDescriptors.MustBePublicStatic,
                method.Locations.FirstOrDefault(),
                method.Name);
            return;
        }

        string typeSwiftName = !string.IsNullOrWhiteSpace(typeSwiftNameOverride)
            ? typeSwiftNameOverride!
            : SymbolMetadata.GetTypeSwiftName(method.ContainingType);

        ExtractMethodCore(
            method,
            methodAttribute,
            typeSwiftName,
            returnContextName: method.Name,
            symbolPrefix,
            registry,
            methods,
            usedEntryPoints,
            diagnostics
        );
    }

    /// <summary>
    /// Extracts an instance or static member method belonging to an exported stateful object or protocol.
    /// </summary>
    /// <param name="method">The Roslyn method symbol to extract.</param>
    /// <param name="methodAttribute">Optional <c>[SwiftExport]</c> attribute on <paramref name="method"/>.</param>
    /// <param name="objectSwiftName">The Swift name of the owning stateful object or protocol.</param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="registry">The type registry used to resolve types.</param>
    /// <param name="methods">The output list receiving the extracted <see cref="ExportedMethod"/>.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry points.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting extraction errors.</param>
    public static void ExtractObjectMemberMethod(
        IMethodSymbol method,
        AttributeData? methodAttribute,
        string objectSwiftName,
        string symbolPrefix,
        TypeRegistry registry,
        List<ExportedMethod> methods,
        HashSet<string> usedEntryPoints,
        DiagnosticCollector diagnostics
    )
    {
        ExtractMethodCore(
            method,
            methodAttribute,
            objectSwiftName,
            returnContextName: $"{method.ContainingType.Name}.{method.Name}",
            symbolPrefix,
            registry,
            methods,
            usedEntryPoints,
            diagnostics);
    }

    /// <summary>
    /// Validates and resolves all parameters of a method or constructor, including <c>in</c> modifiers,
    /// <c>CancellationToken</c> bridging, input DTO constructibility checks, and Swift default values.
    /// </summary>
    /// <param name="parameters">The Roslyn parameter symbols to resolve.</param>
    /// <param name="ownerContextName">Display name of the owning member for modifier diagnostics.</param>
    /// <param name="parameterContextPrefix">Prefix combined with each parameter name for unsupported-type diagnostics.</param>
    /// <param name="fallbackLocation">Fallback source location used when a parameter symbol has no location.</param>
    /// <param name="registry">The type registry used to resolve parameter types.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting extraction errors.</param>
    /// <param name="exportedParameters">When this method returns <see langword="true"/>, contains the resolved parameter descriptors.</param>
    /// <returns><see langword="true"/> if every parameter was validated and resolved; otherwise, <see langword="false"/>.</returns>
    public static bool TryExtractParameters(
        ImmutableArray<IParameterSymbol> parameters,
        string ownerContextName,
        string parameterContextPrefix,
        Location? fallbackLocation,
        TypeRegistry registry,
        DiagnosticCollector diagnostics,
        out EquatableArray<ExportedParameter> exportedParameters
    )
    {
        var builder = ImmutableArray.CreateBuilder<ExportedParameter>(parameters.Length);
        foreach (var parameter in parameters)
        {
            if (!SymbolMetadata.TryValidateParameterModifier(
                parameter, ownerContextName, fallbackLocation, diagnostics,
                out bool isInParameter
            ))
            {
                exportedParameters = EquatableArray<ExportedParameter>.Empty;
                return false;
            }

            if (parameter.Type.ToDisplayString() == WellKnownTypes.CancellationToken)
            {
                builder.Add(new ExportedParameter(
                    parameter.Name,
                    new TypeRef(
                        SwiftTypeKind.CancellationToken,
                        $"global::{WellKnownTypes.CancellationToken}",
                        isValueType: true
                    ),
                    isInParameter: isInParameter)
                );
                continue;
            }

            if (!registry.TryResolve(
                parameter.Type,
                allowVoid: false,
                requireConstructible: true,
                parameter.Locations.FirstOrDefault() ?? fallbackLocation,
                $"{parameterContextPrefix}.{parameter.Name}",
                out var parameterType
            ))
            {
                exportedParameters = EquatableArray<ExportedParameter>.Empty;
                return false;
            }

            builder.Add(new ExportedParameter(
                parameter.Name,
                parameterType,
                SwiftNaming.FormatSwiftDefaultValue(parameter, parameterType),
                isInParameter: isInParameter)
            );
        }

        exportedParameters = builder.ToImmutable();
        return true;
    }

    /// <summary>
    /// Shared implementation that unwraps async/stream return types, resolves parameters, allocates a unique
    /// C ABI entry point, and appends the resulting <see cref="ExportedMethod"/>.
    /// </summary>
    /// <param name="method">The Roslyn method symbol.</param>
    /// <param name="methodAttribute">Optional <c>[SwiftExport]</c> attribute on <paramref name="method"/>.</param>
    /// <param name="containingTypeSwiftName">The Swift namespace or object name owning this method.</param>
    /// <param name="returnContextName">Display name reported if the return type is unsupported.</param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="registry">The type registry used for type resolution.</param>
    /// <param name="methods">The output list receiving the extracted method.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry points.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting extraction errors.</param>
    private static void ExtractMethodCore(
        IMethodSymbol method,
        AttributeData? methodAttribute,
        string containingTypeSwiftName,
        string returnContextName,
        string symbolPrefix,
        TypeRegistry registry,
        List<ExportedMethod> methods,
        HashSet<string> usedEntryPoints,
        DiagnosticCollector diagnostics
    )
    {
        Location? methodLocation = method.Locations.FirstOrDefault();
        bool isStream = SymbolMetadata.TryUnwrapAsyncStreamReturnType(
            method.ReturnType,
            out ITypeSymbol? streamItemType
        );
        ITypeSymbol? unwrappedAsyncReturnType = null;
        bool isAsync = !isStream
                       && SymbolMetadata.TryUnwrapAsyncReturnType(method.ReturnType, out unwrappedAsyncReturnType);

        TypeRef returnType;
        if (isStream)
        {
            if (!registry.TryResolve(
                streamItemType!,
                allowVoid: false,
                requireConstructible: false,
                methodLocation,
                returnContextName,
                out returnType
            ))
                return;
        }
        else if (isAsync && unwrappedAsyncReturnType is null)
        {
            returnType = new TypeRef(SwiftTypeKind.Void, "void", isValueType: true);
        }
        else if (!registry.TryResolve(
            isAsync ? unwrappedAsyncReturnType! : method.ReturnType,
            allowVoid: true,
            requireConstructible: false,
            methodLocation,
            returnContextName,
            out returnType
        ))
            return;

        if (!TryExtractParameters(
            method.Parameters,
            ownerContextName: $"{method.ContainingType.Name}.{method.Name}",
            parameterContextPrefix: method.Name,
            fallbackLocation: methodLocation,
            registry,
            diagnostics,
            out var exportedParameters
        ))
            return;

        string containingTypeFullName = method.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string? explicitSwiftName = SymbolMetadata.GetNamedStringArgument(methodAttribute, "Name");
        string swiftMethodName = explicitSwiftName ?? SwiftNaming.ToLowerCamelCase(method.Name);
        bool noThrow = !isAsync
                       && !isStream
                       && SymbolMetadata.GetNamedBoolArgument(methodAttribute, "NoThrow", defaultValue: false);
        string? explicitEntryPoint = SymbolMetadata.GetNamedStringArgument(methodAttribute, "EntryPoint");
        string baseEntryPoint = !string.IsNullOrEmpty(explicitEntryPoint)
            ? explicitEntryPoint!
            : $"{symbolPrefix}_{SwiftNaming.ToSnakeCase(containingTypeSwiftName)}" +
              $"_{SwiftNaming.ToSnakeCase(method.Name)}";

        string entryPoint = SwiftNaming.AllocateUniqueEntryPoint(baseEntryPoint, usedEntryPoints);

        methods.Add(new ExportedMethod(
            containingTypeFullName,
            containingTypeSwiftName,
            method.Name,
            swiftMethodName,
            entryPoint,
            isAsync,
            isStream,
            noThrow,
            returnType,
            exportedParameters,
            SymbolMetadata.ExtractDocSummary(method)
        ));
    }
}
