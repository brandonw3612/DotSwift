using System.Collections.Immutable;
using DotSwift.Generator.Diagnostics;
using DotSwift.Generator.Models;
using Microsoft.CodeAnalysis;

namespace DotSwift.Generator.Analysis;

/// <summary>
/// Resolves protocol refinement graphs for <c>[SwiftProtocol]</c> reverse interfaces, sorts them topologically,
/// validates all required interface members, and produces <see cref="ExportedCallbackInterface"/> descriptors.
/// </summary>
internal static class CallbackInterfaceAnalyzer
{
    /// <summary>
    /// Populates minimal exported ancestor <c>[SwiftProtocol]</c> protocols for every discovered spec.
    /// </summary>
    /// <param name="specs">All discovered reverse callback interface specifications.</param>
    /// <param name="specsByFullName">Lookup of specifications keyed by fully qualified C# interface name.</param>
    public static void ResolveHierarchy(
        IReadOnlyList<CallbackInterfaceSpec> specs,
        Dictionary<string, CallbackInterfaceSpec> specsByFullName)
    {
        foreach (var spec in specs)
        {
            var candidateInterfaces = new List<CallbackInterfaceSpec>();
            foreach (var iface in spec.TargetType.AllInterfaces)
            {
                string ifaceFullName = iface.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                if (specsByFullName.TryGetValue(ifaceFullName, out var ifaceSpec))
                {
                    candidateInterfaces.Add(ifaceSpec);
                }
            }

            // Keep only most-specific exported ancestor callback interfaces
            var minimalInterfaces = candidateInterfaces
                .Where(candidate => !candidateInterfaces.Any(other =>
                    other != candidate
                    && other.TargetType.AllInterfaces.Any(i =>
                        SymbolEqualityComparer.Default.Equals(i, candidate.TargetType))))
                .OrderBy(s => s.SwiftName, StringComparer.Ordinal)
                .ToList();

            foreach (var ifaceSpec in minimalInterfaces)
            {
                spec.ImplementedProtocolFullNames.Add(ifaceSpec.CSharpFullName);
                spec.ImplementedProtocolSwiftNames.Add(ifaceSpec.SwiftName);
            }
        }
    }

    /// <summary>
    /// Topologically orders <paramref name="specs"/> so refined ancestor callback protocols appear before child protocols.
    /// </summary>
    /// <param name="specs">The specifications to sort.</param>
    /// <param name="specsByFullName">Lookup of specifications keyed by fully qualified C# interface name.</param>
    /// <returns>A deterministically ordered list in topological dependency order.</returns>
    public static List<CallbackInterfaceSpec> TopologicalSort(
        IReadOnlyList<CallbackInterfaceSpec> specs,
        Dictionary<string, CallbackInterfaceSpec> specsByFullName)
    {
        var sorted = new List<CallbackInterfaceSpec>(specs.Count);
        var visited = new HashSet<string>(StringComparer.Ordinal);

        foreach (var spec in specs.OrderBy(s => s.SwiftName, StringComparer.Ordinal))
        {
            Visit(spec);
        }

        return sorted;

        void Visit(CallbackInterfaceSpec spec)
        {
            if (!visited.Add(spec.CSharpFullName)) return;

            foreach (string parentFullName in spec.ImplementedProtocolFullNames)
            {
                if (specsByFullName.TryGetValue(parentFullName, out var parentSpec))
                {
                    Visit(parentSpec);
                }
            }

            sorted.Add(spec);
        }
    }

