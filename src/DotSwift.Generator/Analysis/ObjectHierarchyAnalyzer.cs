using System.Collections.Immutable;
using DotSwift.Generator.Diagnostics;
using DotSwift.Generator.Models;
using Microsoft.CodeAnalysis;

namespace DotSwift.Generator.Analysis;

/// <summary>
/// Resolves inheritance and protocol conformance graphs for <c>[SwiftObject]</c> types, sorts them topologically
/// (interfaces and base classes before derived types), and extracts deduplicated constructors, properties, methods, and events.
/// </summary>
internal static class ObjectHierarchyAnalyzer
{
    /// <summary>
    /// Populates direct exported base classes, minimal conformed protocols, and runtime subtype dispatch tables
    /// across all discovered <paramref name="objectSpecs"/>.
    /// </summary>
    /// <param name="objectSpecs">All discovered stateful object specifications.</param>
    /// <param name="specsByFullName">Lookup of specifications keyed by fully qualified C# type name.</param>
    public static void ResolveHierarchy(
        IReadOnlyList<ObjectSpec> objectSpecs,
        Dictionary<string, ObjectSpec> specsByFullName
    )
    {
        // 1. Direct exported base class and minimal exported protocols
        foreach (var spec in objectSpecs)
        {
            ObjectSpec? baseSpec = null;
            if (!spec.IsInterface)
            {
                for (var baseType = spec.TargetType.BaseType;
                     baseType is not null && baseType.SpecialType == SpecialType.None;
                     baseType = baseType.BaseType)
                {
                    string baseFullName = baseType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                    if (specsByFullName.TryGetValue(baseFullName, out var foundBase)
                        && !foundBase.IsInterface
                    )
                    {
                        baseSpec = foundBase;
                        spec.BaseObjectFullName = foundBase.CSharpFullName;
                        spec.BaseObjectSwiftName = foundBase.SwiftName;
                        foundBase.HasExportedSubtypes = true;
                        break;
                    }
                }
            }

            var baseInterfaces = baseSpec is not null
                ? new HashSet<INamedTypeSymbol>(baseSpec.TargetType.AllInterfaces, SymbolEqualityComparer.Default)
                : null;

            var candidateInterfaces = new List<ObjectSpec>();
            foreach (var iface in spec.TargetType.AllInterfaces)
            {
                if (baseInterfaces is not null && baseInterfaces.Contains(iface)) continue;
                string ifaceFullName = iface.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                if (specsByFullName.TryGetValue(ifaceFullName, out var ifaceSpec) && ifaceSpec.IsInterface)
                {
                    candidateInterfaces.Add(ifaceSpec);
                }
            }

            // Keep only most-specific exported interfaces not already implied by another candidate interface
            var minimalInterfaces = candidateInterfaces
                .Where(candidate => !candidateInterfaces.Any(other =>
                    other != candidate
                    && other.TargetType.AllInterfaces.Any(i => 
                        SymbolEqualityComparer.Default.Equals(i, candidate.TargetType)
                    )
                ))
                .OrderBy(s => s.SwiftName, StringComparer.Ordinal)
                .ToList();

            foreach (var ifaceSpec in minimalInterfaces)
            {
                spec.ImplementedProtocolFullNames.Add(ifaceSpec.CSharpFullName);
                spec.ImplementedProtocolSwiftNames.Add(ifaceSpec.SwiftName);
            }
        }

        // 2. Runtime dispatch subtypes (all exported classes assignable to this interface or base class)
        foreach (var spec in objectSpecs)
        {
            if (!spec.IsInterface && !spec.HasExportedSubtypes) continue;

            var subtypes = objectSpecs
                .Where(other => !other.IsInterface
                    && other.CSharpFullName != spec.CSharpFullName
                    && SymbolMetadata.IsAssignableTo(other.TargetType, spec.TargetType)
                )
                .OrderByDescending(other => SymbolMetadata.GetClassDepth(other.TargetType))
                .ThenBy(other => other.IsAbstract ? 1 : 0)
                .ThenBy(other => other.SwiftName, StringComparer.Ordinal)
                .ToList();

            for (int i = 0; i < subtypes.Count; i++)
            {
                spec.RuntimeSubtypes.Add(new ExportedObjectSubtype(
                    tag: i + 1,
                    cSharpFullName: subtypes[i].CSharpFullName,
                    swiftName: subtypes[i].SwiftName
                ));
            }
        }
    }

    /// <summary>
    /// Orders <paramref name="objectSpecs"/> so that every exported protocol and base class appears
    /// before any type that refines, implements, or inherits from it.
    /// </summary>
    /// <param name="objectSpecs">The specifications to sort.</param>
    /// <param name="specsByFullName">Lookup of specifications keyed by fully qualified C# type name.</param>
    /// <returns>A deterministically ordered list in topological dependency order.</returns>
    public static List<ObjectSpec> TopologicalSort(
        IReadOnlyList<ObjectSpec> objectSpecs,
        Dictionary<string, ObjectSpec> specsByFullName
    )
    {
        var sorted = new List<ObjectSpec>(objectSpecs.Count);
        var visited = new HashSet<string>(StringComparer.Ordinal);

        // Visit interfaces first, then classes, both in deterministic order
        foreach (var spec in objectSpecs.OrderBy(s => s.IsInterface ? 0 : 1)
                                        .ThenBy(s => s.SwiftName, StringComparer.Ordinal)
        )
        {
            Visit(spec);
        }

        return sorted;

        void Visit(ObjectSpec spec)
        {
            if (!visited.Add(spec.CSharpFullName)) return;

            foreach (string protocolFullName in spec.ImplementedProtocolFullNames)
            {
                if (specsByFullName.TryGetValue(protocolFullName, out var protocolSpec))
                {
                    Visit(protocolSpec);
                }
            }

            if (spec.BaseObjectFullName is not null
                && specsByFullName.TryGetValue(spec.BaseObjectFullName, out var baseSpec)
            )
            {
                Visit(baseSpec);
            }

            sorted.Add(spec);
        }
    }

