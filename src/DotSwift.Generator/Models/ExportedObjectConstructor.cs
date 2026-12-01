namespace DotSwift.Generator.Models;

/// <summary>
/// Semantic model of a public constructor on an <see cref="ExportedObject"/> exposed as a throwing Swift <c>init</c>.
/// </summary>
internal sealed record ExportedObjectConstructor
{
    /// <summary>Gets the unique C ABI entry point name that allocates the object and returns its <c>GCHandle</c>.</summary>
    public string EntryPoint { get; }

    /// <summary>Gets the optional plain-text summary extracted from XML documentation.</summary>
    public string? DocComment { get; }

    /// <summary>Gets the ordered constructor parameter descriptors.</summary>
    public EquatableArray<ExportedParameter> Parameters { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedObjectConstructor"/> record.
    /// </summary>
    /// <param name="entryPoint">The C ABI entry point symbol name.</param>
    /// <param name="parameters">The resolved constructor parameters.</param>
    /// <param name="docComment">Optional XML doc summary.</param>
    public ExportedObjectConstructor(string entryPoint, EquatableArray<ExportedParameter> parameters, string? docComment = null)
    {
        EntryPoint = entryPoint;
        Parameters = parameters;
        DocComment = docComment;
    }
}
