using System.Collections.Immutable;
using System.Globalization;
using DotSwift.Generator.Diagnostics;
using DotSwift.Generator.Models;
using Microsoft.CodeAnalysis;

namespace DotSwift.Generator.Analysis;

/// <summary>
/// Resolves .NET <see cref="ITypeSymbol"/> instances into DotSwift <see cref="TypeRef"/> descriptors,
/// registering discovered enums, DTOs, and polymorphic unions while enforcing Swift name uniqueness
/// and input deserialization constructibility.
/// </summary>
/// <param name="diagnostics">The diagnostic collector used to report diagnostics during resolution.</param>
internal sealed class TypeRegistry(DiagnosticCollector diagnostics)
{
    /// <summary>
    /// Deferred specification for a polymorphic union discovered via <c>[SwiftUnion]</c> or <c>[JsonDerivedType]</c>.
    /// </summary>
    /// <param name="baseType">The union base class or interface symbol.</param>
    /// <param name="swiftName">The target Swift enum name.</param>
    /// <param name="variants">The declared concrete variant symbols.</param>
    /// <param name="location">Source location used for reporting union diagnostics.</param>
    private sealed class UnionSpec(
        INamedTypeSymbol baseType,
        string swiftName,
        List<INamedTypeSymbol> variants,
        Location? location
    )
    {
        /// <summary>Gets the union base class or interface symbol.</summary>
        public INamedTypeSymbol BaseType { get; } = baseType;

        /// <summary>Gets the target Swift enum name.</summary>
        public string SwiftName { get; } = swiftName;

        /// <summary>Gets the list of declared variant symbols.</summary>
        public List<INamedTypeSymbol> Variants { get; } = variants;

        /// <summary>Gets the diagnostic source location for this union declaration.</summary>
        public Location? Location { get; } = location;
    }

    /// <summary>
    /// Raw Roslyn property or field candidate collected from a DTO type hierarchy prior to recursive type resolution.
    /// </summary>
    /// <param name="name">The C# property or field name.</param>
    /// <param name="type">The unresolved Roslyn member type.</param>
    /// <param name="canSetDirectly">Whether the member has a public setter or is a mutable public field.</param>
    /// <param name="location">Source location of the member declaration.</param>
    /// <param name="docComment">Optional XML doc summary.</param>
    private sealed class RawDtoMember(
        string name,
        ITypeSymbol type,
        bool canSetDirectly,
        Location? location,
        string? docComment)
    {
        /// <summary>Gets the C# member name.</summary>
        public string Name { get; } = name;

        /// <summary>Gets the unresolved Roslyn type symbol.</summary>
        public ITypeSymbol Type { get; } = type;

        /// <summary>Gets a value indicating whether the member can be assigned via an object initializer.</summary>
        public bool CanSetDirectly { get; } = canSetDirectly;

        /// <summary>Gets the member declaration location.</summary>
        public Location? Location { get; } = location;

        /// <summary>Gets the optional XML doc summary.</summary>
        public string? DocComment { get; } = docComment;
    }

    private readonly DiagnosticCollector _diagnostics = diagnostics;
    private readonly Dictionary<string, ExportedEnum> _enums = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ExportedDto> _dtos = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ExportedUnion> _unions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, UnionSpec> _unionSpecs = new(StringComparer.Ordinal);

    private readonly Dictionary<string, (string SwiftName, bool IsInterface)>
        _objectStubs = new(StringComparer.Ordinal);

    private readonly Dictionary<string, string>
        _callbackInterfaceStubs = new(StringComparer.Ordinal);

    private readonly HashSet<string>
        _failedCallbackInterfaces = new(StringComparer.Ordinal);

    private readonly Dictionary<string, string> _swiftNameOwners = new(StringComparer.Ordinal);
    private readonly HashSet<string> _visitingDtos = new(StringComparer.Ordinal);
    private readonly HashSet<string> _visitingUnions = new(StringComparer.Ordinal);

    /// <summary>Gets all enums registered during type resolution.</summary>
    public IEnumerable<ExportedEnum> Enums => _enums.Values;

    /// <summary>Gets all DTOs registered during type resolution.</summary>
    public IEnumerable<ExportedDto> Dtos => _dtos.Values;

    /// <summary>Gets all polymorphic unions registered during type resolution.</summary>
    public IEnumerable<ExportedUnion> Unions => _unions.Values;

    /// <summary>
    /// Pre-registers an exported stateful object or protocol so subsequent type lookups resolve it as
    /// <see cref="SwiftTypeKind.Object"/> rather than attempting to serialize it as a DTO.
    /// </summary>
    /// <param name="cSharpFullName">The fully qualified C# type name.</param>
    /// <param name="swiftName">The exported Swift class or protocol name.</param>
    /// <param name="isInterface">Whether the object type is a C# interface.</param>
    /// <param name="location">
    /// Source location reported if <paramref name="swiftName"/> collides with another exported type.
    /// </param>
    public void RegisterObjectStub(string cSharpFullName, string swiftName, bool isInterface, Location? location)
    {
        CheckSwiftNameCollision(swiftName, cSharpFullName, location);
        _objectStubs[cSharpFullName] = (swiftName, isInterface);
    }

    /// <summary>
    /// Pre-registers an exported <c>[SwiftProtocol]</c> reverse interface so subsequent type lookups resolve it as
    /// <see cref="SwiftTypeKind.CallbackInterface"/>.
    /// </summary>
    /// <param name="cSharpFullName">The fully qualified C# interface name.</param>
    /// <param name="swiftName">The exported Swift protocol name.</param>
    /// <param name="location">
    /// Source location reported if <paramref name="swiftName"/> collides with another exported type.
    /// </param>
    public void RegisterCallbackInterfaceStub(string cSharpFullName, string swiftName, Location? location)
    {
        CheckSwiftNameCollision(swiftName, cSharpFullName, location);
        _callbackInterfaceStubs[cSharpFullName] = swiftName;
    }

    /// <summary>
    /// Removes a previously registered <c>[SwiftProtocol]</c> stub when its member extraction fails validation,
    /// recording it as failed so downstream usages do not emit misleading secondary <c>DSW001</c> diagnostics
    /// or reference a non-existent proxy class.
    /// </summary>
    /// <param name="cSharpFullName">The fully qualified C# interface name to unregister.</param>
    public void UnregisterCallbackInterfaceStub(string cSharpFullName)
    {
        _callbackInterfaceStubs.Remove(cSharpFullName);
        _failedCallbackInterfaces.Add(cSharpFullName);
    }

    /// <summary>
    /// Returns whether <paramref name="cSharpFullName"/> is already registered as a <c>[SwiftObject]</c>.
    /// </summary>
    /// <param name="cSharpFullName">The fully qualified C# type name to look up.</param>
    /// <returns><see langword="true"/> if registered as a <c>[SwiftObject]</c>; otherwise, <see langword="false"/>.</returns>
    public bool IsRegisteredObject(string cSharpFullName) => _objectStubs.ContainsKey(cSharpFullName);

