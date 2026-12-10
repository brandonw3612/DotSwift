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

    /// <summary>Gets the ordered constructor parameter descriptors (including any trailing <c>required</c> initializer parameters).</summary>
    public EquatableArray<ExportedParameter> Parameters { get; }

    /// <summary>
    /// Gets the C# member names corresponding to trailing <c>required</c> property or field initializer parameters
    /// appended after the constructor's declared parameters.
    /// Empty when the type has no <c>required</c> members or the constructor is marked with <c>[SetsRequiredMembers]</c>.
    /// </summary>
    public EquatableArray<string> RequiredInitializerMemberNames { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedObjectConstructor"/> record.
    /// </summary>
    /// <param name="entryPoint">The C ABI entry point symbol name.</param>
    /// <param name="parameters">The resolved constructor parameters (including any trailing required initializer parameters).</param>
    /// <param name="docComment">Optional XML doc summary.</param>
    /// <param name="requiredInitializerMemberNames">
    /// Optional C# member names assigned in an object initializer from the trailing parameters of <paramref name="parameters"/>.
    /// </param>
    public ExportedObjectConstructor(
        string entryPoint,
        EquatableArray<ExportedParameter> parameters,
        string? docComment = null,
        EquatableArray<string> requiredInitializerMemberNames = default)
    {
        EntryPoint = entryPoint;
        Parameters = parameters;
        DocComment = docComment;
        RequiredInitializerMemberNames = requiredInitializerMemberNames;
    }
}
