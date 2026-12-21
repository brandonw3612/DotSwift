using DotSwift.Tool.Models;

namespace DotSwift.Tool.Generators.Swift;

/// <summary>
/// Indexed lookup catalog over an <see cref="ExportManifest"/>'s DTOs, polymorphic unions, and stateful objects,
/// providing recursive graph queries used during Swift code generation (object containment, throwing writes,
/// direct enum layout recursion, and protocol/constructor inheritance checks).
/// </summary>
internal sealed class SwiftTypeCatalog
{
    /// <summary>Gets the root export manifest.</summary>
    public ExportManifest Manifest { get; }

    /// <summary>Gets exported DTOs indexed by Swift struct name.</summary>
    public Dictionary<string, ExportedDtoManifest> Dtos { get; }

    /// <summary>Gets exported polymorphic unions indexed by Swift enum name.</summary>
    public Dictionary<string, ExportedUnionManifest> Unions { get; }

    /// <summary>Gets exported stateful objects and protocols indexed by Swift type name.</summary>
    public Dictionary<string, ExportedObjectManifest> Objects { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="SwiftTypeCatalog"/> class from <paramref name="manifest"/>.
    /// </summary>
    /// <param name="manifest">The export manifest to index.</param>
    public SwiftTypeCatalog(ExportManifest manifest)
    {
        Manifest = manifest;
        Dtos = manifest.Dtos.ToDictionary(d => d.Name, StringComparer.Ordinal);
        Unions = manifest.Unions.ToDictionary(u => u.Name, StringComparer.Ordinal);
        Objects = manifest.Objects.ToDictionary(o => o.Name, StringComparer.Ordinal);
    }

    /// <summary>
    /// Determines whether <paramref name="dto"/> directly or transitively contains any stateful <c>Object</c> handle,
    /// which restricts Swift conformances to <c>Sendable</c> and makes <c>_dotSwiftWrite</c> throwing.
    /// </summary>
    /// <param name="dto">The DTO descriptor to inspect.</param>
    /// <returns><see langword="true"/> if an object handle is reachable from <paramref name="dto"/>; otherwise, <see langword="false"/>.</returns>
    public bool DtoContainsObject(ExportedDtoManifest dto)
        => DtoContainsObject(dto, new HashSet<string>(StringComparer.Ordinal));

    /// <summary>
    /// Determines whether <paramref name="union"/> directly or transitively contains any stateful <c>Object</c> handle.
    /// </summary>
    /// <param name="union">The polymorphic union descriptor to inspect.</param>
    /// <returns><see langword="true"/> if an object handle is reachable from any variant; otherwise, <see langword="false"/>.</returns>
    public bool UnionContainsObject(ExportedUnionManifest union)
        => UnionContainsObject(union, new HashSet<string>(StringComparer.Ordinal));

    /// <summary>
    /// Determines whether <paramref name="dto"/> directly or transitively contains any Swift delegate or reverse callback interface.
    /// </summary>
    /// <param name="dto">The DTO descriptor to inspect.</param>
    /// <returns><see langword="true"/> if a callback or reverse interface is reachable from <paramref name="dto"/>; otherwise, <see langword="false"/>.</returns>
    public bool DtoContainsCallback(ExportedDtoManifest dto)
        => DtoContainsCallback(dto, new HashSet<string>(StringComparer.Ordinal));

    /// <summary>
    /// Determines whether <paramref name="union"/> directly or transitively contains any Swift delegate or reverse callback interface.
    /// </summary>
    /// <param name="union">The polymorphic union descriptor to inspect.</param>
    /// <returns><see langword="true"/> if a callback or reverse interface is reachable from any variant; otherwise, <see langword="false"/>.</returns>
    public bool UnionContainsCallback(ExportedUnionManifest union)
        => UnionContainsCallback(union, new HashSet<string>(StringComparer.Ordinal));

    /// <summary>
    /// Determines whether encoding a value of <paramref name="type"/> into <c>DotSwiftWireWriter</c> can throw in Swift
    /// (occurs if and only if encoding must borrow a stateful object handle).
    /// </summary>
    /// <param name="type">The type reference to check.</param>
    /// <returns><see langword="true"/> if wire serialization requires <c>try</c>; otherwise, <see langword="false"/>.</returns>
    public bool TypeWriteCanThrow(TypeRefManifest type)
        => TypeContainsObject(type, new HashSet<string>(StringComparer.Ordinal));

    /// <summary>
    /// Determines whether decoding <paramref name="dto"/> from <c>DotSwiftWireReader</c> can throw in Swift
    /// (occurs if and only if decoding may invoke <c>readURL()</c>).
    /// </summary>
    /// <param name="dto">The DTO descriptor to inspect.</param>
    /// <returns><see langword="true"/> if decoding <paramref name="dto"/> requires <c>try</c>; otherwise, <see langword="false"/>.</returns>
    public bool DtoReadCanThrow(ExportedDtoManifest dto)
        => DtoContainsUri(dto, new HashSet<string>(StringComparer.Ordinal));

    /// <summary>
    /// Determines whether decoding <paramref name="union"/> from <c>DotSwiftWireReader</c> can throw in Swift
    /// (occurs if and only if decoding may invoke <c>readURL()</c>).
    /// </summary>
    /// <param name="union">The polymorphic union descriptor to inspect.</param>
    /// <returns><see langword="true"/> if decoding <paramref name="union"/> requires <c>try</c>; otherwise, <see langword="false"/>.</returns>
    public bool UnionReadCanThrow(ExportedUnionManifest union)
        => UnionContainsUri(union, new HashSet<string>(StringComparer.Ordinal));

    /// <summary>
    /// Determines whether decoding a value of <paramref name="type"/> from <c>DotSwiftWireReader</c> can throw in Swift
    /// (occurs if and only if decoding may invoke <c>readURL()</c>).
    /// </summary>
    /// <param name="type">The type reference to check.</param>
    /// <returns><see langword="true"/> if wire deserialization requires <c>try</c>; otherwise, <see langword="false"/>.</returns>
    public bool TypeReadCanThrow(TypeRefManifest type)
        => TypeContainsUri(type, new HashSet<string>(StringComparer.Ordinal));

    /// <summary>
    /// Gets the fewest bytes a value of <paramref name="type"/> can occupy on the wire: its exact size when fixed,
    /// or just its length prefix, element count, or tag when variable.
    /// </summary>
    /// <param name="type">The type descriptor to measure.</param>
    /// <returns>A lower bound used to reserve writer capacity for collections.</returns>
    public int MinWireSize(TypeRefManifest type) => MinWireSize(type, new HashSet<string>(StringComparer.Ordinal));

    private int MinWireSize(TypeRefManifest type, HashSet<string> visiting)
    {
        switch (type.Kind)
        {
            case "Enum":
                return type.UnderlyingType is null ? 1 : MinWireSize(new TypeRefManifest { Kind = type.UnderlyingType }, visiting);
            case "Dto":
                // A DTO that directly requires itself has no finite size; any lower bound will do.
                if (type.Name is null || !Dtos.TryGetValue(type.Name, out var dto) || !visiting.Add(type.Name)) return 0;
                int size = dto.Fields.Sum(field => MinWireSize(field.Type, visiting));
                visiting.Remove(type.Name);
                return size;
            case "Guid":
                return 16;
            case "Int64" or "UInt64" or "Double" or "DateTime" or "DateTimeOffset" or "TimeSpan" or "Object":
                return 8;
            case "Int32" or "UInt32" or "Float" or "String" or "Decimal" or "Uri" or "Data" or "List" or "Set" or "Dictionary" or "Union":
                return 4;
            case "Int16" or "UInt16":
                return 2;
            default:
                return 1;
        }
    }

    /// <summary>
    /// Detects whether a Swift value-type <c>enum</c> union directly embeds itself through
    /// inline struct or optional fields (requiring Swift <c>indirect enum</c> to break infinite value layout).
    /// Heap-backed containers (<c>Array</c>, <c>Set</c>, <c>Dictionary</c>) and <c>Object</c> handles break layout cycles.
    /// </summary>
    /// <param name="rootUnion">The union being emitted.</param>
    /// <returns><see langword="true"/> if the union must be declared as <c>indirect enum</c>; otherwise, <see langword="false"/>.</returns>
    public bool IsUnionDirectlyRecursive(ExportedUnionManifest rootUnion)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);

