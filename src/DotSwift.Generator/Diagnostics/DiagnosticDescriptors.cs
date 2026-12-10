using Microsoft.CodeAnalysis;

namespace DotSwift.Generator.Diagnostics;

/// <summary>
/// Defines all Roslyn <see cref="DiagnosticDescriptor"/> instances emitted by <see cref="SwiftExportGenerator"/>.
/// </summary>
internal static class DiagnosticDescriptors
{
    private const string Category = "DotSwift";

    /// <summary>
    /// Diagnostic <c>DSW001</c>: reported when an exported signature or DTO member uses a .NET type
    /// that cannot be marshaled across the DotSwift C ABI or binary wire protocol.
    /// </summary>
    public static readonly DiagnosticDescriptor UnsupportedType = new(
        id: "DSW001",
        title: "Unsupported SwiftExport type",
        messageFormat: "Type '{0}' on '{1}' is not supported by DotSwift",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <summary>
    /// Diagnostic <c>DSW002</c>: reported when a class, method, property, or event decorated with <c>[SwiftExport]</c>
    /// is not both <c>public</c> and <c>static</c>.
    /// </summary>
    public static readonly DiagnosticDescriptor MustBePublicStatic = new(
        id: "DSW002",
        title: "SwiftExport target must be public static",
        messageFormat: "'{0}' marked with [SwiftExport] must be public and static",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <summary>
    /// Diagnostic <c>DSW003</c>: reported when a DTO or union variant flowing from Swift to .NET
    /// lacks an accessible parameterless constructor with settable members or a matching public constructor.
    /// </summary>
    public static readonly DiagnosticDescriptor DtoNotConstructible = new(
        id: "DSW003",
        title: "DTO cannot be deserialized from Swift",
        messageFormat: "DTO type '{0}' used as an input parameter must have either a public parameterless constructor with settable properties or a matching public constructor",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <summary>
    /// Diagnostic <c>DSW004</c>: reported when two distinct .NET types map to the same exported Swift type name.
    /// </summary>
    public static readonly DiagnosticDescriptor SwiftNameCollision = new(
        id: "DSW004",
        title: "Duplicate Swift type name",
        messageFormat: "Multiple exported .NET types ('{0}' and '{1}') map to the same Swift name '{2}'. Use Name = \"...\" on [SwiftExport], [SwiftStatic], or [SwiftObject] to disambiguate.",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <summary>
    /// Diagnostic <c>DSW005</c>: reported when an exported method or constructor parameter uses an unsupported
    /// <c>ref</c> or <c>out</c> modifier (only by-value and <c>in</c> parameters are supported).
    /// </summary>
    public static readonly DiagnosticDescriptor UnsupportedParameterModifier = new(
        id: "DSW005",
        title: "Unsupported parameter modifier",
        messageFormat: "Parameter '{0}' on '{1}' uses unsupported '{2}' modifier; only by-value and 'in' parameters are supported by DotSwift",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <summary>
    /// Diagnostic <c>DSW006</c>: reported when a <c>[SwiftUnion]</c> or <c>[JsonDerivedType]</c> union definition
    /// has an invalid base type, zero variants, or a variant that is abstract or unrelated to the base type.
    /// </summary>
    public static readonly DiagnosticDescriptor InvalidSwiftUnion = new(
        id: "DSW006",
        title: "Invalid SwiftUnion definition",
        messageFormat: "Invalid [SwiftUnion] for '{0}': {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <summary>
    /// Diagnostic <c>DSW007</c>: reported when a <c>[SwiftProtocol]</c> reverse-interface definition targets a non-interface
    /// type, conflicts with <c>[SwiftObject]</c>, or declares unsupported interface members.
    /// </summary>
    public static readonly DiagnosticDescriptor InvalidSwiftProtocol = new(
        id: "DSW007",
        title: "Invalid SwiftProtocol definition",
        messageFormat: "Invalid [SwiftProtocol] for '{0}': {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <summary>
    /// Diagnostic <c>DSW008</c>: reported when a <c>[SwiftObject]</c> declaration is applied without a target type at
    /// assembly scope or targets an unsupported type such as a value type, static class, or open generic type.
    /// </summary>
    public static readonly DiagnosticDescriptor InvalidSwiftObject = new(
        id: "DSW008",
        title: "Invalid SwiftObject definition",
        messageFormat: "Invalid [SwiftObject] for '{0}': {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <summary>
    /// Diagnostic <c>DSW009</c>: reported when a <c>[SwiftStatic]</c> declaration is applied without a target type at
    /// assembly scope or targets an unsupported type such as an interface or open generic type.
    /// </summary>
    public static readonly DiagnosticDescriptor InvalidSwiftStatic = new(
        id: "DSW009",
        title: "Invalid SwiftStatic definition",
        messageFormat: "Invalid [SwiftStatic] for '{0}': {1}",
        category: Category,
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);
}