    /// <summary>
    /// Extracts a complete <see cref="ExportedObject"/> model from <paramref name="spec"/>,
    /// flattening members from unexported ancestors while deduplicating members already inherited
    /// from exported base classes or single protocols.
    /// </summary>
    /// <param name="spec">The object specification to extract.</param>
    /// <param name="specsByFullName">Lookup of all object specifications keyed by fully qualified C# type name.</param>
    /// <param name="extractedObjectsByFullName">
    /// Previously extracted ancestor objects and protocols (in topological order).
    /// </param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="registry">The type registry used to resolve member signatures.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry points.</param>
    /// <param name="processedPropertySymbols">Set of already processed property symbols to avoid duplicate exports.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting extraction errors.</param>
    /// <returns>The extracted <see cref="ExportedObject"/> descriptor.</returns>
    public static ExportedObject ExtractExportedObject(
        ObjectSpec spec,
        Dictionary<string, ObjectSpec> specsByFullName,
        Dictionary<string, ExportedObject> extractedObjectsByFullName,
        string symbolPrefix,
        TypeRegistry registry,
        HashSet<string> usedEntryPoints,
        HashSet<ISymbol> processedPropertySymbols,
        DiagnosticCollector diagnostics
    )
    {
        INamedTypeSymbol targetType = spec.TargetType;
        string swiftName = spec.SwiftName;
        string objectSnakeName = SwiftNaming.ToSnakeCase(swiftName);
        HashSet<string>? includedNames = SymbolMetadata.GetNamedStringArrayArgument(spec.Attribute, "Include");
        HashSet<string>? excludedNames = SymbolMetadata.GetNamedStringArrayArgument(spec.Attribute, "Exclude");

        bool isDisposable = targetType.ToDisplayString() == WellKnownTypes.Disposable
            || targetType.AllInterfaces.Any(i => i.ToDisplayString() == WellKnownTypes.Disposable);
        bool baseIsDisposable = spec.BaseObjectFullName is not null
            && extractedObjectsByFullName.TryGetValue(spec.BaseObjectFullName, out var baseObject)
            && baseObject.IsDisposable;

        string releaseEntryPoint = SwiftNaming.AllocateUniqueEntryPoint(
            $"{symbolPrefix}_{objectSnakeName}_release",
            usedEntryPoints
        );
        string? disposeEntryPoint = isDisposable
            ? SwiftNaming.AllocateUniqueEntryPoint($"{symbolPrefix}_{objectSnakeName}_dispose", usedEntryPoints)
            : null;
        string? runtimeTypeEntryPoint = spec.RuntimeSubtypes.Count > 0
            ? SwiftNaming.AllocateUniqueEntryPoint($"{symbolPrefix}_{objectSnakeName}_runtime_type", usedEntryPoints)
            : null;

        var inherited = CollectInheritedMembers(
            spec, specsByFullName, extractedObjectsByFullName
        );
        var constructors = ExtractConstructors(
            spec, symbolPrefix, objectSnakeName, registry, usedEntryPoints, diagnostics
        );
        var scanTypes = BuildMemberScanTypes(
            spec, specsByFullName
        );
        var properties = ExtractProperties(
            spec, scanTypes, inherited, includedNames, excludedNames,
            symbolPrefix, objectSnakeName, registry, usedEntryPoints
        );
        var staticProperties = ExtractStaticProperties(
            spec, includedNames, excludedNames, symbolPrefix, registry, usedEntryPoints, processedPropertySymbols
        );
        var instanceMethods = ExtractInstanceMethods(
            spec, scanTypes, inherited, isDisposable, includedNames, excludedNames,
            symbolPrefix, registry, usedEntryPoints, diagnostics
        );
        var staticMethods = ExtractStaticMethods(
            spec, includedNames, excludedNames, symbolPrefix, registry, usedEntryPoints, diagnostics
        );
        var instanceEvents = ExtractInstanceEvents(
            spec, scanTypes, inherited, includedNames, excludedNames,
            symbolPrefix, registry, usedEntryPoints, diagnostics
        );
        var staticEvents = ExtractStaticEvents(
            spec, includedNames, excludedNames, symbolPrefix, registry, usedEntryPoints, diagnostics
        );

        return new ExportedObject(
            spec.CSharpFullName,
            swiftName,
            spec.IsInterface,
            spec.IsAbstract,
            spec.HasExportedSubtypes,
            spec.BaseObjectSwiftName,
            baseIsDisposable,
            spec.ImplementedProtocolSwiftNames.ToImmutableArray(),
            isDisposable,
            releaseEntryPoint,
            disposeEntryPoint,
            runtimeTypeEntryPoint,
            spec.RuntimeSubtypes.ToImmutableArray(),
            constructors,
            properties,
            staticProperties,
            instanceMethods,
            staticMethods,
            instanceEvents,
            staticEvents,
            SymbolMetadata.ExtractDocSummary(targetType)
        );
    }

