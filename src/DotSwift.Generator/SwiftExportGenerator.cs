using System.Collections.Immutable;
using DotSwift.Generator.Analysis;
using DotSwift.Generator.Diagnostics;
using DotSwift.Generator.Emitters;
using DotSwift.Generator.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DotSwift.Generator;

/// <summary>
/// Roslyn incremental source generator that scans a Bridge compilation for DotSwift export attributes
/// (<c>[SwiftExport]</c>, <c>[SwiftStatic]</c>, <c>[SwiftObject]</c>, <c>[SwiftProtocol]</c>, and <c>[SwiftUnion]</c>) and emits:
/// <list type="bullet">
///   <item><c>DotSwift.Exports.g.cs</c> — NativeAOT <c>[UnmanagedCallersOnly]</c> C ABI entry points and binary wire codecs.</item>
///   <item><c>DotSwift.Manifest.g.cs</c> — JSON export IR manifest consumed by <c>DotSwift.Tool</c> to generate C headers and Swift packages.</item>
/// </list>
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class SwiftExportGenerator : IIncrementalGenerator
{
    /// <summary>
    /// Incremental step tracking names attached to pure-value pipeline stages for diagnostics and caching tests.
    /// </summary>
    internal static class TrackingNames
    {
        public const string ExportTargetTypes = "ExportTargetTypes";
        public const string StaticHolderTypes = "StaticHolderTypes";
        public const string ObjectHolderTypes = "ObjectHolderTypes";
        public const string ProtocolHolderTypes = "ProtocolHolderTypes";
        public const string UnionHolderTypes = "UnionHolderTypes";
        public const string GenerationResult = "ExtractGenerationResult";
        public const string ExportedModule = "ExportedModule";
        public const string Diagnostics = "Diagnostics";
    }

    /// <summary>
    /// Registers syntax-driven attribute providers and wires the pure-value incremental caching pipeline.
    /// No Roslyn <see cref="ISymbol"/>, <see cref="SyntaxNode"/>, <see cref="Location"/>, or <see cref="Compilation"/>
    /// instances are retained in cached pipeline outputs.
    /// </summary>
    /// <param name="context">The Roslyn incremental generator initialization context.</param>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var exportTargetTypes = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                WellKnownTypes.SwiftExportAttribute,
                predicate: static (node, _) => node is MethodDeclarationSyntax
                    or ClassDeclarationSyntax
                    or PropertyDeclarationSyntax
                    or EventDeclarationSyntax
                    or VariableDeclaratorSyntax { Parent: VariableDeclarationSyntax { Parent: EventFieldDeclarationSyntax } },
                transform: static (ctx, _) => GetTargetTypeMetadataName(ctx.TargetSymbol))
            .Where(static name => name is not null)
            .Collect()
            .Select(static (names, _) => DeduplicateAndSort(names))
            .WithTrackingName(TrackingNames.ExportTargetTypes);

        var staticHolderTypes = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                WellKnownTypes.SwiftStaticAttribute,
                predicate: static (node, _) => node is ClassDeclarationSyntax or StructDeclarationSyntax or RecordDeclarationSyntax,
                transform: static (ctx, _) => GetTargetTypeMetadataName(ctx.TargetSymbol))
            .Where(static name => name is not null)
            .Collect()
            .Select(static (names, _) => DeduplicateAndSort(names))
            .WithTrackingName(TrackingNames.StaticHolderTypes);

        var objectHolderTypes = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                WellKnownTypes.SwiftObjectAttribute,
                predicate: static (node, _) => node is ClassDeclarationSyntax or InterfaceDeclarationSyntax or RecordDeclarationSyntax,
                transform: static (ctx, _) => GetTargetTypeMetadataName(ctx.TargetSymbol))
            .Where(static name => name is not null)
            .Collect()
            .Select(static (names, _) => DeduplicateAndSort(names))
            .WithTrackingName(TrackingNames.ObjectHolderTypes);

        var protocolHolderTypes = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                WellKnownTypes.SwiftProtocolAttribute,
                predicate: static (node, _) => node is ClassDeclarationSyntax or InterfaceDeclarationSyntax,
                transform: static (ctx, _) => GetTargetTypeMetadataName(ctx.TargetSymbol))
            .Where(static name => name is not null)
            .Collect()
            .Select(static (names, _) => DeduplicateAndSort(names))
            .WithTrackingName(TrackingNames.ProtocolHolderTypes);

        var unionHolderTypes = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                WellKnownTypes.SwiftUnionAttribute,
                predicate: static (node, _) => node is ClassDeclarationSyntax or InterfaceDeclarationSyntax or RecordDeclarationSyntax,
                transform: static (ctx, _) => GetTargetTypeMetadataName(ctx.TargetSymbol))
            .Where(static name => name is not null)
            .Collect()
            .Select(static (names, _) => DeduplicateAndSort(names))
            .WithTrackingName(TrackingNames.UnionHolderTypes);

        var combinedInputs = context.CompilationProvider
            .Combine(exportTargetTypes)
            .Combine(staticHolderTypes)
            .Combine(objectHolderTypes)
            .Combine(protocolHolderTypes)
            .Combine(unionHolderTypes);

        var generationResult = combinedInputs
            .Select(static (source, cancellationToken) =>
            {
                var (((((compilation, exportTypes), staticHolders), objectHolders), protocolHolders), unionHolders) = source;
                return ExtractGenerationResult(
                    compilation,
                    exportTypes,
                    staticHolders,
                    objectHolders,
                    protocolHolders,
                    unionHolders,
                    cancellationToken);
            })
            .WithTrackingName(TrackingNames.GenerationResult);

        var moduleProvider = generationResult
            .Select(static (result, _) => result.Module)
            .WithTrackingName(TrackingNames.ExportedModule);

        var diagnosticsProvider = generationResult
            .Select(static (result, _) => result.Diagnostics)
            .WithTrackingName(TrackingNames.Diagnostics);

        context.RegisterSourceOutput(moduleProvider, static (productionContext, module) =>
        {
            if (module is null) return;
            productionContext.AddSource("DotSwift.Exports.g.cs", CSharpBridgeEmitter.Emit(module));
            productionContext.AddSource("DotSwift.Manifest.g.cs", ManifestEmitter.Emit(module));
        });

        context.RegisterSourceOutput(diagnosticsProvider, static (productionContext, diagnostics) =>
        {
            foreach (var diagnostic in diagnostics)
            {
                productionContext.ReportDiagnostic(diagnostic.ToDiagnostic());
            }
        });
    }

    /// <summary>
    /// Runs the multi-phase semantic extraction pipeline and returns a pure-value <see cref="GenerationResult"/>
    /// containing the extracted <see cref="ExportedModule"/> (if any) and detached <see cref="DiagnosticInfo"/> items.
    /// </summary>
    /// <param name="compilation">The current C# compilation being analyzed.</param>
    /// <param name="exportTargetTypeNames">Metadata names of types containing direct <c>[SwiftExport]</c> attributes.</param>
    /// <param name="staticHolderTypeNames">Metadata names of classes decorated with <c>[SwiftStatic]</c>.</param>
    /// <param name="objectHolderTypeNames">Metadata names of classes decorated with <c>[SwiftObject]</c>.</param>
    /// <param name="callbackHolderTypeNames">Metadata names of classes or interfaces decorated with <c>[SwiftProtocol]</c>.</param>
    /// <param name="unionHolderTypeNames">Metadata names of types decorated with <c>[SwiftUnion]</c>.</param>
    /// <param name="cancellationToken">Token observed to cancel stale incremental runs promptly.</param>
    /// <returns>A value-equatable <see cref="GenerationResult"/> safe for Roslyn incremental caching.</returns>
    private static GenerationResult ExtractGenerationResult(
        Compilation compilation,
        EquatableArray<string> exportTargetTypeNames,
        EquatableArray<string> staticHolderTypeNames,
        EquatableArray<string> objectHolderTypeNames,
        EquatableArray<string> callbackHolderTypeNames,
        EquatableArray<string> unionHolderTypeNames,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string assemblyName = compilation.AssemblyName ?? "DotSwiftBridge";
        string symbolPrefix = SwiftNaming.ToSnakeCase(SwiftNaming.SanitizeIdentifier(assemblyName));

        var diagnostics = new DiagnosticCollector();
        var registry = new TypeRegistry(diagnostics);
        var methods = new List<ExportedMethod>();
        var properties = new List<ExportedStaticProperty>();
        var events = new List<ExportedEvent>();
        var objects = new List<ExportedObject>();
        var callbackInterfaces = new List<ExportedCallbackInterface>();
        var usedEntryPoints = new HashSet<string>(StringComparer.Ordinal);
        var processedMethodSymbols = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var processedPropertySymbols = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var processedEventSymbols = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        Dictionary<string, INamedTypeSymbol>? assemblyTypeFallback = null;

        var objectHolders = ResolveTargetTypes(compilation, objectHolderTypeNames, ref assemblyTypeFallback);
        var callbackHolders = ResolveTargetTypes(compilation, callbackHolderTypeNames, ref assemblyTypeFallback);
        var unionHolders = ResolveTargetTypes(compilation, unionHolderTypeNames, ref assemblyTypeFallback);
        var staticHolders = ResolveTargetTypes(compilation, staticHolderTypeNames, ref assemblyTypeFallback);
        var exportTargetTypes = ResolveTargetTypes(compilation, exportTargetTypeNames, ref assemblyTypeFallback);

        // Phase 1: Discover stateful objects, reverse callback interfaces, and polymorphic unions before resolving signatures
        var objectSpecs = CollectObjectSpecs(compilation, objectHolders, registry, diagnostics);
        var callbackSpecs = CollectCallbackInterfaceSpecs(compilation, callbackHolders, registry, diagnostics);
        RegisterUnionSpecs(compilation, unionHolders, registry);

        cancellationToken.ThrowIfCancellationRequested();

        // Phase 2a: Build object inheritance graph and extract object members in topological order
        var specsByFullName = objectSpecs.ToDictionary(spec => spec.CSharpFullName, StringComparer.Ordinal);
        ObjectHierarchyAnalyzer.ResolveHierarchy(objectSpecs, specsByFullName);
        var orderedSpecs = ObjectHierarchyAnalyzer.TopologicalSort(objectSpecs, specsByFullName);

        var extractedObjectsByFullName = new Dictionary<string, ExportedObject>(StringComparer.Ordinal);
        foreach (var spec in orderedSpecs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var exportedObject = ObjectHierarchyAnalyzer.ExtractExportedObject(
                spec,
                specsByFullName,
                extractedObjectsByFullName,
                symbolPrefix,
                registry,
                usedEntryPoints,
                processedPropertySymbols,
                diagnostics);
            extractedObjectsByFullName[spec.CSharpFullName] = exportedObject;
            objects.Add(exportedObject);
        }

        // Phase 2b: Build reverse callback interface hierarchy and extract members in topological order
        var callbackSpecsByFullName = callbackSpecs.ToDictionary(spec => spec.CSharpFullName, StringComparer.Ordinal);
        CallbackInterfaceAnalyzer.ResolveHierarchy(callbackSpecs, callbackSpecsByFullName);
        var orderedCallbackSpecs = CallbackInterfaceAnalyzer.TopologicalSort(callbackSpecs, callbackSpecsByFullName);

        var extractedCallbacksByFullName = new Dictionary<string, ExportedCallbackInterface>(StringComparer.Ordinal);
        foreach (var spec in orderedCallbackSpecs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var exportedCallback = CallbackInterfaceAnalyzer.ExtractCallbackInterface(
                spec,
                callbackSpecsByFullName,
                extractedCallbacksByFullName,
                registry,
                diagnostics);
            if (exportedCallback is not null)
            {
                extractedCallbacksByFullName[spec.CSharpFullName] = exportedCallback;
                callbackInterfaces.Add(exportedCallback);
            }
            else
            {
                registry.UnregisterCallbackInterfaceStub(spec.CSharpFullName);
            }
        }

        // Phase 3: Extract [assembly: SwiftStatic(...)] and class-level [SwiftStatic(...)]
        ExtractSwiftStaticExports(
            compilation, staticHolders, symbolPrefix, registry, methods, properties, events, usedEntryPoints, processedMethodSymbols, processedPropertySymbols, processedEventSymbols, diagnostics);

        // Phase 4: Extract direct [SwiftExport] classes, methods, properties, and events
        ExtractDirectSwiftExports(
            exportTargetTypes, symbolPrefix, registry, methods, properties, events, usedEntryPoints, processedMethodSymbols, processedPropertySymbols, processedEventSymbols, diagnostics);

        if (methods.Count == 0 && properties.Count == 0 && events.Count == 0 && objects.Count == 0 && callbackInterfaces.Count == 0)
        {
            return new GenerationResult(module: null, diagnostics.ToEquatableArray());
        }

        cancellationToken.ThrowIfCancellationRequested();

        methods = SwiftNaming.NormalizeAsyncMethodNames(methods);
        methods.Sort((a, b) => string.CompareOrdinal(a.EntryPoint, b.EntryPoint));
        properties.Sort((a, b) => string.CompareOrdinal(PropertyExtractor.GetSortKey(a), PropertyExtractor.GetSortKey(b)));
        events.Sort((a, b) => string.CompareOrdinal(a.EntryPoint, b.EntryPoint));
        objects.Sort((a, b) => string.CompareOrdinal(a.SwiftName, b.SwiftName));
        callbackInterfaces.Sort((a, b) => string.CompareOrdinal(a.SwiftName, b.SwiftName));

        var (enums, dtos, unions) = DataFlowAnalyzer.ComputeDirectionalTypes(registry, methods, properties, events, objects, callbackInterfaces);

        var module = new ExportedModule(
            assemblyName,
            symbolPrefix,
            enums,
            dtos,
            unions,
            objects.ToEquatableArray(),
            callbackInterfaces.ToEquatableArray(),
            methods.ToEquatableArray(),
            properties.ToEquatableArray(),
            events.ToEquatableArray());

        return new GenerationResult(module, diagnostics.ToEquatableArray());
    }

    /// <summary>
    /// Computes the metadata name of <paramref name="symbol"/> (or its declaring type for method and event symbols)
    /// suitable for <see cref="Compilation.GetTypeByMetadataName(string)"/>, without retaining the symbol itself.
    /// </summary>
    /// <param name="symbol">The attributed type, method, or event symbol.</param>
    /// <returns>The metadata name of the owning type, or <see langword="null"/> if unavailable.</returns>
    private static string? GetTargetTypeMetadataName(ISymbol? symbol)
    {
        var type = symbol as INamedTypeSymbol ?? symbol?.ContainingType;
        if (type is null) return null;

        var typeChain = new Stack<string>();
        for (var current = type; current is not null; current = current.ContainingType)
        {
            typeChain.Push(current.MetadataName);
        }

        string nestedName = string.Join("+", typeChain);
        var ns = type.ContainingNamespace;
        return ns is null || ns.IsGlobalNamespace
            ? nestedName
            : $"{ns.ToDisplayString()}.{nestedName}";
    }

    /// <summary>
    /// Deduplicates and ordinally sorts collected metadata names into a value-equatable array.
    /// </summary>
    /// <param name="names">Raw metadata names collected from syntax providers.</param>
    /// <returns>A sorted, deduplicated <see cref="EquatableArray{T}"/> of non-null metadata names.</returns>
    private static EquatableArray<string> DeduplicateAndSort(ImmutableArray<string?> names)
    {
        if (names.IsDefaultOrEmpty)
        {
            return EquatableArray<string>.Empty;
        }

        var unique = new SortedSet<string>(StringComparer.Ordinal);
        foreach (string? name in names)
        {
            if (!string.IsNullOrEmpty(name))
            {
                unique.Add(name!);
            }
        }

        return unique.Count == 0 ? EquatableArray<string>.Empty : unique.ToEquatableArray();
    }

    /// <summary>
    /// Resolves pure-value type metadata names back to <see cref="INamedTypeSymbol"/> instances in <paramref name="compilation"/>,
    /// falling back to an assembly namespace index only for file-local types unsupported by <see cref="Compilation.GetTypeByMetadataName(string)"/>.
    /// </summary>
    /// <param name="compilation">The compilation to query.</param>
    /// <param name="metadataNames">The deduplicated metadata names to resolve.</param>
    /// <param name="assemblyTypeFallback">Lazily populated index of all types in <see cref="Compilation.Assembly"/>.</param>
    /// <returns>The resolved <see cref="INamedTypeSymbol"/> list.</returns>
    private static List<INamedTypeSymbol> ResolveTargetTypes(
        Compilation compilation,
        EquatableArray<string> metadataNames,
        ref Dictionary<string, INamedTypeSymbol>? assemblyTypeFallback)
    {
        var resolved = new List<INamedTypeSymbol>(metadataNames.Length);
        foreach (string metadataName in metadataNames)
        {
            var type = compilation.GetTypeByMetadataName(metadataName);
            if (type is null)
            {
                assemblyTypeFallback ??= BuildAssemblyTypeIndex(compilation.Assembly);
                assemblyTypeFallback.TryGetValue(metadataName, out type);
            }

            if (type is not null)
            {
                resolved.Add(type);
            }
        }

        return resolved;
    }

    /// <summary>
    /// Indexes all named types declared directly in <paramref name="assembly"/> by metadata name
    /// as a fallback for file-local types not returned by <see cref="Compilation.GetTypeByMetadataName(string)"/>.
    /// </summary>
    /// <param name="assembly">The source assembly symbol to index.</param>
    /// <returns>A dictionary mapping metadata names to their <see cref="INamedTypeSymbol"/>.</returns>
    private static Dictionary<string, INamedTypeSymbol> BuildAssemblyTypeIndex(IAssemblySymbol assembly)
    {
        var index = new Dictionary<string, INamedTypeSymbol>(StringComparer.Ordinal);

        void VisitNamespace(INamespaceSymbol ns)
        {
            foreach (var type in ns.GetTypeMembers())
            {
                VisitType(type);
            }

            foreach (var childNs in ns.GetNamespaceMembers())
            {
                VisitNamespace(childNs);
            }
        }

        void VisitType(INamedTypeSymbol type)
        {
            string? metadataName = GetTargetTypeMetadataName(type);
            if (!string.IsNullOrEmpty(metadataName) && !index.ContainsKey(metadataName!))
            {
                index[metadataName!] = type;
            }

            foreach (var nested in type.GetTypeMembers())
            {
                VisitType(nested);
            }
        }

        VisitNamespace(assembly.GlobalNamespace);
        return index;
    }

    /// <summary>
    /// Discovers all assembly-level and type-level <c>[SwiftObject]</c> declarations, validates target types,
    /// and pre-registers them in <paramref name="registry"/>.
    /// </summary>
    /// <param name="compilation">The compilation whose assembly attributes are scanned.</param>
    /// <param name="objectHolders">Type symbols carrying type-level <c>[SwiftObject]</c> attributes.</param>
    /// <param name="registry">The type registry receiving object stubs prior to signature resolution.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting invalid object declarations.</param>
    /// <returns>The deduplicated list of discovered <see cref="ObjectSpec"/> entries.</returns>
    private static List<ObjectSpec> CollectObjectSpecs(
        Compilation compilation,
        List<INamedTypeSymbol> objectHolders,
        TypeRegistry registry,
        DiagnosticCollector diagnostics)
    {
        var objectSpecs = new List<ObjectSpec>();
        var seenObjectTypes = new HashSet<string>(StringComparer.Ordinal);

        void CollectAttribute(AttributeData attribute, INamedTypeSymbol? declaringHolder)
        {
            if (attribute.AttributeClass?.ToDisplayString() != WellKnownTypes.SwiftObjectAttribute) return;

            Location? location = attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation()
                ?? declaringHolder?.Locations.FirstOrDefault();

            INamedTypeSymbol? targetType;
            if (attribute.ConstructorArguments.Length > 0)
            {
                targetType = attribute.ConstructorArguments[0].Value as INamedTypeSymbol;
            }
            else
            {
                if (declaringHolder is null)
                {
                    diagnostics.Report(
                        DiagnosticDescriptors.InvalidSwiftObject,
                        location,
                        compilation.AssemblyName ?? "assembly",
                        "parameterless [SwiftObject] can only be applied directly to a class or interface; specify [SwiftObject(typeof(MyType))] otherwise");
                    return;
                }
                targetType = declaringHolder;
            }

            if (targetType is null) return;

            location ??= targetType.Locations.FirstOrDefault();

            if (targetType.IsStatic)
            {
                diagnostics.Report(
                    DiagnosticDescriptors.InvalidSwiftObject,
                    location,
                    targetType.ToDisplayString(),
                    "target type cannot be a static class; use [SwiftStatic] or [SwiftExport] instead");
                return;
            }

            if (targetType.IsValueType || targetType.TypeKind is not (TypeKind.Class or TypeKind.Interface))
            {
                diagnostics.Report(
                    DiagnosticDescriptors.InvalidSwiftObject,
                    location,
                    targetType.ToDisplayString(),
                    "target type must be a non-static class or interface");
                return;
            }

            if (targetType.IsUnboundGenericType
                || (targetType.IsGenericType && targetType.TypeArguments.Any(a => a.TypeKind == TypeKind.TypeParameter)))
            {
                diagnostics.Report(
                    DiagnosticDescriptors.InvalidSwiftObject,
                    location,
                    targetType.ToDisplayString(),
                    "target type must be a closed class or interface");
                return;
            }

            string fullName = targetType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            if (!seenObjectTypes.Add(fullName)) return;

            bool isInterface = targetType.TypeKind == TypeKind.Interface;
            string swiftName = SymbolMetadata.GetNamedStringArgument(attribute, "Name")
                ?? SwiftNaming.DefaultSwiftNameForType(targetType);
            registry.RegisterObjectStub(fullName, swiftName, isInterface, location);
            objectSpecs.Add(new ObjectSpec(targetType, attribute, fullName, swiftName));
        }

        foreach (var attribute in compilation.Assembly.GetAttributes())
        {
            CollectAttribute(attribute, declaringHolder: null);
        }

        foreach (var holder in objectHolders)
        {
            foreach (var attribute in holder.GetAttributes())
            {
                CollectAttribute(attribute, declaringHolder: holder);
            }
        }

        return objectSpecs;
    }

    /// <summary>
    /// Discovers all assembly-level and type-level <c>[SwiftProtocol]</c> declarations,
    /// validates they target closed interfaces without conflicting with <c>[SwiftObject]</c>,
    /// and pre-registers them in <paramref name="registry"/>.
    /// </summary>
    /// <param name="compilation">The compilation whose assembly attributes are scanned.</param>
    /// <param name="callbackHolders">Type symbols carrying type-level <c>[SwiftProtocol]</c> attributes.</param>
    /// <param name="registry">The type registry receiving reverse-interface stubs prior to signature resolution.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting invalid protocol declarations.</param>
    /// <returns>The deduplicated list of discovered <see cref="CallbackInterfaceSpec"/> entries.</returns>
    private static List<CallbackInterfaceSpec> CollectCallbackInterfaceSpecs(
        Compilation compilation,
        List<INamedTypeSymbol> callbackHolders,
        TypeRegistry registry,
        DiagnosticCollector diagnostics)
    {
        var specs = new List<CallbackInterfaceSpec>();
        var seenTypes = new HashSet<string>(StringComparer.Ordinal);

        void CollectAttribute(AttributeData attribute, INamedTypeSymbol? declaringHolder)
        {
            if (attribute.AttributeClass?.ToDisplayString() != WellKnownTypes.SwiftProtocolAttribute) return;

            Location? location = attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation()
                ?? declaringHolder?.Locations.FirstOrDefault();

            INamedTypeSymbol? targetType;
            if (attribute.ConstructorArguments.Length > 0)
            {
                targetType = attribute.ConstructorArguments[0].Value as INamedTypeSymbol;
            }
            else
            {
                if (declaringHolder is null || declaringHolder.TypeKind != TypeKind.Interface)
                {
                    diagnostics.Report(
                        DiagnosticDescriptors.InvalidSwiftProtocol,
                        location,
                        declaringHolder?.ToDisplayString() ?? compilation.AssemblyName ?? "assembly",
                        "parameterless [SwiftProtocol] can only be applied directly to an interface; specify [SwiftProtocol(typeof(IMyInterface))] otherwise");
                    return;
                }
                targetType = declaringHolder;
            }

            if (targetType is null) return;

            location ??= targetType.Locations.FirstOrDefault();

            if (targetType.TypeKind != TypeKind.Interface
                || targetType.IsUnboundGenericType
                || (targetType.IsGenericType && targetType.TypeArguments.Any(a => a.TypeKind == TypeKind.TypeParameter)))
            {
                diagnostics.Report(
                    DiagnosticDescriptors.InvalidSwiftProtocol,
                    location,
                    targetType.ToDisplayString(),
                    "target type must be a closed interface");
                return;
            }

            string fullName = targetType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            if (!seenTypes.Add(fullName)) return;

            if (registry.IsRegisteredObject(fullName))
            {
                diagnostics.Report(
                    DiagnosticDescriptors.InvalidSwiftProtocol,
                    location,
                    targetType.ToDisplayString(),
                    "interface cannot be decorated with both [SwiftObject] and [SwiftProtocol]");
                return;
            }

            string swiftName = SymbolMetadata.GetNamedStringArgument(attribute, "Name")
                ?? SwiftNaming.DefaultSwiftNameForType(targetType);
            registry.RegisterCallbackInterfaceStub(fullName, swiftName, location);
            specs.Add(new CallbackInterfaceSpec(targetType, attribute, fullName, swiftName, location));
        }

        foreach (var attribute in compilation.Assembly.GetAttributes())
        {
            CollectAttribute(attribute, declaringHolder: null);
        }

        foreach (var holder in callbackHolders)
        {
            foreach (var attribute in holder.GetAttributes())
            {
                CollectAttribute(attribute, declaringHolder: holder);
            }
        }

        return specs;
    }

    /// <summary>
    /// Discovers all assembly-level and type-level <c>[SwiftUnion]</c> declarations and registers their specifications in <paramref name="registry"/>.
    /// </summary>
    /// <param name="compilation">The compilation whose assembly attributes are scanned.</param>
    /// <param name="unionHolders">Type symbols carrying <c>[SwiftUnion]</c> attributes.</param>
    /// <param name="registry">The type registry receiving union specifications.</param>
    private static void RegisterUnionSpecs(
        Compilation compilation,
        List<INamedTypeSymbol> unionHolders,
        TypeRegistry registry)
    {
        void CollectAttribute(AttributeData attribute)
        {
            if (attribute.AttributeClass?.ToDisplayString() != WellKnownTypes.SwiftUnionAttribute) return;
            if (attribute.ConstructorArguments.Length < 2 || attribute.ConstructorArguments[0].Value is not INamedTypeSymbol baseType) return;

            var variants = new List<INamedTypeSymbol>();
            var variantsArg = attribute.ConstructorArguments[1];
            if (variantsArg.Kind == TypedConstantKind.Array && !variantsArg.IsNull)
            {
                foreach (var item in variantsArg.Values)
                {
                    if (item.Value is INamedTypeSymbol variantType)
                    {
                        variants.Add(variantType);
                    }
                }
            }

            string swiftName = SymbolMetadata.GetNamedStringArgument(attribute, "Name")
                ?? SwiftNaming.DefaultSwiftNameForType(baseType);
            Location? location = attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation()
                ?? baseType.Locations.FirstOrDefault();
            registry.RegisterUnionSpec(baseType, swiftName, variants, location);
        }

        foreach (var attribute in compilation.Assembly.GetAttributes())
        {
            CollectAttribute(attribute);
        }

        foreach (var holder in unionHolders)
        {
            foreach (var attribute in holder.GetAttributes())
            {
                CollectAttribute(attribute);
            }
        }
    }

    /// <summary>
    /// Extracts static methods, static properties, and static events exported via assembly-level and class-level <c>[SwiftStatic]</c> attributes.
    /// </summary>
    /// <param name="compilation">The compilation whose assembly attributes are scanned.</param>
    /// <param name="staticHolders">Classes decorated with <c>[SwiftStatic]</c>.</param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="registry">The type registry used to resolve signatures.</param>
    /// <param name="methods">The output collection receiving extracted methods.</param>
    /// <param name="properties">The output collection receiving extracted static properties.</param>
    /// <param name="events">The output collection receiving extracted static events.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry point names to prevent collisions.</param>
    /// <param name="processedMethodSymbols">Set of already extracted method symbols to prevent duplicate exports.</param>
    /// <param name="processedPropertySymbols">Set of already extracted property symbols to prevent duplicate exports.</param>
    /// <param name="processedEventSymbols">Set of already extracted event symbols to prevent duplicate exports.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting extraction errors.</param>
    private static void ExtractSwiftStaticExports(
        Compilation compilation,
        List<INamedTypeSymbol> staticHolders,
        string symbolPrefix,
        TypeRegistry registry,
        List<ExportedMethod> methods,
        List<ExportedStaticProperty> properties,
        List<ExportedEvent> events,
        HashSet<string> usedEntryPoints,
        HashSet<ISymbol> processedMethodSymbols,
        HashSet<ISymbol> processedPropertySymbols,
        HashSet<ISymbol> processedEventSymbols,
        DiagnosticCollector diagnostics)
    {
        void ProcessAttribute(AttributeData attribute, INamedTypeSymbol? declaringHolder)
        {
            if (attribute.AttributeClass?.ToDisplayString() != WellKnownTypes.SwiftStaticAttribute) return;

            Location? location = attribute.ApplicationSyntaxReference?.GetSyntax().GetLocation()
                ?? declaringHolder?.Locations.FirstOrDefault();

            INamedTypeSymbol? targetType;
            if (attribute.ConstructorArguments.Length > 0)
            {
                targetType = attribute.ConstructorArguments[0].Value as INamedTypeSymbol;
            }
            else
            {
                if (declaringHolder is null)
                {
                    diagnostics.Report(
                        DiagnosticDescriptors.InvalidSwiftStatic,
                        location,
                        compilation.AssemblyName ?? "assembly",
                        "parameterless [SwiftStatic] can only be applied directly to a class or struct; specify [SwiftStatic(typeof(MyType))] otherwise");
                    return;
                }
                targetType = declaringHolder;
            }

            if (targetType is null) return;

            location ??= targetType.Locations.FirstOrDefault();

            if (targetType.TypeKind is not (TypeKind.Class or TypeKind.Struct))
            {
                diagnostics.Report(
                    DiagnosticDescriptors.InvalidSwiftStatic,
                    location,
                    targetType.ToDisplayString(),
                    "target type must be a class or struct");
                return;
            }

            if (targetType.IsUnboundGenericType
                || (targetType.IsGenericType && targetType.TypeArguments.Any(a => a.TypeKind == TypeKind.TypeParameter)))
            {
                diagnostics.Report(
                    DiagnosticDescriptors.InvalidSwiftStatic,
                    location,
                    targetType.ToDisplayString(),
                    "target type must be a closed type");
                return;
            }

            MethodExtractor.ExtractSwiftStaticAttribute(
                targetType, attribute, symbolPrefix, registry, methods, usedEntryPoints, processedMethodSymbols, diagnostics);
            PropertyExtractor.ExtractSwiftStaticAttribute(
                targetType, attribute, symbolPrefix, registry, properties, usedEntryPoints, processedPropertySymbols, diagnostics);
            EventExtractor.ExtractSwiftStaticAttribute(
                targetType, attribute, symbolPrefix, registry, events, usedEntryPoints, processedEventSymbols, diagnostics);
        }

        foreach (var attribute in compilation.Assembly.GetAttributes())
        {
            ProcessAttribute(attribute, declaringHolder: null);
        }

        foreach (var holder in staticHolders)
        {
            foreach (var attribute in holder.GetAttributes())
            {
                ProcessAttribute(attribute, declaringHolder: holder);
            }
        }
    }

    /// <summary>
    /// Extracts static classes, static methods, static properties, and static events directly decorated with <c>[SwiftExport]</c>.
    /// </summary>
    /// <param name="exportTargetTypes">Type symbols decorated with or containing <c>[SwiftExport]</c> members.</param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="registry">The type registry used to resolve signatures.</param>
    /// <param name="methods">The output collection receiving extracted methods.</param>
    /// <param name="properties">The output collection receiving extracted static properties.</param>
    /// <param name="events">The output collection receiving extracted static events.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry point names to prevent collisions.</param>
    /// <param name="processedMethodSymbols">Set of already extracted method symbols to prevent duplicate exports.</param>
    /// <param name="processedPropertySymbols">Set of already extracted property symbols to prevent duplicate exports.</param>
    /// <param name="processedEventSymbols">Set of already extracted event symbols to prevent duplicate exports.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting extraction errors.</param>
    private static void ExtractDirectSwiftExports(
        List<INamedTypeSymbol> exportTargetTypes,
        string symbolPrefix,
        TypeRegistry registry,
        List<ExportedMethod> methods,
        List<ExportedStaticProperty> properties,
        List<ExportedEvent> events,
        HashSet<string> usedEntryPoints,
        HashSet<ISymbol> processedMethodSymbols,
        HashSet<ISymbol> processedPropertySymbols,
        HashSet<ISymbol> processedEventSymbols,
        DiagnosticCollector diagnostics)
    {
        foreach (var typeSymbol in exportTargetTypes)
        {
            var typeAttribute = SymbolMetadata.GetSwiftExportAttribute(typeSymbol);
            if (typeAttribute is not null)
            {
                if (typeSymbol.DeclaredAccessibility != Accessibility.Public || !typeSymbol.IsStatic)
                {
                    diagnostics.Report(
                        DiagnosticDescriptors.MustBePublicStatic,
                        typeSymbol.Locations.FirstOrDefault(),
                        typeSymbol.Name);
                }
                else
                {
                    string? typeSwiftName = SymbolMetadata.GetNamedStringArgument(typeAttribute, "Name");
                    foreach (var member in typeSymbol.GetMembers().OfType<IMethodSymbol>())
                    {
                        if (member.MethodKind != MethodKind.Ordinary) continue;
                        if (member.DeclaredAccessibility != Accessibility.Public || !member.IsStatic) continue;
                        if (SymbolMetadata.HasIgnoreAttribute(member)) continue;
                        if (!processedMethodSymbols.Add(member)) continue;

                        var methodAttribute = SymbolMetadata.GetSwiftExportAttribute(member);
                        MethodExtractor.ExtractStaticMethod(
                            member,
                            methodAttribute,
                            typeSwiftName,
                            symbolPrefix,
                            registry,
                            methods,
                            usedEntryPoints,
                            diagnostics);
                    }

                    foreach (var property in typeSymbol.GetMembers().OfType<IPropertySymbol>())
                    {
                        if (property.DeclaredAccessibility != Accessibility.Public || !property.IsStatic || property.IsIndexer) continue;
                        if (!PropertyExtractor.HasPublicGetter(property) && !PropertyExtractor.HasPublicSetter(property)) continue;
                        if (SymbolMetadata.HasIgnoreAttribute(property)) continue;
                        if (!processedPropertySymbols.Add(property)) continue;

                        var propertyAttribute = SymbolMetadata.GetSwiftExportAttribute(property);
                        PropertyExtractor.ExtractStaticProperty(
                            property,
                            propertyAttribute,
                            typeSwiftName,
                            symbolPrefix,
                            registry,
                            properties,
                            usedEntryPoints,
                            diagnostics);
                    }

                    foreach (var evt in typeSymbol.GetMembers().OfType<IEventSymbol>())
                    {
                        if (evt.DeclaredAccessibility != Accessibility.Public || !evt.IsStatic) continue;
                        if (!EventExtractor.HasPublicAccessors(evt)) continue;
                        if (SymbolMetadata.HasIgnoreAttribute(evt)) continue;
                        if (!processedEventSymbols.Add(evt)) continue;

                        var eventAttribute = SymbolMetadata.GetSwiftExportAttribute(evt);
                        EventExtractor.ExtractStaticEvent(
                            evt,
                            eventAttribute,
                            typeSwiftName,
                            symbolPrefix,
                            registry,
                            events,
                            usedEntryPoints,
                            diagnostics);
                    }
                }
            }

            foreach (var member in typeSymbol.GetMembers().OfType<IMethodSymbol>())
            {
                var methodAttribute = SymbolMetadata.GetSwiftExportAttribute(member);
                if (methodAttribute is null) continue;
                if (!processedMethodSymbols.Add(member)) continue;

                MethodExtractor.ExtractStaticMethod(
                    member,
                    methodAttribute,
                    typeSwiftNameOverride: null,
                    symbolPrefix,
                    registry,
                    methods,
                    usedEntryPoints,
                    diagnostics);
            }

            foreach (var property in typeSymbol.GetMembers().OfType<IPropertySymbol>())
            {
                var propertyAttribute = SymbolMetadata.GetSwiftExportAttribute(property);
                if (propertyAttribute is null) continue;
                if (!processedPropertySymbols.Add(property)) continue;

                PropertyExtractor.ExtractStaticProperty(
                    property,
                    propertyAttribute,
                    typeSwiftNameOverride: null,
                    symbolPrefix,
                    registry,
                    properties,
                    usedEntryPoints,
                    diagnostics);
            }

            foreach (var evt in typeSymbol.GetMembers().OfType<IEventSymbol>())
            {
                var eventAttribute = SymbolMetadata.GetSwiftExportAttribute(evt);
                if (eventAttribute is null) continue;
                if (!processedEventSymbols.Add(evt)) continue;

                EventExtractor.ExtractStaticEvent(
                    evt,
                    eventAttribute,
                    typeSwiftNameOverride: null,
                    symbolPrefix,
                    registry,
                    events,
                    usedEntryPoints,
                    diagnostics);
            }
        }
    }
}