    /// <summary>
    /// Extracts a complete <see cref="ExportedCallbackInterface"/> from <paramref name="spec"/>,
    /// validating every member that the generated C# proxy class must implement.
    /// </summary>
    /// <param name="spec">The callback interface specification to extract.</param>
    /// <param name="specsByFullName">Lookup of all discovered callback interface specifications.</param>
    /// <param name="extractedByFullName">Previously extracted ancestor callback interfaces (in topological order).</param>
    /// <param name="registry">The type registry used to resolve member signatures.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting validation errors.</param>
    /// <returns>The extracted <see cref="ExportedCallbackInterface"/>, or <see langword="null"/> if validation failed.</returns>
    public static ExportedCallbackInterface? ExtractCallbackInterface(
        CallbackInterfaceSpec spec,
        Dictionary<string, CallbackInterfaceSpec> specsByFullName,
        Dictionary<string, ExportedCallbackInterface> extractedByFullName,
        TypeRegistry registry,
        DiagnosticCollector diagnostics)
    {
        bool isDisposable = spec.TargetType.AllInterfaces.Any(i => i.ToDisplayString() == WellKnownTypes.Disposable);
        bool baseIsDisposable = spec.ImplementedProtocolFullNames.Any(parentFullName =>
            extractedByFullName.TryGetValue(parentFullName, out var parent) && parent.IsDisposable);

        // Build set of all interfaces covered by exported ancestor [SwiftProtocol] protocols
        var exportedAncestorInterfaces = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        foreach (string parentFullName in spec.ImplementedProtocolFullNames)
        {
            if (specsByFullName.TryGetValue(parentFullName, out var parentSpec))
            {
                exportedAncestorInterfaces.Add(parentSpec.TargetType);
                foreach (var ancestor in parentSpec.TargetType.AllInterfaces)
                {
                    exportedAncestorInterfaces.Add(ancestor);
                }
            }
        }

        // Collect all interfaces whose members must be implemented by the C# proxy class (most-specific first, deterministic)
        var interfacesToScan = new List<INamedTypeSymbol> { spec.TargetType };
        foreach (var iface in spec.TargetType.AllInterfaces
            .Where(i => i.ToDisplayString() != WellKnownTypes.Disposable)
            .OrderBy(i => i.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), StringComparer.Ordinal))
        {
            interfacesToScan.Add(iface);
        }

        var properties = new List<ExportedCallbackProperty>();
        var methods = new List<ExportedCallbackMethod>();
        var seenPropertyKeys = new HashSet<string>(StringComparer.Ordinal);
        var seenMethodKeys = new HashSet<string>(StringComparer.Ordinal);

        int nextSyncId = 0;
        int nextAsyncId = 0;
        bool hasErrors = false;

        foreach (var iface in interfacesToScan)
        {
            bool isInherited = exportedAncestorInterfaces.Contains(iface);
            string ifaceFullName = iface.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);