    /// <summary>
    /// Tracks properties, method signatures, and events already supplied by exported ancestor classes and conformed protocols
    /// so derived types avoid duplicate declarations while still disambiguating multi-protocol conflicts.
    /// </summary>
    private sealed class InheritedMemberLookup
    {
        /// <summary>
        /// Maps inherited class property names to whether an ancestor already exports a public setter.
        /// </summary>
        public Dictionary<string, bool> ClassPropertyHasSetter { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Contains normalized method signatures already exported by an ancestor class or its conformed protocols.
        /// </summary>
        public HashSet<string> ClassMethodSignatures { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Maps property names to the set of conformed exported protocols declaring them.
        /// </summary>
        public Dictionary<string, HashSet<string>> ProtocolPropertyOwners { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Maps protocol property names to whether any conformed protocol already exports a setter.
        /// </summary>
        public Dictionary<string, bool> ProtocolPropertyHasSetter { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Maps normalized method signatures to the set of conformed exported protocols declaring them.
        /// </summary>
        public Dictionary<string, HashSet<string>> ProtocolMethodOwners { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Contains event names already exported by an ancestor class or its conformed protocols.
        /// </summary>
        public HashSet<string> ClassEventNames { get; } = new(StringComparer.Ordinal);

        /// <summary>
        /// Maps event names to the set of conformed exported protocols declaring them.
        /// </summary>
        public Dictionary<string, HashSet<string>> ProtocolEventOwners { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// Aggregates all members already inherited from exported ancestor classes
    /// and conformed protocols of <paramref name="spec"/>.
    /// </summary>
    /// <param name="spec">The target object specification.</param>
    /// <param name="specsByFullName">Lookup of all object specifications.</param>
    /// <param name="extractedObjectsByFullName">Lookup of already extracted ancestor objects.</param>
    /// <returns>An <see cref="InheritedMemberLookup"/> summarizing inherited class and protocol members.</returns>
    private static InheritedMemberLookup CollectInheritedMembers(
        ObjectSpec spec,
        Dictionary<string, ObjectSpec> specsByFullName,
        Dictionary<string, ExportedObject> extractedObjectsByFullName
    )
    {
        var lookup = new InheritedMemberLookup();

        CollectAncestorClass(spec.BaseObjectFullName);
        var visitedProtocols = new HashSet<string>(StringComparer.Ordinal);
        foreach (string protocolFullName in spec.ImplementedProtocolFullNames)
        {
            CollectInheritedProtocol(protocolFullName, visitedProtocols);
        }

        return lookup;
        
        void AddClassProperty(string name, bool hasSetter)
        {
            if (lookup.ClassPropertyHasSetter.TryGetValue(name, out bool existing))
            {
                lookup.ClassPropertyHasSetter[name] = existing || hasSetter;
            }
            else
            {
                lookup.ClassPropertyHasSetter[name] = hasSetter;
            }
        }

        void CollectProtocolIntoClass(string protocolFullName, HashSet<string> visited)
        {
            if (!visited.Add(protocolFullName)) return;
            if (!extractedObjectsByFullName.TryGetValue(protocolFullName, out var protocolObj)) return;
            if (!specsByFullName.TryGetValue(protocolFullName, out var protocolSpec)) return;

            foreach (var property in protocolObj.Properties)
            {
                AddClassProperty(property.CSharpName, !string.IsNullOrEmpty(property.SetterEntryPoint));
            }

            foreach (var method in protocolObj.InstanceMethods)
            {
                lookup.ClassMethodSignatures.Add(SwiftNaming.BuildExportedMethodSignatureKey(method));
            }

            foreach (var evt in protocolObj.InstanceEvents)
            {
                lookup.ClassEventNames.Add(evt.CSharpEventName);
            }

            foreach (string parentProtocol in protocolSpec.ImplementedProtocolFullNames)
            {
                CollectProtocolIntoClass(parentProtocol, visited);
            }
        }

        void CollectAncestorClass(string? classFullName)
        {
            if (classFullName is null) return;
            if (!extractedObjectsByFullName.TryGetValue(classFullName, out var ancestorObj)) return;
            if (!specsByFullName.TryGetValue(classFullName, out var ancestorSpec)) return;

            CollectAncestorClass(ancestorSpec.BaseObjectFullName);

            foreach (var property in ancestorObj.Properties)
            {
                AddClassProperty(property.CSharpName, !string.IsNullOrEmpty(property.SetterEntryPoint));
            }

            foreach (var method in ancestorObj.InstanceMethods)
            {
                lookup.ClassMethodSignatures.Add(SwiftNaming.BuildExportedMethodSignatureKey(method));
            }

            foreach (var evt in ancestorObj.InstanceEvents)
            {
                lookup.ClassEventNames.Add(evt.CSharpEventName);
            }

            foreach (string protocolFullName in ancestorSpec.ImplementedProtocolFullNames)
            {
                CollectProtocolIntoClass(protocolFullName, new HashSet<string>(StringComparer.Ordinal));
            }
        }

        void CollectInheritedProtocol(string protocolFullName, HashSet<string> visited)
        {
            if (!visited.Add(protocolFullName)) return;
            if (!extractedObjectsByFullName.TryGetValue(protocolFullName, out var protocolObj)) return;
            if (!specsByFullName.TryGetValue(protocolFullName, out var protocolSpec)) return;

            foreach (var property in protocolObj.Properties)
            {
                if (!lookup.ProtocolPropertyOwners.TryGetValue(property.CSharpName, out var owners))
                {
                    owners = new HashSet<string>(StringComparer.Ordinal);
                    lookup.ProtocolPropertyOwners[property.CSharpName] = owners;
                }
                owners.Add(protocolFullName);

                bool hasSetter = !string.IsNullOrEmpty(property.SetterEntryPoint);
                if (lookup.ProtocolPropertyHasSetter.TryGetValue(property.CSharpName, out bool existing))
                {
                    lookup.ProtocolPropertyHasSetter[property.CSharpName] = existing || hasSetter;
                }
                else
                {
                    lookup.ProtocolPropertyHasSetter[property.CSharpName] = hasSetter;
                }
            }

            foreach (var method in protocolObj.InstanceMethods)
            {
                string signatureKey = SwiftNaming.BuildExportedMethodSignatureKey(method);
                if (!lookup.ProtocolMethodOwners.TryGetValue(signatureKey, out var owners))
                {
                    owners = new HashSet<string>(StringComparer.Ordinal);
                    lookup.ProtocolMethodOwners[signatureKey] = owners;
                }
                owners.Add(protocolFullName);
            }

            foreach (var evt in protocolObj.InstanceEvents)
            {
                if (!lookup.ProtocolEventOwners.TryGetValue(evt.CSharpEventName, out var owners))
                {
                    owners = new HashSet<string>(StringComparer.Ordinal);
                    lookup.ProtocolEventOwners[evt.CSharpEventName] = owners;
                }
                owners.Add(protocolFullName);
            }

            foreach (string parentProtocol in protocolSpec.ImplementedProtocolFullNames)
            {
                CollectInheritedProtocol(parentProtocol, visited);
            }
        }
    }

    /// <summary>
    /// Extracts public instance constructors for a concrete class, skipping abstract types, interfaces,
    /// <c>[SwiftIgnore]</c>-annotated constructors, and compiler-generated record copy constructors.
    /// </summary>
    /// <param name="spec">The target object specification.</param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="objectSnakeName">The snake_case Swift type name used in entry points.</param>
    /// <param name="registry">The type registry for parameter resolution.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry points.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting extraction errors.</param>
    /// <returns>The immutable array of exported constructors.</returns>
    private static ImmutableArray<ExportedObjectConstructor> ExtractConstructors(
        ObjectSpec spec,
        string symbolPrefix,
        string objectSnakeName,
        TypeRegistry registry,
        HashSet<string> usedEntryPoints,
        DiagnosticCollector diagnostics
    )
    {
        if (spec.TargetType.IsAbstract || spec.IsInterface)
        {
            return ImmutableArray<ExportedObjectConstructor>.Empty;
        }

        var publicConstructors = spec.TargetType.InstanceConstructors
            .Where(c => c.DeclaredAccessibility == Accessibility.Public
                                     && !SymbolMetadata.HasIgnoreAttribute(c))
            .Where(c =>
                !(c.Parameters.Length == 1
                  && SymbolEqualityComparer.Default.Equals(c.Parameters[0].Type, spec.TargetType)
                )
            )
            // Process [SetsRequiredMembers] constructors first so they win Swift signature deduplication
            .OrderByDescending(SymbolMetadata.HasSetsRequiredMembersAttribute)
            .ToList();

        if (publicConstructors.Count == 0)
        {
            return ImmutableArray<ExportedObjectConstructor>.Empty;
        }

        var requiredMembers = SymbolMetadata.CollectRequiredMembers(spec.TargetType);
        bool resolvedRequiredAttempted = false;
        List<(string CSharpName, string DefaultParamName, TypeRef Type)>? resolvedRequiredMembers = null;

        List<(string CSharpName, string DefaultParamName, TypeRef Type)>? TryGetResolvedRequiredMembers()
        {
            if (resolvedRequiredAttempted)
            {
                return resolvedRequiredMembers;
            }

            resolvedRequiredAttempted = true;
            if (requiredMembers.Count == 0)
            {
                resolvedRequiredMembers = [];
                return resolvedRequiredMembers;
            }

            foreach (var req in requiredMembers)
            {
                if (!req.IsPubliclySettable || SymbolMetadata.HasIgnoreAttribute(req.Member))
                {
                    return null;
                }
            }

            var resolved = new List<(string CSharpName, string DefaultParamName, TypeRef Type)>(requiredMembers.Count);
            foreach (var req in requiredMembers)
            {
                if (!registry.TryResolve(
                    req.Type,
                    allowVoid: false,
                    requireConstructible: true,
                    req.Member.Locations.FirstOrDefault(),
                    $"{spec.TargetType.Name}.{req.Member.Name}",
                    out var reqType))
                {
                    return null;
                }

                resolved.Add((req.Member.Name, SwiftNaming.ToLowerCamelCase(req.Member.Name), reqType));
            }

            resolvedRequiredMembers = resolved;
            return resolvedRequiredMembers;
        }

        var candidates = new List<(
            EquatableArray<ExportedParameter> Parameters,
            EquatableArray<string> RequiredInitializerMemberNames,
            string? DocComment)>(publicConstructors.Count);
        var seenSignatures = new HashSet<string>(StringComparer.Ordinal);

        foreach (var constructor in publicConstructors)
        {
            bool setsRequired = SymbolMetadata.HasSetsRequiredMembersAttribute(constructor);
            List<(string CSharpName, string DefaultParamName, TypeRef Type)>? requiredForCtor = null;
            if (!setsRequired && requiredMembers.Count > 0)
            {
                requiredForCtor = TryGetResolvedRequiredMembers();
                if (requiredForCtor is null)
                {
                    continue;
                }
            }

            string ownerContext = $"{spec.TargetType.Name}..ctor";
            if (!MethodExtractor.TryExtractParameters(
                constructor.Parameters,
                ownerContextName: ownerContext,
                parameterContextPrefix: ownerContext,
                fallbackLocation: constructor.Locations.FirstOrDefault(),
                registry,
                diagnostics,
                out var exportedParameters
            ))
                continue;

            var requiredNames = EquatableArray<string>.Empty;
            if (requiredForCtor is { Count: > 0 })
            {
                var usedParamNames = new HashSet<string>(
                    exportedParameters.Select(p => p.Name),
                    StringComparer.Ordinal);
                var combinedParams = ImmutableArray.CreateBuilder<ExportedParameter>(
                    exportedParameters.Length + requiredForCtor.Count);
                var reqNameBuilder = ImmutableArray.CreateBuilder<string>(requiredForCtor.Count);

                foreach (var p in exportedParameters)
                {
                    combinedParams.Add(p);
                }

                foreach (var (cSharpName, defaultParamName, reqType) in requiredForCtor)
                {
                    string paramName = defaultParamName;
                    int suffix = 2;
                    while (!usedParamNames.Add(paramName))
                    {
                        paramName = $"{defaultParamName}{suffix++}";
                    }

                    combinedParams.Add(new ExportedParameter(paramName, reqType));
                    reqNameBuilder.Add(cSharpName);
                }

                exportedParameters = combinedParams.ToImmutable();
                requiredNames = reqNameBuilder.ToImmutable();
            }

            string signatureKey = string.Join(
                ",",
                exportedParameters
                    .Where(p => p.Type.Kind != SwiftTypeKind.CancellationToken)
                    .Select(p => $"{p.Name}:{p.Type.CSharpFullName}"));
            if (!seenSignatures.Add(signatureKey))
            {
                continue;
            }

            candidates.Add((exportedParameters, requiredNames, SymbolMetadata.ExtractDocSummary(constructor)));
        }

        var builder = ImmutableArray.CreateBuilder<ExportedObjectConstructor>(candidates.Count);
        for (int index = 0; index < candidates.Count; index++)
        {
            var candidate = candidates[index];
            string baseEntryPoint = candidates.Count == 1
                ? $"{symbolPrefix}_{objectSnakeName}_new"
                : $"{symbolPrefix}_{objectSnakeName}_new_{index}";
            string entryPoint = SwiftNaming.AllocateUniqueEntryPoint(baseEntryPoint, usedEntryPoints);

            builder.Add(new ExportedObjectConstructor(
                entryPoint,
                candidate.Parameters,
                candidate.DocComment,
                candidate.RequiredInitializerMemberNames));
        }

        return builder.ToImmutable();
    }

    /// <summary>
    /// Builds the ordered list of .NET types to scan for instance members, including <paramref name="spec"/> itself
    /// and any unexported ancestor classes or interfaces whose members must be flattened onto the Swift type.
    /// </summary>
    /// <param name="spec">The target object specification.</param>
    /// <param name="specsByFullName">Lookup of all exported object specifications.</param>
    /// <returns>The ordered list of types to scan from most-derived to base.</returns>
    private static List<INamedTypeSymbol> BuildMemberScanTypes(
        ObjectSpec spec,
        Dictionary<string, ObjectSpec> specsByFullName
    )
    {
        var scanTypes = new List<INamedTypeSymbol> { spec.TargetType };
        if (spec.IsInterface)
        {
            var coveredByExportedParents = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            foreach (string parentProtocolFullName in spec.ImplementedProtocolFullNames)
            {
                if (specsByFullName.TryGetValue(parentProtocolFullName, out var parentSpec))
                {
                    coveredByExportedParents.Add(parentSpec.TargetType);
                    foreach (var ancestorInterface in parentSpec.TargetType.AllInterfaces)
                    {
                        coveredByExportedParents.Add(ancestorInterface);
                    }
                }
            }

            foreach (var iface in spec.TargetType.AllInterfaces)
            {
                if (iface.ToDisplayString() == WellKnownTypes.Disposable) continue;
                if (coveredByExportedParents.Contains(iface)) continue;
                string ifaceFullName = iface.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                if (specsByFullName.ContainsKey(ifaceFullName)) continue;
                scanTypes.Add(iface);
            }
        }
        else
        {
            for (
                var current = spec.TargetType.BaseType;
                current is not null && current.SpecialType == SpecialType.None; 
                current = current.BaseType
            )
            {
                string currentFullName = current.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                if (specsByFullName.ContainsKey(currentFullName)) break;
                scanTypes.Add(current);
            }
        }

        return scanTypes;
    }

    /// <summary>
    /// Extracts public instance properties across <paramref name="scanTypes"/>, omitting getters already provided
    /// by an exported base class or single protocol while still emitting newly added setters.
    /// </summary>
    /// <param name="spec">The target object specification.</param>
    /// <param name="scanTypes">The types to scan for properties.</param>
    /// <param name="inherited">Inherited class and protocol member lookup.</param>
    /// <param name="includedNames">Optional allow-list of member names.</param>
    /// <param name="excludedNames">Optional deny-list of member names.</param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="objectSnakeName">The snake_case Swift type name.</param>
    /// <param name="registry">The type registry for property type resolution.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry points.</param>
    /// <returns>The immutable array of exported properties.</returns>
    private static ImmutableArray<ExportedObjectProperty> ExtractProperties(
        ObjectSpec spec,
        List<INamedTypeSymbol> scanTypes,
        InheritedMemberLookup inherited,
        HashSet<string>? includedNames,
        HashSet<string>? excludedNames,
        string symbolPrefix,
        string objectSnakeName,
        TypeRegistry registry,
        HashSet<string> usedEntryPoints
    )
    {
        var properties = ImmutableArray.CreateBuilder<ExportedObjectProperty>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var scanType in scanTypes)
        {
            foreach (var property in scanType.GetMembers().OfType<IPropertySymbol>())
            {
                if (property.IsStatic
                    || property.IsIndexer 
                    || property.DeclaredAccessibility != Accessibility.Public
                )
                    continue;
                bool hasPublicGetter = property.GetMethod is not null
                                       && property.GetMethod.DeclaredAccessibility == Accessibility.Public;
                bool hasPublicSetter = property.SetMethod is not null
                                       && property.SetMethod.DeclaredAccessibility == Accessibility.Public
                                       && !property.SetMethod.IsInitOnly;
                if (!hasPublicGetter && !hasPublicSetter) continue;
                if (SymbolMetadata.HasIgnoreAttribute(property)) continue;
                if (includedNames is not null && !includedNames.Contains(property.Name)) continue;
                if (excludedNames is not null && excludedNames.Contains(property.Name)) continue;
                if (!seenNames.Add(property.Name)) continue;

                bool omitGetter = !hasPublicGetter;
                if (inherited.ClassPropertyHasSetter.TryGetValue(property.Name, out bool baseHasSetter))
                {
                    if (!hasPublicSetter || baseHasSetter) continue;
                    omitGetter = true;
                }
                else if (inherited.ProtocolPropertyOwners.TryGetValue(property.Name, out var owners)
                         && owners.Count == 1
                )
                {
                    bool protocolHasSetter =
                        inherited.ProtocolPropertyHasSetter.TryGetValue(property.Name, out bool hasSet)
                        && hasSet;
                    if (!hasPublicSetter || protocolHasSetter) continue;
                    omitGetter = true;
                }

                if (!registry.TryResolve(
                    property.Type,
                    allowVoid: false,
                    requireConstructible: hasPublicSetter,
                    property.Locations.FirstOrDefault(),
                    $"{spec.TargetType.Name}.{property.Name}",
                    out var propertyType
                ))
                    continue;

                if (!omitGetter && hasPublicSetter)
                {
                    if (!registry.TryResolve(
                        property.Type,
                        allowVoid: false,
                        requireConstructible: false,
                        property.Locations.FirstOrDefault(),
                        $"{spec.TargetType.Name}.{property.Name}",
                        out _
                    ))
                        continue;
                }

                string propertySnakeName = SwiftNaming.ToSnakeCase(property.Name);
                string getterEntryPoint = omitGetter
                    ? string.Empty
                    : SwiftNaming.AllocateUniqueEntryPoint($"{symbolPrefix}_{objectSnakeName}" +
                                                           $"_get_{propertySnakeName}", usedEntryPoints);
                string? setterEntryPoint = hasPublicSetter
                    ? SwiftNaming.AllocateUniqueEntryPoint($"{symbolPrefix}_{objectSnakeName}" +
                                                           $"_set_{propertySnakeName}", usedEntryPoints)
                    : null;

                properties.Add(new ExportedObjectProperty(
                    property.Name,
                    SwiftNaming.ToLowerCamelCase(property.Name),
                    propertyType,
                    getterEntryPoint,
                    setterEntryPoint,
                    SymbolMetadata.ExtractDocSummary(property),
                    omitGetter: omitGetter
                ));
            }
        }

        return properties.ToImmutable();
    }

    /// <summary>
    /// Extracts concrete public static properties declared directly on a class or abstract class.
    /// Returns an empty array for interfaces because Swift protocols cannot invoke static properties
    /// on protocol existentials.
    /// </summary>
    /// <param name="spec">The target object specification.</param>
    /// <param name="includedNames">Optional allow-list of member names.</param>
    /// <param name="excludedNames">Optional deny-list of member names.</param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="registry">The type registry for property type resolution.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry points.</param>
    /// <param name="processedPropertySymbols">Set of already processed property symbols to avoid duplicate exports.</param>
    /// <returns>The deterministically sorted array of exported static properties.</returns>
    private static ImmutableArray<ExportedStaticProperty> ExtractStaticProperties(
        ObjectSpec spec,
        HashSet<string>? includedNames,
        HashSet<string>? excludedNames,
        string symbolPrefix,
        TypeRegistry registry,
        HashSet<string> usedEntryPoints,
        HashSet<ISymbol> processedPropertySymbols
    )
    {
        if (spec.IsInterface)
        {
            return ImmutableArray<ExportedStaticProperty>.Empty;
        }

        var staticProperties = new List<ExportedStaticProperty>();
        foreach (var property in spec.TargetType.GetMembers().OfType<IPropertySymbol>())
        {
            if (!property.IsStatic || property.IsAbstract || property.IsIndexer) continue;
            if (property.DeclaredAccessibility != Accessibility.Public) continue;
            if (!PropertyExtractor.HasPublicGetter(property) && !PropertyExtractor.HasPublicSetter(property)) continue;
            if (SymbolMetadata.HasIgnoreAttribute(property)) continue;
            if (includedNames is not null && !includedNames.Contains(property.Name)) continue;
            if (excludedNames is not null && excludedNames.Contains(property.Name)) continue;

            processedPropertySymbols.Add(property);
            var propertyAttribute = SymbolMetadata.GetSwiftExportAttribute(property);
            PropertyExtractor.ExtractObjectStaticProperty(
                property,
                propertyAttribute,
                spec.SwiftName,
                symbolPrefix,
                registry,
                staticProperties,
                usedEntryPoints);
        }

        staticProperties.Sort((a, b) =>
            string.CompareOrdinal(PropertyExtractor.GetSortKey(a), PropertyExtractor.GetSortKey(b)));
        return staticProperties.ToImmutableArray();
    }

    /// <summary>
    /// Extracts public instance methods across <paramref name="scanTypes"/>, deduplicating inherited signatures
    /// while re-emitting methods that collide across multiple conformed protocols.
    /// </summary>
    /// <param name="spec">The target object specification.</param>
    /// <param name="scanTypes">The types to scan for instance methods.</param>
    /// <param name="inherited">Inherited class and protocol member lookup.</param>
    /// <param name="isDisposable">Whether <c>Dispose()</c> is already handled by dedicated disposal bindings.</param>
    /// <param name="includedNames">Optional allow-list of member names.</param>
    /// <param name="excludedNames">Optional deny-list of member names.</param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="registry">The type registry for signature resolution.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry points.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting extraction errors.</param>
    /// <returns>The normalized, deterministically sorted array of exported instance methods.</returns>
    private static ImmutableArray<ExportedMethod> ExtractInstanceMethods(
        ObjectSpec spec,
        List<INamedTypeSymbol> scanTypes,
        InheritedMemberLookup inherited,
        bool isDisposable,
        HashSet<string>? includedNames,
        HashSet<string>? excludedNames,
        string symbolPrefix,
        TypeRegistry registry,
        HashSet<string> usedEntryPoints,
        DiagnosticCollector diagnostics)
    {
        var instanceMethods = new List<ExportedMethod>();
        var seenSignatures = new HashSet<string>(StringComparer.Ordinal);

        foreach (var scanType in scanTypes)
        {
            foreach (var member in scanType.GetMembers().OfType<IMethodSymbol>())
            {
                if (member.MethodKind != MethodKind.Ordinary || member.IsStatic || member.IsImplicitlyDeclared) continue;
                if (member.DeclaredAccessibility != Accessibility.Public) continue;
                if (SymbolMetadata.HasIgnoreAttribute(member)) continue;
                if (isDisposable && member.Name == "Dispose" && member.Parameters.Length == 0) continue;
                if (includedNames is not null && !includedNames.Contains(member.Name)) continue;
                if (excludedNames is not null && excludedNames.Contains(member.Name)) continue;

                string signatureKey = SwiftNaming.BuildMethodSignatureKey(member);
                if (!seenSignatures.Add(signatureKey)) continue;
                if (inherited.ClassMethodSignatures.Contains(signatureKey)) continue;
                if (inherited.ProtocolMethodOwners.TryGetValue(signatureKey, out var owners)
                    && owners.Count == 1
                ) continue;

                var methodAttribute = SymbolMetadata.GetSwiftExportAttribute(member);
                MethodExtractor.ExtractObjectMemberMethod(
                    member,
                    methodAttribute,
                    spec.SwiftName,
                    symbolPrefix,
                    registry,
                    instanceMethods,
                    usedEntryPoints,
                    diagnostics
                );
            }
        }

        instanceMethods = SwiftNaming.NormalizeAsyncMethodNames(instanceMethods);
        instanceMethods.Sort((a, b) =>
            string.CompareOrdinal(a.EntryPoint, b.EntryPoint)
        );
        return instanceMethods.ToImmutableArray();
    }

    /// <summary>
    /// Extracts concrete public static methods (such as factory methods)
    /// declared directly on a class or abstract class.
    /// Returns an empty array for interfaces because Swift protocols cannot invoke static methods
    /// on protocol existentials.
    /// </summary>
    /// <param name="spec">The target object specification.</param>
    /// <param name="includedNames">Optional allow-list of member names.</param>
    /// <param name="excludedNames">Optional deny-list of member names.</param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="registry">The type registry for signature resolution.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry points.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting extraction errors.</param>
    /// <returns>The normalized, deterministically sorted array of exported static methods.</returns>
    private static ImmutableArray<ExportedMethod> ExtractStaticMethods(
        ObjectSpec spec,
        HashSet<string>? includedNames,
        HashSet<string>? excludedNames,
        string symbolPrefix,
        TypeRegistry registry,
        HashSet<string> usedEntryPoints,
        DiagnosticCollector diagnostics
    )
    {
        // Skip static methods on interfaces (Swift protocols cannot invoke static methods on protocol metatypes)
        if (spec.IsInterface)
        {
            return ImmutableArray<ExportedMethod>.Empty;
        }

        var staticMethods = new List<ExportedMethod>();
        foreach (var member in spec.TargetType.GetMembers().OfType<IMethodSymbol>())
        {
            if (member.MethodKind != MethodKind.Ordinary || !member.IsStatic || member.IsAbstract || member.IsImplicitlyDeclared) continue;
            if (member.DeclaredAccessibility != Accessibility.Public) continue;
            if (SymbolMetadata.HasIgnoreAttribute(member)) continue;
            if (includedNames is not null && !includedNames.Contains(member.Name)) continue;
            if (excludedNames is not null && excludedNames.Contains(member.Name)) continue;

            var methodAttribute = SymbolMetadata.GetSwiftExportAttribute(member);
            MethodExtractor.ExtractObjectMemberMethod(
                member,
                methodAttribute,
                spec.SwiftName,
                symbolPrefix,
                registry,
                staticMethods,
                usedEntryPoints,
                diagnostics
            );
        }

        staticMethods = SwiftNaming.NormalizeAsyncMethodNames(staticMethods);
        staticMethods.Sort((a, b) =>
            string.CompareOrdinal(a.EntryPoint, b.EntryPoint)
        );
        return staticMethods.ToImmutableArray();
    }

    /// <summary>
    /// Extracts public instance events across <paramref name="scanTypes"/>, deduplicating inherited events
    /// while re-emitting events that collide across multiple conformed protocols.
    /// </summary>
    /// <param name="spec">The target object specification.</param>
    /// <param name="scanTypes">The types to scan for instance events.</param>
    /// <param name="inherited">Inherited class and protocol member lookup.</param>
    /// <param name="includedNames">Optional allow-list of member names.</param>
    /// <param name="excludedNames">Optional deny-list of member names.</param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="registry">The type registry for payload resolution.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry points.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting extraction errors.</param>
    /// <returns>The deterministically sorted array of exported instance events.</returns>
    private static ImmutableArray<ExportedEvent> ExtractInstanceEvents(
        ObjectSpec spec,
        List<INamedTypeSymbol> scanTypes,
        InheritedMemberLookup inherited,
        HashSet<string>? includedNames,
        HashSet<string>? excludedNames,
        string symbolPrefix,
        TypeRegistry registry,
        HashSet<string> usedEntryPoints,
        DiagnosticCollector diagnostics)
    {
        var instanceEvents = new List<ExportedEvent>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var scanType in scanTypes)
        {
            foreach (var evt in scanType.GetMembers().OfType<IEventSymbol>())
            {
                if (evt.IsStatic || evt.DeclaredAccessibility != Accessibility.Public) continue;
                if (!EventExtractor.HasPublicAccessors(evt)) continue;
                if (SymbolMetadata.HasIgnoreAttribute(evt)) continue;
                if (includedNames is not null && !includedNames.Contains(evt.Name)) continue;
                if (excludedNames is not null && excludedNames.Contains(evt.Name)) continue;
                if (!seenNames.Add(evt.Name)) continue;
                if (inherited.ClassEventNames.Contains(evt.Name)) continue;
                if (inherited.ProtocolEventOwners.TryGetValue(evt.Name, out var owners)
                    && owners.Count == 1)
                    continue;

                var eventAttribute = SymbolMetadata.GetSwiftExportAttribute(evt);
                EventExtractor.ExtractObjectMemberEvent(
                    evt,
                    eventAttribute,
                    spec.SwiftName,
                    symbolPrefix,
                    registry,
                    instanceEvents,
                    usedEntryPoints,
                    diagnostics);
            }
        }

        instanceEvents.Sort((a, b) => string.CompareOrdinal(a.EntryPoint, b.EntryPoint));
        return instanceEvents.ToImmutableArray();
    }

    /// <summary>
    /// Extracts concrete public static events declared directly on a class or abstract class.
    /// Returns an empty array for interfaces.
    /// </summary>
    /// <param name="spec">The target object specification.</param>
    /// <param name="includedNames">Optional allow-list of member names.</param>
    /// <param name="excludedNames">Optional deny-list of member names.</param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="registry">The type registry for payload resolution.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry points.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting extraction errors.</param>
    /// <returns>The deterministically sorted array of exported static events.</returns>
    private static ImmutableArray<ExportedEvent> ExtractStaticEvents(
        ObjectSpec spec,
        HashSet<string>? includedNames,
        HashSet<string>? excludedNames,
        string symbolPrefix,
        TypeRegistry registry,
        HashSet<string> usedEntryPoints,
        DiagnosticCollector diagnostics)
    {
        if (spec.IsInterface)
        {
            return ImmutableArray<ExportedEvent>.Empty;
        }

        var staticEvents = new List<ExportedEvent>();
        foreach (var evt in spec.TargetType.GetMembers().OfType<IEventSymbol>())
        {
            if (!evt.IsStatic || evt.IsAbstract || evt.DeclaredAccessibility != Accessibility.Public) continue;
            if (!EventExtractor.HasPublicAccessors(evt)) continue;
            if (SymbolMetadata.HasIgnoreAttribute(evt)) continue;
            if (includedNames is not null && !includedNames.Contains(evt.Name)) continue;
            if (excludedNames is not null && excludedNames.Contains(evt.Name)) continue;

            var eventAttribute = SymbolMetadata.GetSwiftExportAttribute(evt);
            EventExtractor.ExtractObjectMemberEvent(
                evt,
                eventAttribute,
                spec.SwiftName,
                symbolPrefix,
                registry,
                staticEvents,
                usedEntryPoints,
                diagnostics);
        }

        staticEvents.Sort((a, b) => string.CompareOrdinal(a.EntryPoint, b.EntryPoint));
        return staticEvents.ToImmutableArray();
    }
}