    /// <summary>
    /// Pre-registers an explicit <c>[SwiftUnion]</c> specification so references to <paramref name="baseType"/>
    /// resolve as <see cref="SwiftTypeKind.Union"/>.
    /// </summary>
    /// <param name="baseType">The union base class or interface symbol.</param>
    /// <param name="swiftName">The exported Swift enum name.</param>
    /// <param name="variants">The concrete variant type symbols belonging to the union.</param>
    /// <param name="location">Source location of the <c>[SwiftUnion]</c> attribute.</param>
    public void RegisterUnionSpec(
        INamedTypeSymbol baseType,
        string swiftName,
        List<INamedTypeSymbol> variants,
        Location? location
    )
    {
        string fullName = baseType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (!_unionSpecs.ContainsKey(fullName))
        {
            _unionSpecs[fullName] = new UnionSpec(baseType, swiftName, variants, location);
        }
    }

    /// <summary>
    /// Resolves <paramref name="type"/> into a DotSwift <see cref="TypeRef"/>, recursively registering
    /// any referenced enums, DTOs, or unions and emitting diagnostics on unsupported or non-constructible types.
    /// </summary>
    /// <param name="type">The Roslyn type symbol to resolve.</param>
    /// <param name="allowVoid">
    /// Whether <c>void</c> is permitted in this position (true for return values, false for parameters/fields).
    /// </param>
    /// <param name="requireConstructible">
    /// Whether any referenced DTO or union must be constructible in C# for Swift-to-.NET deserialization.
    /// </param>
    /// <param name="location">Source location used when reporting diagnostics.</param>
    /// <param name="contextName">
    /// Display name of the enclosing method, parameter, or property for error messages.
    /// </param>
    /// <param name="result">
    /// When this method returns <see langword="true"/>, contains the resolved <see cref="TypeRef"/>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if <paramref name="type"/> is supported and valid;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    public bool TryResolve(
        ITypeSymbol type,
        bool allowVoid,
        bool requireConstructible,
        Location? location,
        string contextName,
        out TypeRef result
    )
    {
        // 1. Nullable<T> (value-type optional)
        if (type is INamedTypeSymbol nullableValueType
            && nullableValueType.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
            && nullableValueType.TypeArguments.Length == 1)
        {
            if (!TryResolve(nullableValueType.TypeArguments[0], allowVoid: false,
                    requireConstructible, location, contextName, out var innerType)
               )
            {
                result = null!;
                return false;
            }

            result = new TypeRef(
                SwiftTypeKind.Optional,
                type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                isValueType: true,
                elementType: innerType
            );
            return true;
        }

        // 2. Nullable reference type (T?)
        if (!type.IsValueType && type.NullableAnnotation == NullableAnnotation.Annotated)
        {
            var nonNullableType = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
            if (!TryResolve(nonNullableType, allowVoid: false, requireConstructible, location, contextName,
                    out var innerType)
               )
            {
                result = null!;
                return false;
            }

            result = new TypeRef(
                SwiftTypeKind.Optional,
                type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                isValueType: false,
                elementType: innerType);
            return true;
        }

        // 3. Primitives, string, and well-known .NET built-in types
        if (SymbolMetadata.TryMapBuiltInType(type, allowVoid, out var builtInKind))
        {
            result = new TypeRef(
                builtInKind,
                type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                isValueType: type.IsValueType
            );
            return true;
        }

        // 4. Single-dimensional arrays (byte[] -> Data; T[] -> List)
        if (type is IArrayTypeSymbol arrayType && arrayType.Rank == 1)
        {
            if (arrayType.ElementType.SpecialType == SpecialType.System_Byte)
            {
                result = new TypeRef(
                    SwiftTypeKind.Data,
                    "byte[]",
                    isValueType: false,
                    listKind: CSharpListKind.Array
                );
                return true;
            }

            if (!TryResolve(arrayType.ElementType, allowVoid: false, requireConstructible, location, contextName,
                    out var elementType)
               )
            {
                result = null!;
                return false;
            }

            result = new TypeRef(
                SwiftTypeKind.List,
                type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                isValueType: false,
                listKind: CSharpListKind.Array,
                elementType: elementType
            );
            return true;
        }

        if (type is INamedTypeSymbol namedType)
        {
            return TryResolveNamedType(namedType, requireConstructible, location, contextName, out result);
        }

        _diagnostics.Report(
            DiagnosticDescriptors.UnsupportedType,
            location,
            type.ToDisplayString(),
            contextName
        );
        result = null!;
        return false;
    }

    /// <summary>
    /// Resolves a named type symbol across enums, delegates, generic collections/memory buffers, stateful object handles,
    /// reverse callback interfaces, polymorphic unions, and user-defined DTOs.
    /// </summary>
    /// <param name="namedType">The named type symbol to resolve.</param>
    /// <param name="requireConstructible">Whether deserialization constructibility must be enforced.</param>
    /// <param name="location">Source location for diagnostics.</param>
    /// <param name="contextName">Display name of the enclosing member.</param>
    /// <param name="result">When this method returns <see langword="true"/>, contains the resolved <see cref="TypeRef"/>.</param>
    /// <returns><see langword="true"/> if resolution succeeded; otherwise, <see langword="false"/>.</returns>
    private bool TryResolveNamedType(
        INamedTypeSymbol namedType,
        bool requireConstructible,
        Location? location,
        string contextName,
        out TypeRef result
    )
    {
        // 5. Enums
        if (namedType.TypeKind == TypeKind.Enum)
        {
            var exportedEnum = RegisterEnum(namedType, location);
            result = new TypeRef(
                SwiftTypeKind.Enum,
                exportedEnum.CSharpFullName,
                swiftName: exportedEnum.SwiftName,
                isValueType: true,
                underlyingKind: exportedEnum.UnderlyingKind
            );
            return true;
        }

        // 5b. Delegates (Action, Func, and custom delegates flowing from Swift to .NET)
        if (namedType.TypeKind == TypeKind.Delegate)
        {
            return TryResolveDelegateType(namedType, requireConstructible, location, contextName, out result);
        }

        // 6. Generic ReadOnlyMemory<byte>, Lists, Sets, and Dictionaries
        if (namedType.IsGenericType)
        {
            if (TryResolveGenericCollectionOrMemory(namedType, requireConstructible, location, contextName,
                    out bool recognizedGeneric, out result)
               )
            {
                return true;
            }

            if (recognizedGeneric)
            {
                result = null!;
                return false;
            }
        }

        // 7. Exported stateful object handle or reverse callback interface (checked before Union and DTO)
        string fullName = namedType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (_objectStubs.TryGetValue(fullName, out var objectStub))
        {
            result = new TypeRef(
                SwiftTypeKind.Object,
                fullName,
                swiftName: objectStub.SwiftName,
                isValueType: false,
                isInterfaceObject: objectStub.IsInterface
            );
            return true;
        }

        if (_failedCallbackInterfaces.Contains(fullName))
        {
            // Root-cause DSW007/DSW001 was already reported on the [SwiftProtocol] declaration.
            result = null!;
            return false;
        }

        if (_callbackInterfaceStubs.TryGetValue(fullName, out var callbackSwiftName))
        {
            if (!requireConstructible)
            {
                _diagnostics.Report(
                    DiagnosticDescriptors.UnsupportedType,
                    location,
                    namedType.ToDisplayString(),
                    contextName);
                result = null!;
                return false;
            }

            result = new TypeRef(
                SwiftTypeKind.CallbackInterface,
                fullName,
                swiftName: callbackSwiftName,
                isValueType: false
            );
            return true;
        }

        // 8. Polymorphic DTO union ([SwiftUnion] or [JsonDerivedType])
        if (_unionSpecs.TryGetValue(fullName, out var explicitUnionSpec))
        {
            return TryRegisterUnion(explicitUnionSpec, requireConstructible, location, out result);
        }

        if (SymbolMetadata.TryExtractJsonDerivedTypes(namedType, out var jsonDerivedTypes))
        {
            string defaultSwiftName = SwiftNaming.DefaultSwiftNameForType(namedType);
            string unionSwiftName = SymbolMetadata.GetNamedStringArgument(
                SymbolMetadata.GetSwiftExportAttribute(namedType),
                "Name") ?? defaultSwiftName;
            var implicitSpec = new UnionSpec(
                namedType,
                unionSwiftName,
                jsonDerivedTypes,
                namedType.Locations.FirstOrDefault()
            );
            _unionSpecs[fullName] = implicitSpec;
            return TryRegisterUnion(implicitSpec, requireConstructible, location, out result);
        }

        // 9. User-defined DTO (class / struct / record / record struct)
        if (IsCandidateDto(namedType))
        {
            return TryRegisterDto(namedType, requireConstructible, location, contextName, out result);
        }

        _diagnostics.Report(
            DiagnosticDescriptors.UnsupportedType,
            location,
            namedType.ToDisplayString(),
            contextName);
        result = null!;
        return false;
    }

    /// <summary>
    /// Attempts to resolve supported generic BCL containers (<c>ReadOnlyMemory&lt;byte&gt;</c>,
    /// <c>List&lt;T&gt;</c>/list interfaces, <c>HashSet&lt;T&gt;</c>/set interfaces,
    /// and <c>Dictionary&lt;K, V&gt;</c>/dictionary interfaces).
    /// </summary>
    /// <param name="namedType">The generic type symbol to inspect.</param>
    /// <param name="requireConstructible">Whether nested element/key/value types must be constructible.</param>
    /// <param name="location">Source location for diagnostics.</param>
    /// <param name="contextName">Display name of the enclosing member.</param>
    /// <param name="recognizedGeneric">
    /// Set to <see langword="true"/> when <paramref name="namedType"/> matched a supported generic container definition
    /// (even if resolving its type arguments failed).
    /// </param>
    /// <param name="result">
    /// When this method returns <see langword="true"/>, contains the resolved <see cref="TypeRef"/>.
    /// </param>
    /// <returns>
    /// <see langword="true"/> if the generic container and all its type arguments resolved cleanly;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    private bool TryResolveGenericCollectionOrMemory(
        INamedTypeSymbol namedType,
        bool requireConstructible,
        Location? location,
        string contextName,
        out bool recognizedGeneric,
        out TypeRef result
    )
    {
        string definitionName = namedType.OriginalDefinition.ToDisplayString();

        if (definitionName == WellKnownTypes.ReadOnlyMemory
            && namedType.TypeArguments[0].SpecialType == SpecialType.System_Byte)
        {
            recognizedGeneric = true;
            result = new TypeRef(
                SwiftTypeKind.Data,
                namedType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                isValueType: true,
                listKind: CSharpListKind.ReadOnlyMemory);
            return true;
        }

        if (definitionName is "System.Collections.Generic.HashSet<T>"
            or "System.Collections.Generic.ISet<T>"
            or "System.Collections.Generic.IReadOnlySet<T>")
        {
            recognizedGeneric = true;
            if (!TryResolve(namedType.TypeArguments[0], allowVoid: false, requireConstructible, location, contextName,
                    out var elementType))
            {
                result = null!;
                return false;
            }

            result = new TypeRef(
                SwiftTypeKind.Set,
                namedType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                isValueType: false,
                elementType: elementType);
            return true;
        }

        if (definitionName is "System.Collections.Generic.List<T>"
            or "System.Collections.Generic.IList<T>"
            or "System.Collections.Generic.IReadOnlyList<T>"
            or "System.Collections.Generic.ICollection<T>"
            or "System.Collections.Generic.IReadOnlyCollection<T>"
            or "System.Collections.Generic.IEnumerable<T>")
        {
            recognizedGeneric = true;
            if (!TryResolve(namedType.TypeArguments[0], allowVoid: false, requireConstructible, location, contextName,
                    out var elementType))
            {
                result = null!;
                return false;
            }

            var listKind = definitionName == "System.Collections.Generic.List<T>"
                ? CSharpListKind.List
                : CSharpListKind.InterfaceList;

            result = new TypeRef(
                SwiftTypeKind.List,
                namedType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                isValueType: false,
                listKind: listKind,
                elementType: elementType);
            return true;
        }

        if (definitionName is "System.Collections.Generic.Dictionary<TKey, TValue>"
            or "System.Collections.Generic.IDictionary<TKey, TValue>"
            or "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>")
        {
            recognizedGeneric = true;
            if (!TryResolve(namedType.TypeArguments[0], allowVoid: false, requireConstructible, location, contextName,
                    out var keyType)
                || !TryResolve(namedType.TypeArguments[1], allowVoid: false, requireConstructible, location,
                    contextName, out var valueType))
            {
                result = null!;
                return false;
            }

            result = new TypeRef(
                SwiftTypeKind.Dictionary,
                namedType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
                isValueType: false,
                keyType: keyType,
                valueType: valueType);
            return true;
        }

        recognizedGeneric = false;
        result = null!;
        return false;
    }

    /// <summary>
    /// Verifies that <paramref name="swiftName"/> is not already claimed by a different .NET type,
    /// reporting <see cref="DiagnosticDescriptors.SwiftNameCollision"/> (<c>DSW004</c>) on collision.
    /// </summary>
    /// <param name="swiftName">The target Swift type name.</param>
    /// <param name="cSharpFullName">
    /// The fully qualified C# name of the type claiming <paramref name="swiftName"/>.
    /// </param>
    /// <param name="location">Source location for the diagnostic if a collision occurs.</param>
    private void CheckSwiftNameCollision(string swiftName, string cSharpFullName, Location? location)
    {
        if (_swiftNameOwners.TryGetValue(swiftName, out string? existingOwner)
            && !string.Equals(existingOwner, cSharpFullName, StringComparison.Ordinal))
        {
            _diagnostics.Report(
                DiagnosticDescriptors.SwiftNameCollision,
                location,
                existingOwner.Replace("global::", string.Empty),
                cSharpFullName.Replace("global::", string.Empty),
                swiftName);
        }
        else
        {
            _swiftNameOwners[swiftName] = cSharpFullName;
        }
    }

    /// <summary>
    /// Registers a .NET enum type and extracts all constant members with their invariant raw value literals.
    /// </summary>
    /// <param name="enumType">The Roslyn enum type symbol.</param>
    /// <param name="location">Source location used for name collision diagnostics.</param>
    /// <returns>The existing or newly registered <see cref="ExportedEnum"/> descriptor.</returns>
    private ExportedEnum RegisterEnum(INamedTypeSymbol enumType, Location? location)
    {
        string fullName = enumType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        if (_enums.TryGetValue(fullName, out var existing))
        {
            return existing;
        }

        var underlyingKind = enumType.EnumUnderlyingType is not null
                             && SymbolMetadata.TryMapPrimitive(enumType.EnumUnderlyingType, allowVoid: false,
                                 out var kind)
            ? kind
            : SwiftTypeKind.Int32;

        var membersBuilder = ImmutableArray.CreateBuilder<ExportedEnumMember>();
        foreach (var field in enumType.GetMembers().OfType<IFieldSymbol>())
        {
            if (!field.IsConst || !field.HasConstantValue || field.ConstantValue is null) continue;
            string rawLiteral = Convert.ToString(field.ConstantValue, CultureInfo.InvariantCulture) ?? "0";
            membersBuilder.Add(new ExportedEnumMember(
                field.Name,
                SwiftNaming.ToLowerCamelCase(field.Name),
                rawLiteral,
                SymbolMetadata.ExtractDocSummary(field)));
        }

        string swiftName = SymbolMetadata.GetTypeSwiftName(enumType);
        CheckSwiftNameCollision(swiftName, fullName, location ?? enumType.Locations.FirstOrDefault());

        var exportedEnum = new ExportedEnum(
            fullName,
            swiftName,
            underlyingKind,
            membersBuilder.ToImmutable(),
            SymbolMetadata.ExtractDocSummary(enumType),
            isFlags: SymbolMetadata.HasFlagsAttribute(enumType));

        _enums[fullName] = exportedEnum;
        return exportedEnum;
    }

    /// <summary>
    /// Registers a user-defined DTO type, recursively resolving its members, planning its C# deserialization
    /// constructor strategy, and handling recursive DTO graphs safely.
    /// </summary>
    /// <param name="dtoType">The Roslyn symbol for the DTO type.</param>
    /// <param name="requireConstructible">
    /// Whether to report <c>DSW003</c> if this DTO or a nested DTO is not constructible.
    /// </param>
    /// <param name="location">Source location for diagnostics.</param>
    /// <param name="contextName">Display name of the enclosing member.</param>
    /// <param name="dtoRef">Receives the resolved <see cref="TypeRef"/> for the DTO.</param>
    /// <returns>
    /// <see langword="true"/> if registration and validation succeeded;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    private bool TryRegisterDto(
        INamedTypeSymbol dtoType,
        bool requireConstructible,
        Location? location,
        string contextName,
        out TypeRef dtoRef)
    {
        string fullName = dtoType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string swiftName = SwiftNaming.BuildDtoSwiftName(dtoType);

        dtoRef = new TypeRef(
            SwiftTypeKind.Dto,
            fullName,
            swiftName: swiftName,
            isValueType: dtoType.IsValueType);

        if (_dtos.TryGetValue(fullName, out var existing))
        {
            if (requireConstructible && !ValidateDtoConstructible(existing.CSharpFullName, location,
                    new HashSet<string>(StringComparer.Ordinal)))
            {
                return false;
            }
            if (!requireConstructible && DtoContainsSwiftCallback(existing.CSharpFullName,
                    new HashSet<string>(StringComparer.Ordinal)))
            {
                _diagnostics.Report(
                    DiagnosticDescriptors.UnsupportedType,
                    location,
                    dtoType.ToDisplayString(),
                    contextName);
                return false;
            }
            return true;
        }

        if (!_visitingDtos.Add(fullName))
        {
            // Recursive DTO reference (e.g., TreeNode -> List<TreeNode>)
            return true;
        }

        try
        {
            var rawMembers = CollectDtoMembers(dtoType);
            if (rawMembers.Count == 0)
            {
                _diagnostics.Report(
                    DiagnosticDescriptors.UnsupportedType,
                    location,
                    dtoType.ToDisplayString(),
                    contextName);
                return false;
            }

            var membersBuilder = ImmutableArray.CreateBuilder<ExportedDtoMember>(rawMembers.Count);
            foreach (var rawMember in rawMembers)
            {
                if (!TryResolve(
                        rawMember.Type,
                        allowVoid: false,
                        requireConstructible,
                        rawMember.Location ?? location,
                        $"{dtoType.Name}.{rawMember.Name}",
                        out var memberTypeRef))
                {
                    return false;
                }

                membersBuilder.Add(new ExportedDtoMember(
                    rawMember.Name,
                    SwiftNaming.ToLowerCamelCase(rawMember.Name),
                    memberTypeRef,
                    rawMember.CanSetDirectly,
                    rawMember.DocComment));
            }

            var members = membersBuilder.ToImmutable();
            bool canConstruct = TryPlanConstruction(
                dtoType,
                members,
                out var constructorMemberIndices,
                out var initializerMemberIndices);

            if (requireConstructible && !canConstruct)
            {
                _diagnostics.Report(
                    DiagnosticDescriptors.DtoNotConstructible,
                    location,
                    dtoType.ToDisplayString());
                return false;
            }

            CheckSwiftNameCollision(swiftName, fullName, location ?? dtoType.Locations.FirstOrDefault());

            string codecId = SwiftNaming.SanitizeIdentifier(fullName.Replace("global::", string.Empty));
            _dtos[fullName] = new ExportedDto(
                fullName,
                swiftName,
                codecId,
                dtoType.IsValueType,
                canConstruct,
                members,
                constructorMemberIndices,
                initializerMemberIndices,
                SymbolMetadata.ExtractDocSummary(dtoType));

            return true;
        }
        finally
        {
            _visitingDtos.Remove(fullName);
        }
    }

    /// <summary>
    /// Validates and registers a polymorphic DTO union from <paramref name="spec"/>, including payload-less marker
    /// variants, shared base property forwarding, and recursive union references.
    /// </summary>
    /// <param name="spec">The union specification to register.</param>
    /// <param name="requireConstructible">Whether every variant must be constructible for Swift-to-.NET input.</param>
    /// <param name="location">Source location for diagnostics.</param>
    /// <param name="unionRef">Receives the resolved <see cref="TypeRef"/> for the union.</param>
    /// <returns><see langword="true"/> if the union and all variants are valid; otherwise, <see langword="false"/>.</returns>
    private bool TryRegisterUnion(
        UnionSpec spec,
        bool requireConstructible,
        Location? location,
        out TypeRef unionRef)
    {
        string fullName = spec.BaseType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        string swiftName = spec.SwiftName;

        unionRef = new TypeRef(
            SwiftTypeKind.Union,
            fullName,
            swiftName: swiftName,
            isValueType: false);

        if (_unions.TryGetValue(fullName, out var existing))
        {
            if (requireConstructible && !ValidateUnionConstructible(existing.CSharpFullName, location,
                    new HashSet<string>(StringComparer.Ordinal)))
            {
                return false;
            }
            if (!requireConstructible && UnionContainsSwiftCallback(existing.CSharpFullName,
                    new HashSet<string>(StringComparer.Ordinal)))
            {
                _diagnostics.Report(
                    DiagnosticDescriptors.UnsupportedType,
                    location,
                    spec.BaseType.ToDisplayString(),
                    spec.BaseType.Name);
                return false;
            }
            return true;
        }

        if (!_visitingUnions.Add(fullName))
        {
            // Recursive union reference (e.g. FilterNode -> NotNode -> FilterNode)
            return true;
        }

        try
        {
            Location? diagnosticLocation = location ?? spec.Location ?? spec.BaseType.Locations.FirstOrDefault();

            if (spec.BaseType.TypeKind is not (TypeKind.Class or TypeKind.Interface)
                || spec.BaseType.IsStatic
                || spec.BaseType.IsUnboundGenericType)
            {
                _diagnostics.Report(
                    DiagnosticDescriptors.InvalidSwiftUnion,
                    diagnosticLocation,
                    spec.BaseType.ToDisplayString(),
                    "base type must be a non-static class or interface");
                return false;
            }

            if (spec.Variants.Count == 0)
            {
                _diagnostics.Report(
                    DiagnosticDescriptors.InvalidSwiftUnion,
                    diagnosticLocation,
                    spec.BaseType.ToDisplayString(),
                    "at least one concrete variant type must be specified");
                return false;
            }

            var variantsBuilder = ImmutableArray.CreateBuilder<ExportedUnionVariant>(spec.Variants.Count);
            var seenVariantFullNames = new HashSet<string>(StringComparer.Ordinal);
            var seenCaseNames = new HashSet<string>(StringComparer.Ordinal);
            bool allCanConstruct = true;
            int nextTag = 0;

            foreach (var variantType in spec.Variants)
            {
                string variantFullName = variantType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                if (!seenVariantFullNames.Add(variantFullName)) continue;

                if (variantType.TypeKind is not (TypeKind.Class or TypeKind.Struct)
                    || variantType.IsStatic
                    || variantType.IsAbstract
                    || variantType.IsUnboundGenericType
                    || (variantType.IsGenericType &&
                        variantType.TypeArguments.Any(a => a.TypeKind == TypeKind.TypeParameter)))
                {
                    _diagnostics.Report(
                        DiagnosticDescriptors.InvalidSwiftUnion,
                        diagnosticLocation,
                        spec.BaseType.ToDisplayString(),
                        $"variant '{variantType.ToDisplayString()}' must be a concrete non-static class or struct");
                    return false;
                }

                if (SymbolEqualityComparer.Default.Equals(variantType, spec.BaseType)
                    || !SymbolMetadata.IsAssignableTo(variantType, spec.BaseType))
                {
                    _diagnostics.Report(
                        DiagnosticDescriptors.InvalidSwiftUnion,
                        diagnosticLocation,
                        spec.BaseType.ToDisplayString(),
                        $"variant '{variantType.ToDisplayString()}' must derive from or implement '{spec.BaseType.ToDisplayString()}'");
                    return false;
                }

                string caseBaseName = SwiftNaming.ToLowerCamelCase(SwiftNaming.BuildDtoSwiftName(variantType));
                string caseName = caseBaseName;
                int suffix = 2;
                while (!seenCaseNames.Add(caseName))
                {
                    caseName = $"{caseBaseName}{suffix++}";
                }

                var rawMembers = CollectDtoMembers(variantType);
                TypeRef? payloadRef = null;
                bool variantCanConstruct;

                if (rawMembers.Count == 0)
                {
                    // Empty marker variant -> payload-less Swift enum case
                    var requiredMembers = SymbolMetadata.CollectRequiredMembers(variantType);
                    var publicParameterlessCtor = variantType.InstanceConstructors.FirstOrDefault(c =>
                        c.DeclaredAccessibility == Accessibility.Public && c.Parameters.Length == 0);
                    bool setsRequired = publicParameterlessCtor is not null
                        && SymbolMetadata.HasSetsRequiredMembersAttribute(publicParameterlessCtor);
                    variantCanConstruct = (variantType.IsValueType || publicParameterlessCtor is not null)
                                          && (requiredMembers.Count == 0 || setsRequired);
                    if (requireConstructible && !variantCanConstruct)
                    {
                        _diagnostics.Report(
                            DiagnosticDescriptors.DtoNotConstructible,
                            diagnosticLocation,
                            variantType.ToDisplayString());
                        return false;
                    }
                }
                else
                {
                    if (!TryRegisterDto(variantType, requireConstructible, diagnosticLocation,
                            $"{spec.BaseType.Name}.{variantType.Name}", out var dtoRef))
                    {
                        return false;
                    }

                    payloadRef = dtoRef;
                    variantCanConstruct = !_dtos.TryGetValue(variantFullName, out var registeredDto) ||
                                          registeredDto.CanConstruct;
                }

                if (!variantCanConstruct)
                {
                    allCanConstruct = false;
                }

                variantsBuilder.Add(new ExportedUnionVariant(
                    tag: nextTag++,
                    cSharpFullName: variantFullName,
                    swiftCaseName: caseName,
                    payloadType: payloadRef,
                    canConstruct: variantCanConstruct,
                    classDepth: SymbolMetadata.GetClassDepth(variantType),
                    docComment: SymbolMetadata.ExtractDocSummary(variantType)));
            }

            var variants = variantsBuilder.ToImmutable();
            var sharedProperties = CollectUnionSharedProperties(spec.BaseType, variants);

            CheckSwiftNameCollision(swiftName, fullName, diagnosticLocation);

            string codecId = SwiftNaming.SanitizeIdentifier(fullName.Replace("global::", string.Empty));
            _unions[fullName] = new ExportedUnion(
                fullName,
                swiftName,
                codecId,
                allCanConstruct,
                variants,
                sharedProperties,
                SymbolMetadata.ExtractDocSummary(spec.BaseType));

            return true;
        }
        finally
        {
            _visitingUnions.Remove(fullName);
        }
    }

    /// <summary>
    /// Finds readable public properties declared on <paramref name="baseType"/> (and its ancestors) that appear with
    /// an identical resolved type on every variant DTO so they can be forwarded as convenience properties on the Swift enum.
    /// </summary>
    /// <param name="baseType">The union base class or interface symbol.</param>
    /// <param name="variants">The registered variants of the union.</param>
    /// <returns>The immutable array of shared forwarding properties, or empty if any variant is payload-less.</returns>
    private ImmutableArray<ExportedUnionSharedProperty> CollectUnionSharedProperties(
        INamedTypeSymbol baseType,
        ImmutableArray<ExportedUnionVariant> variants)
    {
        if (variants.Length == 0 || variants.Any(v => v.PayloadType is null))
        {
            return ImmutableArray<ExportedUnionSharedProperty>.Empty;
        }

        var variantDtos = new List<ExportedDto>(variants.Length);
        foreach (var variant in variants)
        {
            if (!_dtos.TryGetValue(variant.PayloadType!.CSharpFullName, out var variantDto))
            {
                return ImmutableArray<ExportedUnionSharedProperty>.Empty;
            }
            variantDtos.Add(variantDto);
        }

        var baseMembers = new List<(string Name, string? Doc)>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        var scanTypes = new List<INamedTypeSymbol>();
        if (baseType.TypeKind == TypeKind.Interface)
        {
            scanTypes.Add(baseType);
            foreach (var iface in baseType.AllInterfaces)
            {
                if (iface.ToDisplayString() == WellKnownTypes.Disposable) continue;
                scanTypes.Add(iface);
            }
        }
        else
        {
            for (var current = baseType;
                 current is not null && current.SpecialType == SpecialType.None;
                 current = current.BaseType)
            {
                scanTypes.Add(current);
            }
            scanTypes.Reverse();
        }

        foreach (var scanType in scanTypes)
        {
            foreach (var member in scanType.GetMembers())
            {
                if (member.IsStatic || member.DeclaredAccessibility != Accessibility.Public) continue;
                if (member is IPropertySymbol property)
                {
                    if (property.IsIndexer || property.GetMethod is null ||
                        property.GetMethod.DeclaredAccessibility != Accessibility.Public) continue;
                    if (SymbolMetadata.HasIgnoreAttribute(property)) continue;
                    if (seenNames.Add(property.Name))
                    {
                        baseMembers.Add((property.Name, SymbolMetadata.ExtractDocSummary(property)));
                    }
                }
                else if (member is IFieldSymbol field)
                {
                    if (field.IsImplicitlyDeclared || field.IsConst ||
                        SymbolMetadata.HasIgnoreAttribute(field)) continue;
                    if (seenNames.Add(field.Name))
                    {
                        baseMembers.Add((field.Name, SymbolMetadata.ExtractDocSummary(field)));
                    }
                }
            }
        }

        var result = ImmutableArray.CreateBuilder<ExportedUnionSharedProperty>();
        foreach (var (name, doc) in baseMembers)
        {
            var firstMember = variantDtos[0].Members
                .FirstOrDefault(m => string.Equals(m.CSharpName, name, StringComparison.Ordinal));
            if (firstMember is null) continue;

            bool allMatch = true;
            for (int i = 1; i < variantDtos.Count; i++)
            {
                var candidate = variantDtos[i].Members
                    .FirstOrDefault(m => string.Equals(m.CSharpName, name, StringComparison.Ordinal));
                if (candidate is null || !Equals(candidate.Type, firstMember.Type))
                {
                    allMatch = false;
                    break;
                }
            }

            if (allMatch)
            {
                result.Add(new ExportedUnionSharedProperty(firstMember.SwiftName, firstMember.Type, doc));
            }
        }

        return result.ToImmutable();
    }

    /// <summary>
    /// Recursively verifies that an already-registered union and all its variant payloads can be constructed
    /// in C# when the union is later used in a Swift-to-.NET input position.
    /// </summary>
    /// <param name="unionFullName">The fully qualified C# name of the union.</param>
    /// <param name="location">Source location for reporting <c>DSW003</c>.</param>
    /// <param name="visited">Cycle-detection set of visited type keys.</param>
    /// <returns><see langword="true"/> if constructible; otherwise, <see langword="false"/>.</returns>
    private bool ValidateUnionConstructible(string unionFullName, Location? location, HashSet<string> visited)
    {
        if (!visited.Add("U:" + unionFullName)) return true;
        if (!_unions.TryGetValue(unionFullName, out var union)) return true;

        foreach (var variant in union.Variants)
        {
            if (!variant.CanConstruct)
            {
                _diagnostics.Report(
                    DiagnosticDescriptors.DtoNotConstructible,
                    location,
                    variant.CSharpFullName.Replace("global::", string.Empty));
                return false;
            }

            if (variant.PayloadType is not null && !ValidateTypeConstructible(variant.PayloadType, location, visited))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Recursively verifies that an already-registered DTO and all its nested member types can be constructed
    /// in C# when the DTO is later used in a Swift-to-.NET input position.
    /// </summary>
    /// <param name="dtoFullName">The fully qualified C# name of the DTO.</param>
    /// <param name="location">Source location for reporting <c>DSW003</c>.</param>
    /// <param name="visited">Cycle-detection set of visited type keys.</param>
    /// <returns><see langword="true"/> if constructible; otherwise, <see langword="false"/>.</returns>
    private bool ValidateDtoConstructible(string dtoFullName, Location? location, HashSet<string> visited)
    {
        if (!visited.Add(dtoFullName)) return true;
        if (!_dtos.TryGetValue(dtoFullName, out var dto)) return true;

        if (!dto.CanConstruct)
        {
            _diagnostics.Report(
                DiagnosticDescriptors.DtoNotConstructible,
                location,
                dto.CSharpFullName.Replace("global::", string.Empty));
            return false;
        }

        foreach (var member in dto.Members)
        {
            if (!ValidateTypeConstructible(member.Type, location, visited))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Dispatches recursive constructibility validation across container wrappers, nested DTOs, and unions.
    /// </summary>
    /// <param name="type">The type reference to validate.</param>
    /// <param name="location">Source location for reporting <c>DSW003</c>.</param>
    /// <param name="visited">Cycle-detection set of visited type keys.</param>
    /// <returns><see langword="true"/> if all reachable DTOs and unions are constructible; otherwise, <see langword="false"/>.</returns>
    private bool ValidateTypeConstructible(TypeRef type, Location? location, HashSet<string> visited)
    {
        return type.Kind switch
        {
            SwiftTypeKind.Optional or SwiftTypeKind.List or SwiftTypeKind.Set =>
                type.ElementType is null || ValidateTypeConstructible(type.ElementType, location, visited),
            SwiftTypeKind.Dictionary =>
                (type.KeyType is null || ValidateTypeConstructible(type.KeyType, location, visited))
                && (type.ValueType is null || ValidateTypeConstructible(type.ValueType, location, visited)),
            SwiftTypeKind.Dto => ValidateDtoConstructible(type.CSharpFullName, location, visited),
            SwiftTypeKind.Union => ValidateUnionConstructible(type.CSharpFullName, location, visited),
            _ => true
        };
    }

    /// <summary>
    /// Determines whether <paramref name="type"/> is an eligible concrete, closed, non-<c>System.*</c>
    /// class or struct that can be serialized by value as a DTO.
    /// </summary>
    /// <param name="type">The named type symbol to inspect.</param>
    /// <returns><see langword="true"/> if eligible as a DTO; otherwise, <see langword="false"/>.</returns>
    private static bool IsCandidateDto(INamedTypeSymbol type)
    {
        if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct)) return false;
        if (type.IsStatic || type.IsAbstract) return false;
        if (type.IsUnboundGenericType) return false;
        if (type.IsGenericType && type.TypeArguments.Any(a => a.TypeKind == TypeKind.TypeParameter)) return false;
        if (type.SpecialType != SpecialType.None) return false;

        string ns = type.ContainingNamespace?.ToDisplayString() ?? string.Empty;
        return ns != "System" && !ns.StartsWith("System.", StringComparison.Ordinal);
    }

    /// <summary>
    /// Collects all public non-ignored instance properties and fields from <paramref name="dtoType"/> and its base
    /// classes in base-to-derived declaration order.
    /// </summary>
    /// <param name="dtoType">The DTO type symbol to inspect.</param>
    /// <returns>The deduplicated list of raw DTO members.</returns>
    private static List<RawDtoMember> CollectDtoMembers(INamedTypeSymbol dtoType)
    {
        var hierarchy = new List<INamedTypeSymbol>();
        for (var current = dtoType;
             current is not null && current.SpecialType == SpecialType.None;
             current = current.BaseType)
        {
            hierarchy.Add(current);
        }
        hierarchy.Reverse();

        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        var members = new List<RawDtoMember>();

        foreach (var type in hierarchy)
        {
            foreach (var member in type.GetMembers())
            {
                if (member.IsStatic || member.DeclaredAccessibility != Accessibility.Public) continue;

                if (member is IPropertySymbol property)
                {
                    if (property.IsIndexer) continue;
                    if (property.GetMethod is null ||
                        property.GetMethod.DeclaredAccessibility != Accessibility.Public) continue;
                    if (SymbolMetadata.HasIgnoreAttribute(property)) continue;
                    if (!seenNames.Add(property.Name)) continue;

                    bool canSetDirectly = property.SetMethod is not null &&
                                          property.SetMethod.DeclaredAccessibility == Accessibility.Public;
                    members.Add(new RawDtoMember(
                        property.Name,
                        property.Type,
                        canSetDirectly,
                        property.Locations.FirstOrDefault(),
                        SymbolMetadata.ExtractDocSummary(property)));
                }
                else if (member is IFieldSymbol field)
                {
                    if (field.IsImplicitlyDeclared || field.IsConst) continue;
                    if (SymbolMetadata.HasIgnoreAttribute(field)) continue;
                    if (!seenNames.Add(field.Name)) continue;

                    members.Add(new RawDtoMember(
                        field.Name,
                        field.Type,
                        !field.IsReadOnly,
                        field.Locations.FirstOrDefault(),
                        SymbolMetadata.ExtractDocSummary(field)));
                }
            }
        }

        return members;
    }

    /// <summary>
    /// Plans how generated C# deserialization code will instantiate <paramref name="dtoType"/>:
    /// prefers a public parameterless constructor (or struct default) plus object initializers when all members are settable,
    /// otherwise selects the largest public constructor whose parameters match <paramref name="members"/> case-insensitively,
    /// while respecting C# <c>required</c> members and <c>[SetsRequiredMembers]</c>.
    /// </summary>
    /// <param name="dtoType">The DTO type symbol to instantiate.</param>
    /// <param name="members">The ordered DTO members.</param>
    /// <param name="constructorMemberIndices">
    /// Receives the indices into <paramref name="members"/> corresponding to constructor arguments,
    /// or empty when using the parameterless constructor.
    /// </param>
    /// <param name="initializerMemberIndices">
    /// Receives the indices into <paramref name="members"/> to assign in the C# object initializer block.
    /// </param>
    /// <returns><see langword="true"/> if a valid construction plan was found; otherwise, <see langword="false"/>.</returns>
    private static bool TryPlanConstruction(
        INamedTypeSymbol dtoType,
        ImmutableArray<ExportedDtoMember> members,
        out ImmutableArray<int> constructorMemberIndices,
        out ImmutableArray<int> initializerMemberIndices)
    {
        var requiredMembers = SymbolMetadata.CollectRequiredMembers(dtoType);
        var requiredMemberNames = new HashSet<string>(
            requiredMembers.Select(r => r.Member.Name),
            StringComparer.Ordinal);
        bool allRequiredMembersExportedAndSettable = requiredMembers.All(req =>
            req.IsPubliclySettable
            && members.Any(m => string.Equals(m.CSharpName, req.Member.Name, StringComparison.Ordinal) && m.CanSetDirectly));

        // Strategy A: Public parameterless constructor (or struct default ctor) + all members directly settable
        var publicParameterlessCtor = dtoType.InstanceConstructors.FirstOrDefault(c =>
            c.DeclaredAccessibility == Accessibility.Public && c.Parameters.Length == 0);
        bool paramlessSetsRequired = publicParameterlessCtor is not null
            && SymbolMetadata.HasSetsRequiredMembersAttribute(publicParameterlessCtor);

        if ((publicParameterlessCtor is not null || dtoType.IsValueType)
            && members.All(m => m.CanSetDirectly)
            && (requiredMembers.Count == 0 || paramlessSetsRequired || allRequiredMembersExportedAndSettable))
        {
            constructorMemberIndices = ImmutableArray<int>.Empty;
            var allIndices = ImmutableArray.CreateBuilder<int>(members.Length);
            for (int i = 0; i < members.Length; i++)
            {
                allIndices.Add(i);
            }
            initializerMemberIndices = allIndices.ToImmutable();
            return true;
        }

        // Strategy B: Best matching public constructor (handles positional records, immutable classes, and [SetsRequiredMembers])
        IMethodSymbol? bestConstructor = null;
        ImmutableArray<int> bestIndices = ImmutableArray<int>.Empty;
        ImmutableArray<int> bestInitializerIndices = ImmutableArray<int>.Empty;

        foreach (var constructor in dtoType.InstanceConstructors
                     .Where(c => c.DeclaredAccessibility == Accessibility.Public)
                     .OrderByDescending(c => c.Parameters.Length)
                     .ThenByDescending(SymbolMetadata.HasSetsRequiredMembersAttribute))
        {
            // Skip compiler-generated record copy constructors
            if (constructor.Parameters.Length == 1 &&
                SymbolEqualityComparer.Default.Equals(constructor.Parameters[0].Type, dtoType))
            {
                continue;
            }

            bool setsRequired = SymbolMetadata.HasSetsRequiredMembersAttribute(constructor);
            if (requiredMembers.Count > 0 && !setsRequired && !allRequiredMembersExportedAndSettable)
            {
                continue;
            }

            var matchedIndices = ImmutableArray.CreateBuilder<int>(constructor.Parameters.Length);
            var matchedSet = new HashSet<int>();
            bool allMatched = true;

            foreach (var parameter in constructor.Parameters)
            {
                int memberIndex = -1;
                for (int i = 0; i < members.Length; i++)
                {
                    if (string.Equals(members[i].CSharpName, parameter.Name, StringComparison.OrdinalIgnoreCase))
                    {
                        memberIndex = i;
                        break;
                    }
                }

                if (memberIndex < 0)
                {
                    allMatched = false;
                    break;
                }

                matchedIndices.Add(memberIndex);
                matchedSet.Add(memberIndex);
            }

            if (!allMatched) continue;

            var initIndices = ImmutableArray.CreateBuilder<int>();
            bool remainingSettable = true;
            for (int i = 0; i < members.Length; i++)
            {
                bool mustAssignRequired = !setsRequired && requiredMemberNames.Contains(members[i].CSharpName);
                if (!matchedSet.Contains(i))
                {
                    if (!members[i].CanSetDirectly)
                    {
                        remainingSettable = false;
                        break;
                    }
                    initIndices.Add(i);
                }
                else if (mustAssignRequired)
                {
                    initIndices.Add(i);
                }
            }

            if (remainingSettable)
            {
                bestConstructor = constructor;
                bestIndices = matchedIndices.ToImmutable();
                bestInitializerIndices = initIndices.ToImmutable();
                break;
            }
        }

        if (bestConstructor is not null)
        {
            constructorMemberIndices = bestIndices;
            initializerMemberIndices = bestInitializerIndices;
            return true;
        }

        constructorMemberIndices = ImmutableArray<int>.Empty;
        initializerMemberIndices = ImmutableArray<int>.Empty;
        return false;
    }

    /// <summary>
    /// Resolves a .NET delegate type (<c>Action</c>, <c>Func</c>, or custom <c>delegate</c>) flowing from Swift to .NET,
    /// supporting synchronous and asynchronous (<c>Task</c>/<c>ValueTask</c>) signatures with optional <c>CancellationToken</c>.
    /// </summary>
    /// <param name="delegateType">The Roslyn delegate type symbol to resolve.</param>
    /// <param name="requireConstructible">
    /// Must be <see langword="true"/> (delegates are only supported in Swift-to-.NET input positions).
    /// </param>
    /// <param name="location">Source location for diagnostics.</param>
    /// <param name="contextName">Display name of the enclosing member.</param>
    /// <param name="result">When this method returns <see langword="true"/>, contains the resolved delegate <see cref="TypeRef"/>.</param>
    /// <returns><see langword="true"/> if the delegate signature is supported; otherwise, <see langword="false"/>.</returns>
    private bool TryResolveDelegateType(
        INamedTypeSymbol delegateType,
        bool requireConstructible,
        Location? location,
        string contextName,
        out TypeRef result)
    {
        // Delegates are only supported in Swift -> .NET input positions (FromSwift).
        if (!requireConstructible)
        {
            _diagnostics.Report(
                DiagnosticDescriptors.UnsupportedType,
                location,
                delegateType.ToDisplayString(),
                contextName);
            result = null!;
            return false;
        }

        var invoke = delegateType.DelegateInvokeMethod;
        if (invoke is null
            || invoke.IsGenericMethod
            || SymbolMetadata.TryUnwrapAsyncStreamReturnType(invoke.ReturnType, out _))
        {
            _diagnostics.Report(
                DiagnosticDescriptors.UnsupportedType,
                location,
                delegateType.ToDisplayString(),
                contextName);
            result = null!;
            return false;
        }

        bool isAsync = SymbolMetadata.TryUnwrapAsyncReturnType(
            invoke.ReturnType,
            out ITypeSymbol? unwrappedAsyncReturn,
            out bool isValueTask);

        // Callback return value flows Swift -> .NET (FromSwift => requireConstructible: true)
        TypeRef returnType;
        if (isAsync && unwrappedAsyncReturn is null)
        {
            returnType = new TypeRef(SwiftTypeKind.Void, "void", isValueType: true);
        }
        else if (!TryResolve(
            isAsync ? unwrappedAsyncReturn! : invoke.ReturnType,
            allowVoid: true,
            requireConstructible: true,
            location,
            $"{contextName} return",
            out returnType))
        {
            result = null!;
            return false;
        }

        // Callback arguments flow .NET -> Swift (ToSwift => requireConstructible: false)
        var paramsBuilder = ImmutableArray.CreateBuilder<ExportedParameter>(invoke.Parameters.Length);
        foreach (var param in invoke.Parameters)
        {
            if (!SymbolMetadata.TryValidateParameterModifier(
                param,
                contextName,
                location,
                _diagnostics,
                out bool isInParameter))
            {
                result = null!;
                return false;
            }

            if (param.Type.ToDisplayString() == WellKnownTypes.CancellationToken)
            {
                if (!isAsync)
                {
                    _diagnostics.Report(
                        DiagnosticDescriptors.UnsupportedType,
                        location,
                        param.Type.ToDisplayString(),
                        $"{contextName}.{param.Name}");
                    result = null!;
                    return false;
                }

                paramsBuilder.Add(new ExportedParameter(
                    param.Name,
                    new TypeRef(
                        SwiftTypeKind.CancellationToken,
                        $"global::{WellKnownTypes.CancellationToken}",
                        isValueType: true),
                    isInParameter: isInParameter));
                continue;
            }

            if (!TryResolve(
                param.Type,
                allowVoid: false,
                requireConstructible: false,
                location,
                $"{contextName}.{param.Name}",
                out var paramType))
            {
                result = null!;
                return false;
            }

            paramsBuilder.Add(new ExportedParameter(
                param.Name,
                paramType,
                isInParameter: isInParameter));
        }

        result = new TypeRef(
            SwiftTypeKind.Delegate,
            SymbolMetadata.FormatExactCSharpType(delegateType),
            isValueType: false,
            delegateParameters: paramsBuilder.ToImmutable(),
            delegateReturnType: returnType,
            delegateIsAsync: isAsync,
            delegateIsValueTask: isValueTask);
        return true;
    }

    private bool DtoContainsSwiftCallback(string dtoFullName, HashSet<string> visited)
    {
        if (!visited.Add("D:" + dtoFullName)) return false;
        if (!_dtos.TryGetValue(dtoFullName, out var dto)) return false;
        return dto.Members.Any(m => TypeContainsSwiftCallback(m.Type, visited));
    }

    private bool UnionContainsSwiftCallback(string unionFullName, HashSet<string> visited)
    {
        if (!visited.Add("U:" + unionFullName)) return false;
        if (!_unions.TryGetValue(unionFullName, out var union)) return false;
        return union.Variants.Any(v => v.PayloadType is not null && TypeContainsSwiftCallback(v.PayloadType, visited));
    }

    private bool TypeContainsSwiftCallback(TypeRef type, HashSet<string> visited) => type.Kind switch
    {
        SwiftTypeKind.Delegate or SwiftTypeKind.CallbackInterface => true,
        SwiftTypeKind.Optional or SwiftTypeKind.List or SwiftTypeKind.Set =>
            type.ElementType is not null && TypeContainsSwiftCallback(type.ElementType, visited),
        SwiftTypeKind.Dictionary =>
            (type.KeyType is not null && TypeContainsSwiftCallback(type.KeyType, visited))
            || (type.ValueType is not null && TypeContainsSwiftCallback(type.ValueType, visited)),
        SwiftTypeKind.Dto => DtoContainsSwiftCallback(type.CSharpFullName, visited),
        SwiftTypeKind.Union => UnionContainsSwiftCallback(type.CSharpFullName, visited),
        _ => false
    };
}