        bool ReachesRoot(TypeRefManifest type)
        {
            switch (type.Kind)
            {
                case "Optional":
                    return type.ElementType is not null && ReachesRoot(type.ElementType);
                case "Dto":
                    if (type.Name is null || !visited.Add("D:" + type.Name)) return false;
                    if (!Dtos.TryGetValue(type.Name, out var dto)) return false;
                    return dto.Fields.Any(field => ReachesRoot(field.Type));
                case "Union":
                    if (type.Name is null) return false;
                    if (string.Equals(type.Name, rootUnion.Name, StringComparison.Ordinal)) return true;
                    if (!visited.Add("U:" + type.Name)) return false;
                    if (!Unions.TryGetValue(type.Name, out var union)) return false;
                    return union.Variants.Any(variant => variant.PayloadType is not null && ReachesRoot(variant.PayloadType));
                default:
                    return false;
            }
        }

        return rootUnion.Variants.Any(variant => variant.PayloadType is not null && ReachesRoot(variant.PayloadType));
    }

    /// <summary>
    /// Determines whether any ancestor protocol refined by <paramref name="exportedObject"/> already declares <c>func dispose() throws</c>.
    /// </summary>
    /// <param name="exportedObject">The protocol descriptor to check.</param>
    /// <returns><see langword="true"/> if an ancestor protocol is already disposable; otherwise, <see langword="false"/>.</returns>
    public bool AnyAncestorProtocolIsDisposable(ExportedObjectManifest exportedObject)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);

        bool CheckProtocol(string protocolName)
        {
            if (!visited.Add(protocolName)) return false;
            if (!Objects.TryGetValue(protocolName, out var protocol)) return false;
            if (protocol.IsDisposable) return true;
            return protocol.ImplementedProtocols.Any(CheckProtocol);
        }

        return exportedObject.ImplementedProtocols.Any(CheckProtocol);
    }

    /// <summary>
    /// Determines whether any exported ancestor class of <paramref name="exportedObject"/> declares a constructor
    /// with the exact same Swift parameter labels and types as <paramref name="constructor"/>, requiring <c>override init</c>.
    /// </summary>
    /// <param name="exportedObject">The derived class descriptor.</param>
    /// <param name="constructor">The constructor to check against ancestor classes.</param>
    /// <returns><see langword="true"/> if the generated Swift initializer must include <c>override</c>; otherwise, <see langword="false"/>.</returns>
    public bool AncestorHasMatchingConstructor(
        ExportedObjectManifest exportedObject,
        ExportedObjectConstructorManifest constructor)
    {
        string targetSignature = SwiftFormatting.BuildConstructorSignature(constructor);
        string? currentBase = exportedObject.BaseObject;
        var visited = new HashSet<string>(StringComparer.Ordinal);

        while (!string.IsNullOrEmpty(currentBase) && visited.Add(currentBase))
        {
            if (!Objects.TryGetValue(currentBase, out var baseObject)) break;
            if (baseObject.Constructors.Any(c => SwiftFormatting.BuildConstructorSignature(c) == targetSignature))
            {
                return true;
            }
            currentBase = baseObject.BaseObject;
        }

        return false;
    }

    /// <summary>
    /// Cycle-safe recursive helper checking whether <paramref name="dto"/> reaches an <c>Object</c> handle.
    /// </summary>
    /// <param name="dto">The DTO descriptor to inspect.</param>
    /// <param name="visited">Set of already visited DTO/union keys.</param>
    /// <returns><see langword="true"/> if an object handle is reachable; otherwise, <see langword="false"/>.</returns>
    private bool DtoContainsObject(ExportedDtoManifest dto, HashSet<string> visited)
    {
        if (!visited.Add("D:" + dto.Name)) return false;
        return dto.Fields.Any(field => TypeContainsObject(field.Type, visited));
    }

    /// <summary>
    /// Cycle-safe recursive helper checking whether <paramref name="union"/> reaches an <c>Object</c> handle.
    /// </summary>
    /// <param name="union">The union descriptor to inspect.</param>
    /// <param name="visited">Set of already visited DTO/union keys.</param>
    /// <returns><see langword="true"/> if an object handle is reachable; otherwise, <see langword="false"/>.</returns>
    private bool UnionContainsObject(ExportedUnionManifest union, HashSet<string> visited)
    {
        if (!visited.Add("U:" + union.Name)) return false;
        return union.Variants.Any(variant => variant.PayloadType is not null && TypeContainsObject(variant.PayloadType, visited));
    }

    /// <summary>
    /// Cycle-safe recursive helper checking whether <paramref name="type"/> directly or indirectly contains an <c>Object</c> handle.
    /// </summary>
    /// <param name="type">The type reference to inspect.</param>
    /// <param name="visited">Set of already visited DTO/union keys.</param>
    /// <returns><see langword="true"/> if an object handle is reachable; otherwise, <see langword="false"/>.</returns>
    private bool TypeContainsObject(TypeRefManifest type, HashSet<string> visited) => type.Kind switch
    {
        "Object" => true,
        "Optional" or "List" or "Set" => type.ElementType is not null && TypeContainsObject(type.ElementType, visited),
        "Dictionary" =>
            (type.KeyType is not null && TypeContainsObject(type.KeyType, visited))
            || (type.ValueType is not null && TypeContainsObject(type.ValueType, visited)),
        "Dto" => type.Name is not null && Dtos.TryGetValue(type.Name, out var nestedDto) && DtoContainsObject(nestedDto, visited),
        "Union" => type.Name is not null && Unions.TryGetValue(type.Name, out var nestedUnion) && UnionContainsObject(nestedUnion, visited),
        _ => false
    };

    private bool DtoContainsCallback(ExportedDtoManifest dto, HashSet<string> visited)
    {
        if (!visited.Add("D:" + dto.Name)) return false;
        return dto.Fields.Any(field => TypeContainsCallback(field.Type, visited));
    }

    private bool UnionContainsCallback(ExportedUnionManifest union, HashSet<string> visited)
    {
        if (!visited.Add("U:" + union.Name)) return false;
        return union.Variants.Any(variant => variant.PayloadType is not null && TypeContainsCallback(variant.PayloadType, visited));
    }

    private bool TypeContainsCallback(TypeRefManifest type, HashSet<string> visited) => type.Kind switch
    {
        "Delegate" or "CallbackInterface" => true,
        "Optional" or "List" or "Set" => type.ElementType is not null && TypeContainsCallback(type.ElementType, visited),
        "Dictionary" =>
            (type.KeyType is not null && TypeContainsCallback(type.KeyType, visited))
            || (type.ValueType is not null && TypeContainsCallback(type.ValueType, visited)),
        "Dto" => type.Name is not null && Dtos.TryGetValue(type.Name, out var nestedDto) && DtoContainsCallback(nestedDto, visited),
        "Union" => type.Name is not null && Unions.TryGetValue(type.Name, out var nestedUnion) && UnionContainsCallback(nestedUnion, visited),
        _ => false
    };

    private bool DtoContainsUri(ExportedDtoManifest dto, HashSet<string> visited)
    {
        if (!visited.Add("D:" + dto.Name)) return false;
        return dto.Fields.Any(field => TypeContainsUri(field.Type, visited));
    }

    private bool UnionContainsUri(ExportedUnionManifest union, HashSet<string> visited)
    {
        if (!visited.Add("U:" + union.Name)) return false;
        return union.Variants.Any(variant => variant.PayloadType is not null && TypeContainsUri(variant.PayloadType, visited));
    }

    private bool TypeContainsUri(TypeRefManifest type, HashSet<string> visited) => type.Kind switch
    {
        "Uri" => true,
        "Optional" or "List" or "Set" => type.ElementType is not null && TypeContainsUri(type.ElementType, visited),
        "Dictionary" =>
            (type.KeyType is not null && TypeContainsUri(type.KeyType, visited))
            || (type.ValueType is not null && TypeContainsUri(type.ValueType, visited)),
        "Dto" => type.Name is not null && Dtos.TryGetValue(type.Name, out var nestedDto) && DtoContainsUri(nestedDto, visited),
        "Union" => type.Name is not null && Unions.TryGetValue(type.Name, out var nestedUnion) && UnionContainsUri(nestedUnion, visited),
        _ => false
    };
}
