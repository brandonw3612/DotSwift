using DotSwift.Generator.Models;
using Microsoft.CodeAnalysis;

namespace DotSwift.Generator.Analysis;

/// <summary>
/// Intermediate specification representing a discovered <c>[SwiftObject]</c> target together with
/// its resolved inheritance hierarchy and runtime dispatch subtypes prior to member extraction.
/// </summary>
/// <param name="targetType">The Roslyn symbol for the exported class, abstract class, or interface.</param>
/// <param name="attribute">The <c>[SwiftObject]</c> attribute instance configuring export options.</param>
/// <param name="cSharpFullName">The fully qualified C# type name of <paramref name="targetType"/>.</param>
/// <param name="swiftName">The resolved Swift type or protocol name.</param>
internal sealed class ObjectSpec(
    INamedTypeSymbol targetType,
    AttributeData attribute,
    string cSharpFullName,
    string swiftName
)
{
    /// <summary>
    /// Gets the Roslyn type symbol for the exported object.
    /// </summary>
    public INamedTypeSymbol TargetType { get; } = targetType;

    /// <summary>
    /// Gets the <c>[SwiftObject]</c> attribute data associated with this export.
    /// </summary>
    public AttributeData Attribute { get; } = attribute;

    /// <summary>
    /// Gets the fully qualified C# type name.
    /// </summary>
    public string CSharpFullName { get; } = cSharpFullName;

    /// <summary>
    /// Gets the exported Swift class or protocol name.
    /// </summary>
    public string SwiftName { get; } = swiftName;

    /// <summary>
    /// Gets a value indicating whether <see cref="TargetType"/> is a C# interface.
    /// </summary>
    public bool IsInterface => TargetType.TypeKind == TypeKind.Interface;

    /// <summary>
    /// Gets a value indicating whether <see cref="TargetType"/> is declared abstract.
    /// </summary>
    public bool IsAbstract => TargetType.IsAbstract;

    /// <summary>
    /// Gets or sets the fully qualified C# name of the nearest exported base class, if any.
    /// </summary>
    public string? BaseObjectFullName { get; set; }

    /// <summary>
    /// Gets or sets the Swift name of the nearest exported base class, if any.
    /// </summary>
    public string? BaseObjectSwiftName { get; set; }

    /// <summary>
    /// Gets the fully qualified C# names of minimal exported interfaces implemented or refined by this type.
    /// </summary>
    public List<string> ImplementedProtocolFullNames { get; } = [];

    /// <summary>
    /// Gets the Swift protocol names corresponding to <see cref="ImplementedProtocolFullNames"/>.
    /// </summary>
    public List<string> ImplementedProtocolSwiftNames { get; } = [];

    /// <summary>
    /// Gets or sets a value indicating whether any exported class derives from this type.
    /// </summary>
    public bool HasExportedSubtypes { get; set; }

    /// <summary>
    /// Gets the ordered concrete exported subtypes used for runtime subtype tag dispatch.
    /// </summary>
    public List<ExportedObjectSubtype> RuntimeSubtypes { get; } = [];
}
