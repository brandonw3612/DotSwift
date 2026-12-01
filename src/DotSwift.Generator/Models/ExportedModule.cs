namespace DotSwift.Generator.Models;

/// <summary>
/// Root intermediate representation (IR) of all Swift-exported symbols discovered in a Bridge assembly.
/// </summary>
internal sealed record ExportedModule
{
    /// <summary>Gets the compilation assembly name.</summary>
    public string AssemblyName { get; }

    /// <summary>Gets the snake_case C ABI symbol prefix derived from <see cref="AssemblyName"/>.</summary>
    public string SymbolPrefix { get; }

    /// <summary>Gets the C ABI entry point name for releasing native UTF-8 strings.</summary>
    public string FreeStringEntryPoint => $"{SymbolPrefix}_free_string";

    /// <summary>Gets the C ABI entry point name for releasing native <c>DotSwiftBuffer</c> payloads.</summary>
    public string FreeBufferEntryPoint => $"{SymbolPrefix}_free_buffer";

    /// <summary>Gets the C ABI entry point name for allocating a cancellation token source handle.</summary>
    public string CancelCreateEntryPoint => $"{SymbolPrefix}_cancel_create";

    /// <summary>Gets the C ABI entry point name for triggering cancellation on an active handle.</summary>
    public string CancelTriggerEntryPoint => $"{SymbolPrefix}_cancel_trigger";

    /// <summary>Gets the C ABI entry point name for disposing and freeing a cancellation handle.</summary>
    public string CancelReleaseEntryPoint => $"{SymbolPrefix}_cancel_release";

    /// <summary>Gets all exported enums referenced by exported signatures.</summary>
    public EquatableArray<ExportedEnum> Enums { get; }

    /// <summary>Gets all exported DTO structs/classes/records referenced by exported signatures.</summary>
    public EquatableArray<ExportedDto> Dtos { get; }

    /// <summary>Gets all exported polymorphic DTO unions referenced by exported signatures.</summary>
    public EquatableArray<ExportedUnion> Unions { get; }

    /// <summary>Gets all exported stateful objects and protocols.</summary>
    public EquatableArray<ExportedObject> Objects { get; }

    /// <summary>Gets all top-level exported static methods.</summary>
    public EquatableArray<ExportedMethod> Methods { get; }

    /// <summary>Gets a value indicating whether any exported method or object member is asynchronous.</summary>
    public bool HasAnyAsyncMethods =>
        Methods.Any(m => m.IsAsync)
        || Objects.Any(o => o.InstanceMethods.Any(m => m.IsAsync) || o.StaticMethods.Any(m => m.IsAsync));

    /// <summary>Gets a value indicating whether any exported method or object member returns an async stream.</summary>
    public bool HasAnyStreamMethods =>
        Methods.Any(m => m.IsStream)
        || Objects.Any(o => o.InstanceMethods.Any(m => m.IsStream) || o.StaticMethods.Any(m => m.IsStream));

    /// <summary>Gets a value indicating whether any async or streaming method accepts a <c>CancellationToken</c>.</summary>
    public bool HasAnyCancellableAsyncMethods =>
        Methods.Any(m => (m.IsAsync || m.IsStream) && m.HasCancellationToken)
        || Objects.Any(o =>
            o.InstanceMethods.Any(m => (m.IsAsync || m.IsStream) && m.HasCancellationToken)
            || o.StaticMethods.Any(m => (m.IsAsync || m.IsStream) && m.HasCancellationToken));

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedModule"/> record.
    /// </summary>
    /// <param name="assemblyName">The .NET assembly name.</param>
    /// <param name="symbolPrefix">The snake_case C ABI symbol prefix.</param>
    /// <param name="enums">All exported enums.</param>
    /// <param name="dtos">All exported DTOs.</param>
    /// <param name="unions">All exported polymorphic unions.</param>
    /// <param name="objects">All exported stateful objects and protocols.</param>
    /// <param name="methods">All top-level exported static methods.</param>
    public ExportedModule(
        string assemblyName,
        string symbolPrefix,
        EquatableArray<ExportedEnum> enums,
        EquatableArray<ExportedDto> dtos,
        EquatableArray<ExportedUnion> unions,
        EquatableArray<ExportedObject> objects,
        EquatableArray<ExportedMethod> methods)
    {
        AssemblyName = assemblyName;
        SymbolPrefix = symbolPrefix;
        Enums = enums;
        Dtos = dtos;
        Unions = unions;
        Objects = objects;
        Methods = methods;
    }
}
