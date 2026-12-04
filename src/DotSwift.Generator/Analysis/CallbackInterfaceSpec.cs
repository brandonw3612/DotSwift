using Microsoft.CodeAnalysis;

namespace DotSwift.Generator.Analysis;

/// <summary>
/// Mutable intermediate specification for a <c>[SwiftProtocol]</c> reverse-interface target,
/// populated during protocol hierarchy resolution prior to member extraction.
/// </summary>
internal sealed class CallbackInterfaceSpec(
    INamedTypeSymbol targetType,
    AttributeData attribute,
    string cSharpFullName,
    string swiftName,
    Location? location)
{
    /// <summary>Gets the Roslyn interface symbol marked with <c>[SwiftProtocol]</c>.</summary>
    public INamedTypeSymbol TargetType { get; } = targetType;

    /// <summary>Gets the <c>[SwiftProtocol]</c> attribute data.</summary>
    public AttributeData Attribute { get; } = attribute;

    /// <summary>Gets the fully qualified C# interface name.</summary>
    public string CSharpFullName { get; } = cSharpFullName;

    /// <summary>Gets the exported Swift protocol name.</summary>
    public string SwiftName { get; } = swiftName;

    /// <summary>Gets the source location for reporting diagnostics.</summary>
    public Location? Location { get; } = location;

    /// <summary>Gets the fully qualified C# names of minimal exported ancestor <c>[SwiftProtocol]</c> interfaces.</summary>
    public List<string> ImplementedProtocolFullNames { get; } = [];

    /// <summary>Gets the Swift names of minimal exported ancestor <c>[SwiftProtocol]</c> protocols.</summary>
    public List<string> ImplementedProtocolSwiftNames { get; } = [];
}
