namespace DotSwift.Generator.Models;

/// <summary>
/// Semantic model of a single parameter on an exported method or stateful object constructor.
/// </summary>
internal sealed record ExportedParameter
{
    /// <summary>Gets the parameter identifier.</summary>
    public string Name { get; }

    /// <summary>Gets the resolved type descriptor of the parameter.</summary>
    public TypeRef Type { get; }

    /// <summary>Gets an optional Swift literal expression for the parameter's default value, or <see langword="null"/>.</summary>
    public string? DefaultValueSwift { get; }

    /// <summary>Gets a value indicating whether the C# parameter uses the read-only <c>in</c> modifier.</summary>
    public bool IsInParameter { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedParameter"/> class.
    /// </summary>
    /// <param name="name">The parameter name.</param>
    /// <param name="type">The resolved type descriptor.</param>
    /// <param name="defaultValueSwift">Optional Swift default value expression.</param>
    /// <param name="isInParameter">Whether the parameter is declared with the <c>in</c> modifier.</param>
    public ExportedParameter(string name, TypeRef type, string? defaultValueSwift = null, bool isInParameter = false)
    {
        Name = name;
        Type = type;
        DefaultValueSwift = defaultValueSwift;
        IsInParameter = isInParameter;
    }
}
