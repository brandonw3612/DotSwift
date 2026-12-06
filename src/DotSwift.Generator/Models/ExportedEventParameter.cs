namespace DotSwift.Generator.Models;

/// <summary>
/// Semantic model of a single payload parameter carried by an exported C# <c>event</c>.
/// </summary>
internal sealed record ExportedEventParameter
{
    /// <summary>Gets the C# parameter name declared on the event delegate's <c>Invoke</c> method.</summary>
    public string CSharpName { get; }

    /// <summary>
    /// Gets the optional Swift tuple element label for multi-parameter custom delegates,
    /// or <see langword="null"/> for single-payload events and <c>System.Action&lt;...&gt;</c> delegates.
    /// </summary>
    public string? SwiftLabel { get; }

    /// <summary>Gets the resolved DotSwift type descriptor of the payload element.</summary>
    public TypeRef Type { get; }

    /// <summary>Gets a value indicating whether the delegate parameter is passed by <c>in</c> reference.</summary>
    public bool IsInParameter { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedEventParameter"/> record.
    /// </summary>
    /// <param name="cSharpName">The C# parameter name declared on the event delegate.</param>
    /// <param name="swiftLabel">Optional Swift tuple element label for multi-parameter custom delegates.</param>
    /// <param name="type">The resolved DotSwift type descriptor.</param>
    /// <param name="isInParameter">Whether the parameter uses the <c>in</c> modifier.</param>
    public ExportedEventParameter(
        string cSharpName,
        string? swiftLabel,
        TypeRef type,
        bool isInParameter = false)
    {
        CSharpName = cSharpName;
        SwiftLabel = swiftLabel;
        Type = type;
        IsInParameter = isInParameter;
    }
}
