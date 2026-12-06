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

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedCallbackParameter"/> record.
    /// </summary>
    /// <param name="name">The parameter identifier.</param>
    /// <param name="type">The resolved DotSwift type descriptor.</param>
    /// <param name="exactCSharpType">The exact C# type syntax for proxy implementation.</param>
    /// <param name="isInParameter">Whether the parameter uses the <c>in</c> modifier.</param>
    public ExportedCallbackParameter(string name, TypeRef type, string exactCSharpType, bool isInParameter = false)
    {
        Name = name;
        Type = type;
        ExactCSharpType = exactCSharpType;
        IsInParameter = isInParameter;
    }
}
