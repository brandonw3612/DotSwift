namespace DotSwift.Generator.Models;

/// <summary>
/// Semantic model of a parameter on a <c>[SwiftProtocol]</c> reverse-interface method.
/// </summary>
internal sealed record ExportedCallbackParameter
{
    /// <summary>Gets the C#/Swift parameter identifier.</summary>
    public string Name { get; }

    /// <summary>Gets the resolved DotSwift type descriptor.</summary>
    public TypeRef Type { get; }

    /// <summary>Gets the exact C# type syntax (including nullable annotations) for proxy interface implementation.</summary>
    public string ExactCSharpType { get; }

    /// <summary>Gets a value indicating whether the parameter uses the <c>in</c> modifier.</summary>
    public bool IsInParameter { get; }

    public ExportedCallbackParameter(string name, TypeRef type, string exactCSharpType, bool isInParameter = false)
    {
        Name = name;
        Type = type;
        ExactCSharpType = exactCSharpType;
        IsInParameter = isInParameter;
    }
}
