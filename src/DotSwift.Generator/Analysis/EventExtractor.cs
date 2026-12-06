using System.Collections.Immutable;
using DotSwift.Generator.Diagnostics;
using DotSwift.Generator.Models;
using Microsoft.CodeAnalysis;

namespace DotSwift.Generator.Analysis;

/// <summary>
/// Extracts and validates exported C# <c>event</c> declarations from <c>[SwiftStatic]</c>, <c>[SwiftExport]</c>,
/// and <c>[SwiftObject]</c> types, mapping their delegate signatures into Swift <c>AsyncThrowingStream</c> payloads.
/// </summary>
internal static class EventExtractor
{
    /// <summary>
    /// Extracts all eligible public static events from the target type specified by a <c>[SwiftStatic]</c> attribute,
    /// applying optional <c>Include</c>, <c>Exclude</c>, and <c>[SwiftIgnore]</c> filters.
    /// </summary>
    /// <param name="attribute">The <c>[SwiftStatic]</c> attribute data.</param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="registry">The type registry used to resolve payload types.</param>
    /// <param name="events">The output list receiving extracted events.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry points to prevent collisions.</param>
    /// <param name="processedEventSymbols">Set of already processed event symbols to avoid duplicate exports.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting extraction errors.</param>
    public static void ExtractSwiftStaticAttribute(
        AttributeData attribute,
        string symbolPrefix,
        TypeRegistry registry,
        List<ExportedEvent> events,
        HashSet<string> usedEntryPoints,
        HashSet<ISymbol> processedEventSymbols,
        DiagnosticCollector diagnostics)
    {
        if (attribute.ConstructorArguments.Length == 0
            || attribute.ConstructorArguments[0].Value is not INamedTypeSymbol targetType)
            return;

        string? typeSwiftName = SymbolMetadata.GetNamedStringArgument(attribute, "Name");
        HashSet<string>? includedNames = SymbolMetadata.GetNamedStringArrayArgument(attribute, "Include");
        HashSet<string>? excludedNames = SymbolMetadata.GetNamedStringArrayArgument(attribute, "Exclude");

        foreach (var evt in targetType.GetMembers().OfType<IEventSymbol>())
        {
            if (evt.DeclaredAccessibility != Accessibility.Public || !evt.IsStatic || evt.IsAbstract) continue;
            if (!HasPublicAccessors(evt)) continue;
            if (SymbolMetadata.HasIgnoreAttribute(evt)) continue;
            if (includedNames is not null && !includedNames.Contains(evt.Name)) continue;
            if (excludedNames is not null && excludedNames.Contains(evt.Name)) continue;
            if (!processedEventSymbols.Add(evt)) continue;

            var eventAttribute = SymbolMetadata.GetSwiftExportAttribute(evt);
            ExtractStaticEvent(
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

    /// <summary>
    /// Validates and extracts a top-level static event marked with <c>[SwiftExport]</c> or discovered via <c>[SwiftStatic]</c>.
    /// Reports <see cref="DiagnosticDescriptors.MustBePublicStatic"/> (<c>DSW002</c>) if the event is not public and static.
    /// </summary>
    /// <param name="evt">The Roslyn event symbol to extract.</param>
    /// <param name="eventAttribute">Optional <c>[SwiftExport]</c> attribute directly on <paramref name="evt"/>.</param>
    /// <param name="typeSwiftNameOverride">Optional Swift container name overriding the declaring type's default Swift name.</param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="registry">The type registry used to resolve payload types.</param>
    /// <param name="events">The output list receiving the extracted <see cref="ExportedEvent"/>.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry points.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting extraction errors.</param>
    public static void ExtractStaticEvent(
        IEventSymbol evt,
        AttributeData? eventAttribute,
        string? typeSwiftNameOverride,
        string symbolPrefix,
        TypeRegistry registry,
        List<ExportedEvent> events,
        HashSet<string> usedEntryPoints,
        DiagnosticCollector diagnostics)
    {
        if (evt.DeclaredAccessibility != Accessibility.Public || !evt.IsStatic || !HasPublicAccessors(evt))
        {
            diagnostics.Report(
                DiagnosticDescriptors.MustBePublicStatic,
                evt.Locations.FirstOrDefault(),
                evt.Name);
            return;
        }

        string typeSwiftName = !string.IsNullOrWhiteSpace(typeSwiftNameOverride)
            ? typeSwiftNameOverride!
            : SymbolMetadata.GetTypeSwiftName(evt.ContainingType);

        ExtractEventCore(
            evt,
            eventAttribute,
            typeSwiftName,
            contextName: $"{evt.ContainingType.Name}.{evt.Name}",
            symbolPrefix,
            registry,
            events,
            usedEntryPoints,
            diagnostics);
    }

    /// <summary>
    /// Extracts an instance or static event belonging to an exported stateful object or protocol.
    /// </summary>
    /// <param name="evt">The Roslyn event symbol to extract.</param>
    /// <param name="eventAttribute">Optional <c>[SwiftExport]</c> attribute on <paramref name="evt"/>.</param>
    /// <param name="objectSwiftName">The Swift name of the owning stateful object or protocol.</param>
    /// <param name="symbolPrefix">The module-level C ABI symbol prefix.</param>
    /// <param name="registry">The type registry used to resolve payload types.</param>
    /// <param name="events">The output list receiving the extracted <see cref="ExportedEvent"/>.</param>
    /// <param name="usedEntryPoints">Set of allocated C ABI entry points.</param>
    /// <param name="diagnostics">The diagnostic collector for reporting extraction errors.</param>
    public static void ExtractObjectMemberEvent(
        IEventSymbol evt,
        AttributeData? eventAttribute,
        string objectSwiftName,
        string symbolPrefix,
        TypeRegistry registry,
        List<ExportedEvent> events,
        HashSet<string> usedEntryPoints,
        DiagnosticCollector diagnostics)
    {
        ExtractEventCore(
            evt,
            eventAttribute,
            objectSwiftName,
            contextName: $"{evt.ContainingType.Name}.{evt.Name}",
            symbolPrefix,
            registry,
            events,
            usedEntryPoints,
            diagnostics);
    }

    /// <summary>
    /// Returns <see langword="true"/> if both the <c>add</c> and <c>remove</c> accessors of <paramref name="evt"/>
    /// are publicly accessible.
    /// </summary>
    /// <param name="evt">The Roslyn event symbol to inspect.</param>
    /// <returns><see langword="true"/> if both accessors are public; otherwise, <see langword="false"/>.</returns>
    public static bool HasPublicAccessors(IEventSymbol evt)
        => evt.AddMethod is { DeclaredAccessibility: Accessibility.Public }
           && evt.RemoveMethod is { DeclaredAccessibility: Accessibility.Public };

    private static void ExtractEventCore(
        IEventSymbol evt,
        AttributeData? eventAttribute,
        string containingTypeSwiftName,
        string contextName,
        string symbolPrefix,
        TypeRegistry registry,
        List<ExportedEvent> events,
        HashSet<string> usedEntryPoints,
        DiagnosticCollector diagnostics)
    {
        Location? eventLocation = evt.Locations.FirstOrDefault();

        if (evt.Type is not INamedTypeSymbol { TypeKind: TypeKind.Delegate, DelegateInvokeMethod: IMethodSymbol invoke } delegateType)
        {
            diagnostics.Report(
                DiagnosticDescriptors.UnsupportedType,
                eventLocation,
                evt.Type.ToDisplayString(),
                contextName);
            return;
        }

        if (invoke.ReturnType.SpecialType != SpecialType.System_Void)
        {
            diagnostics.Report(
                DiagnosticDescriptors.UnsupportedType,
                eventLocation,
                evt.Type.ToDisplayString(),
                contextName);
            return;
        }

        // Detect standard EventHandler / EventHandler<T> and custom (object? sender, TEventArgs e) patterns
        bool hasSenderParameter = false;
        bool hasIgnoredEventArgsParameter = false;
        int payloadStartIndex = 0;

        string nonAnnotatedDelegateDisplay = delegateType.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString();
        string originalDelegateDisplay = delegateType.OriginalDefinition.ToDisplayString();

        if (nonAnnotatedDelegateDisplay == WellKnownTypes.EventHandler)
        {
            hasSenderParameter = true;
            hasIgnoredEventArgsParameter = true;
            payloadStartIndex = 2;
        }
        else if (originalDelegateDisplay == WellKnownTypes.GenericEventHandler && invoke.Parameters.Length == 2)
        {
            hasSenderParameter = true;
            string argTypeDisplay = invoke.Parameters[1].Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString();
            if (argTypeDisplay == WellKnownTypes.EventArgs)
            {
                hasIgnoredEventArgsParameter = true;
                payloadStartIndex = 2;
            }
            else
            {
                payloadStartIndex = 1;
            }
        }
        else if (invoke.Parameters.Length == 2
                 && invoke.Parameters[0].Type.SpecialType == SpecialType.System_Object
                 && invoke.Parameters[0].RefKind == RefKind.None)
        {
            hasSenderParameter = true;
            string argTypeDisplay = invoke.Parameters[1].Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString();
            if (argTypeDisplay == WellKnownTypes.EventArgs)
            {
                hasIgnoredEventArgsParameter = true;
                payloadStartIndex = 2;
            }
            else
            {
                payloadStartIndex = 1;
            }
        }

        int payloadCount = invoke.Parameters.Length - payloadStartIndex;
        bool isSystemAction = delegateType.ContainingNamespace?.ToDisplayString() == "System"
                              && delegateType.Name == "Action";

        var payloadBuilder = ImmutableArray.CreateBuilder<ExportedEventParameter>(payloadCount);
        for (int i = payloadStartIndex; i < invoke.Parameters.Length; i++)
        {
            var parameter = invoke.Parameters[i];
            if (!SymbolMetadata.TryValidateParameterModifier(
                parameter,
                contextName,
                eventLocation,
                diagnostics,
                out bool isInParameter))
            {
                return;
            }

            if (!registry.TryResolve(
                parameter.Type,
                allowVoid: false,
                requireConstructible: false,
                eventLocation,
                $"{contextName}.{parameter.Name}",
                out var payloadType))
            {
                return;
            }

            string? swiftLabel = null;
            if (payloadCount >= 2 && !isSystemAction && !string.IsNullOrWhiteSpace(parameter.Name) && parameter.Name != "_")
            {
                swiftLabel = SwiftNaming.ToLowerCamelCase(parameter.Name);
            }

            payloadBuilder.Add(new ExportedEventParameter(
                parameter.Name,
                swiftLabel,
                payloadType,
                isInParameter));
        }

        string containingTypeFullName = evt.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string? explicitSwiftName = SymbolMetadata.GetNamedStringArgument(eventAttribute, "Name");
        string swiftEventName = !string.IsNullOrWhiteSpace(explicitSwiftName)
            ? explicitSwiftName!
            : SwiftNaming.ToLowerCamelCase(evt.Name);
        string? explicitEntryPoint = SymbolMetadata.GetNamedStringArgument(eventAttribute, "EntryPoint");
        string baseEntryPoint = !string.IsNullOrWhiteSpace(explicitEntryPoint)
            ? explicitEntryPoint!
            : $"{symbolPrefix}_{SwiftNaming.ToSnakeCase(containingTypeSwiftName)}_event_{SwiftNaming.ToSnakeCase(evt.Name)}";
        string entryPoint = SwiftNaming.AllocateUniqueEntryPoint(baseEntryPoint, usedEntryPoints);

        var nonNullableDelegate = delegateType.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
        string delegateTypeFullName = SymbolMetadata.FormatExactCSharpType(nonNullableDelegate);

        events.Add(new ExportedEvent(
            containingTypeFullName,
            containingTypeSwiftName,
            evt.Name,
            swiftEventName,
            delegateTypeFullName,
            hasSenderParameter,
            hasIgnoredEventArgsParameter,
            payloadBuilder.ToImmutable(),
            entryPoint,
            SymbolMetadata.ExtractDocSummary(evt)));
    }
}