            // Check interface members; skip non-abstract default interface implementations (already provided by C#)
            foreach (var member in iface.GetMembers())
            {
                Location? memberLocation = SymbolMetadata.PickSourceLocation(member.Locations.FirstOrDefault(), spec.Location);

                if (member is IEventSymbol evt)
                {
                    if (!evt.IsAbstract) continue;
                    diagnostics.Report(
                        DiagnosticDescriptors.InvalidSwiftProtocol,
                        memberLocation,
                        spec.TargetType.Name,
                        $"event '{evt.Name}' is not supported on [SwiftProtocol] interfaces.");
                    hasErrors = true;
                    continue;
                }

                if (member.IsStatic && member.IsAbstract)
                {
                    diagnostics.Report(
                        DiagnosticDescriptors.InvalidSwiftProtocol,
                        memberLocation,
                        spec.TargetType.Name,
                        $"static abstract member '{member.Name}' is not supported on [SwiftProtocol] interfaces.");
                    hasErrors = true;
                    continue;
                }

                if (member.IsStatic)
                {
                    continue;
                }

                if (member is IPropertySymbol property)
                {
                    bool hasAbstractGetter = property.GetMethod is { IsAbstract: true };
                    bool hasAbstractSetter = property.SetMethod is { IsAbstract: true };
                    if (!hasAbstractGetter && !hasAbstractSetter) continue;

                    if (property.IsIndexer)
                    {
                        diagnostics.Report(
                            DiagnosticDescriptors.InvalidSwiftProtocol,
                            memberLocation,
                            spec.TargetType.Name,
                            "indexer properties are not supported on [SwiftProtocol] interfaces.");
                        hasErrors = true;
                        continue;
                    }

                    string propKey = $"{ifaceFullName}::{property.Name}";
                    if (!seenPropertyKeys.Add(propKey)) continue;

                    bool hasGetter = hasAbstractGetter;
                    bool hasSetter = hasAbstractSetter;

                    // Getter returns Swift -> C# (must be constructible in C#);
                    // Setter passes C# -> Swift (does not need to be constructible, and callbacks not allowed in ToSwift).
                    TypeRef propType;
                    if (hasGetter)
                    {
                        if (!registry.TryResolve(
                            property.Type,
                            allowVoid: false,
                            requireConstructible: true,
                            memberLocation,
                            $"{iface.Name}.{property.Name}",
                            out propType))
                        {
                            hasErrors = true;
                            continue;
                        }
                    }
                    else
                    {
                        if (!registry.TryResolve(
                            property.Type,
                            allowVoid: false,
                            requireConstructible: false,
                            memberLocation,
                            $"{iface.Name}.{property.Name}",
                            out propType))
                        {
                            hasErrors = true;
                            continue;
                        }
                    }

                    // If both getter and setter exist, also validate that the property type is valid in ToSwift direction
                    if (hasGetter && hasSetter)
                    {
                        if (!registry.TryResolve(
                            property.Type,
                            allowVoid: false,
                            requireConstructible: false,
                            memberLocation,
                            $"{iface.Name}.{property.Name}",
                            out _))
                        {
                            hasErrors = true;
                            continue;
                        }
                    }

                    int? getterId = hasGetter ? nextSyncId++ : null;
                    int? setterId = hasSetter ? nextSyncId++ : null;
                    string swiftPropName = SwiftNaming.ToLowerCamelCase(property.Name);

                    properties.Add(new ExportedCallbackProperty(
                        property.Name,
                        swiftPropName,
                        ifaceFullName,
                        propType,
                        SymbolMetadata.FormatExactCSharpType(property.Type),
                        getterId,
                        setterId,
                        isInherited,
                        SymbolMetadata.ExtractDocSummary(property)));
                }
                else if (member is IMethodSymbol method && method.MethodKind == MethodKind.Ordinary)
                {
                    if (!method.IsAbstract) continue;

                    if (method.IsGenericMethod)
                    {
                        diagnostics.Report(
                            DiagnosticDescriptors.InvalidSwiftProtocol,
                            memberLocation,
                            spec.TargetType.Name,
                            $"generic method '{method.Name}' is not supported on [SwiftProtocol] interfaces.");
                        hasErrors = true;
                        continue;
                    }

                    string methodKey = $"{ifaceFullName}::{SwiftNaming.BuildMethodSignatureKey(method)}";
                    if (!seenMethodKeys.Add(methodKey)) continue;

                    Location? methodLocation = memberLocation;

                    if (SymbolMetadata.TryUnwrapAsyncStreamReturnType(method.ReturnType, out _))
                    {
                        diagnostics.Report(
                            DiagnosticDescriptors.InvalidSwiftProtocol,
                            methodLocation,
                            spec.TargetType.Name,
                            $"async stream method '{method.Name}' returning IAsyncEnumerable<T> is not supported on [SwiftProtocol] interfaces.");
                        hasErrors = true;
                        continue;
                    }

                    bool isAsync = SymbolMetadata.TryUnwrapAsyncReturnType(
                        method.ReturnType,
                        out ITypeSymbol? unwrappedAsyncReturn,
                        out bool isValueTask);

                    // Return value flows Swift -> C# (FromSwift => requireConstructible: true)
                    TypeRef returnType;
                    if (isAsync && unwrappedAsyncReturn is null)
                    {
                        returnType = new TypeRef(SwiftTypeKind.Void, "void", isValueType: true);
                    }
                    else if (!registry.TryResolve(
                        isAsync ? unwrappedAsyncReturn! : method.ReturnType,
                        allowVoid: true,
                        requireConstructible: true,
                        methodLocation,
                        $"{iface.Name}.{method.Name}",
                        out returnType))
                    {
                        hasErrors = true;
                        continue;
                    }

                    // Parameters flow C# -> Swift (ToSwift => requireConstructible: false)
                    var paramBuilder = ImmutableArray.CreateBuilder<ExportedCallbackParameter>(method.Parameters.Length);
                    bool paramsOk = true;
                    foreach (var parameter in method.Parameters)
                    {
                        Location? paramLocation = SymbolMetadata.PickSourceLocation(parameter.Locations.FirstOrDefault(), methodLocation);
                        if (!SymbolMetadata.TryValidateParameterModifier(
                            parameter,
                            $"{iface.Name}.{method.Name}",
                            methodLocation,
                            diagnostics,
                            out bool isInParameter))
                        {
                            paramsOk = false;
                            break;
                        }

                        if (parameter.Type.ToDisplayString() == WellKnownTypes.CancellationToken)
                        {
                            if (!isAsync)
                            {
                                diagnostics.Report(
                                    DiagnosticDescriptors.UnsupportedType,
                                    paramLocation,
                                    parameter.Type.ToDisplayString(),
                                    $"{iface.Name}.{method.Name}.{parameter.Name}");
                                paramsOk = false;
                                break;
                            }

                            paramBuilder.Add(new ExportedCallbackParameter(
                                parameter.Name,
                                new TypeRef(
                                    SwiftTypeKind.CancellationToken,
                                    $"global::{WellKnownTypes.CancellationToken}",
                                    isValueType: true),
                                SymbolMetadata.FormatExactCSharpType(parameter.Type),
                                isInParameter));
                            continue;
                        }

                        if (!registry.TryResolve(
                            parameter.Type,
                            allowVoid: false,
                            requireConstructible: false,
                            paramLocation,
                            $"{iface.Name}.{method.Name}.{parameter.Name}",
                            out var paramType))
                        {
                            paramsOk = false;
                            break;
                        }

                        paramBuilder.Add(new ExportedCallbackParameter(
                            parameter.Name,
                            paramType,
                            SymbolMetadata.FormatExactCSharpType(parameter.Type),
                            isInParameter));
                    }

                    if (!paramsOk)
                    {
                        hasErrors = true;
                        continue;
                    }

                    int methodId = isAsync ? nextAsyncId++ : nextSyncId++;
                    string swiftMethodName = SwiftNaming.ToLowerCamelCase(method.Name);

                    methods.Add(new ExportedCallbackMethod(
                        methodId,
                        method.Name,
                        swiftMethodName,
                        ifaceFullName,
                        isAsync,
                        isValueTask,
                        isInherited,
                        returnType,
                        SymbolMetadata.FormatExactCSharpType(method.ReturnType),
                        paramBuilder.ToImmutable(),
                        SymbolMetadata.ExtractDocSummary(method)));
                }
            }
        }

        if (hasErrors)
        {
            return null;
        }

        // Normalize async method names (strip trailing "Async" if no collision)
        var normalizedMethods = NormalizeAsyncCallbackMethodNames(methods, spec.ImplementedProtocolFullNames, extractedByFullName);

        int? disposeMethodId = isDisposable ? nextSyncId++ : null;
        string proxyClassName = $"__SwiftCallbackProxy_{SwiftNaming.SanitizeIdentifier(spec.SwiftName)}";

        return new ExportedCallbackInterface(
            spec.CSharpFullName,
            spec.SwiftName,
            proxyClassName,
            spec.ImplementedProtocolSwiftNames.ToEquatableArray(),
            isDisposable,
            baseIsDisposable,
            disposeMethodId,
            properties.ToEquatableArray(),
            normalizedMethods.ToEquatableArray(),
            SymbolMetadata.ExtractDocSummary(spec.TargetType));
    }

    private static List<ExportedCallbackMethod> NormalizeAsyncCallbackMethodNames(
        List<ExportedCallbackMethod> methods,
        List<string> implementedProtocolFullNames,
        Dictionary<string, ExportedCallbackInterface> extractedByFullName)
    {
        // First map inherited methods to the exact SwiftName already chosen by their ancestor protocol
        var inheritedSwiftNames = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string parentFullName in implementedProtocolFullNames)
        {
            if (!extractedByFullName.TryGetValue(parentFullName, out var parent)) continue;
            foreach (var pm in parent.Methods)
            {
                string key = BuildCallbackMethodKey(pm);
                inheritedSwiftNames[key] = pm.SwiftName;
            }
        }

        var usedNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var m in methods)
        {
            string key = BuildCallbackMethodKey(m);
            if (m.IsInherited && inheritedSwiftNames.TryGetValue(key, out string? ancestorName))
            {
                usedNames.Add(ancestorName);
            }
            else
            {
                usedNames.Add(m.SwiftName);
            }
        }

        var result = new List<ExportedCallbackMethod>(methods.Count);
        foreach (var m in methods)
        {
            string key = BuildCallbackMethodKey(m);
            string finalName = m.SwiftName;

            if (m.IsInherited && inheritedSwiftNames.TryGetValue(key, out string? ancestorName))
            {
                finalName = ancestorName;
            }
            else if (m.IsAsync && finalName.EndsWith("Async", StringComparison.Ordinal) && finalName.Length > 5)
            {
                string stripped = finalName.Substring(0, finalName.Length - 5);
                if (!usedNames.Contains(stripped))
                {
                    usedNames.Remove(finalName);
                    usedNames.Add(stripped);
                    finalName = stripped;
                }
            }

            result.Add(finalName == m.SwiftName
                ? m
                : new ExportedCallbackMethod(
                    m.MethodId,
                    m.CSharpName,
                    finalName,
                    m.DeclaringInterfaceFullName,
                    m.IsAsync,
                    m.IsValueTask,
                    m.IsInherited,
                    m.ReturnType,
                    m.ExactCSharpReturnType,
                    m.Parameters,
                    m.DocComment));
        }

        return result;
    }

    private static string BuildCallbackMethodKey(ExportedCallbackMethod method)
        => $"{method.DeclaringInterfaceFullName}::{method.CSharpName}({string.Join(",", method.Parameters.Select(p => p.ExactCSharpType))})";
}
