namespace DotSwift.Generator.Models;

/// <summary>
/// Semantic model of a stateful .NET class, abstract class, or interface exported to Swift via a <c>GCHandle</c>.
/// </summary>
internal sealed record ExportedObject
{
    /// <summary>Gets the fully qualified C# type name.</summary>
    public string CSharpFullName { get; }

    /// <summary>Gets the exported Swift class or protocol name.</summary>
    public string SwiftName { get; }

    /// <summary>Gets a value indicating whether the .NET type is an interface exported as a Swift <c>protocol</c>.</summary>
    public bool IsInterface { get; }

    /// <summary>Gets a value indicating whether the .NET type is abstract and therefore cannot be directly instantiated.</summary>
    public bool IsAbstract { get; }

    /// <summary>Gets a value indicating whether another exported class inherits from this type (disabling Swift <c>final</c>).</summary>
    public bool HasExportedSubtypes { get; }

    /// <summary>Gets the Swift name of the nearest exported ancestor class, or <see langword="null"/> if none.</summary>
    public string? BaseObjectSwiftName { get; }

    /// <summary>Gets a value indicating whether the exported base class already declares <c>dispose()</c>.</summary>
    public bool BaseIsDisposable { get; }

    /// <summary>Gets the minimal set of exported Swift protocol names conformed to or refined by this type.</summary>
    public EquatableArray<string> ImplementedProtocols { get; }

    /// <summary>Gets a value indicating whether the .NET type implements <see cref="System.IDisposable"/>.</summary>
    public bool IsDisposable { get; }

    /// <summary>Gets a value indicating whether Swift <c>deinit</c> should dispose the target before freeing its <c>GCHandle</c>.</summary>
    public bool DisposeOnDeinit { get; }

    /// <summary>Gets the C ABI entry point invoked by Swift <c>deinit</c> to release the handle.</summary>
    public string ReleaseEntryPoint { get; }

    /// <summary>Gets the C ABI entry point invoked by Swift <c>dispose()</c>, or <see langword="null"/> if not disposable.</summary>
    public string? DisposeEntryPoint { get; }

    /// <summary>Gets the C ABI entry point that returns a runtime subtype tag for polymorphic wrapping, or <see langword="null"/>.</summary>
    public string? RuntimeTypeEntryPoint { get; }

    /// <summary>Gets the ordered runtime subtype descriptors used to wrap handles as their most-derived exported Swift class.</summary>
    public EquatableArray<ExportedObjectSubtype> RuntimeSubtypes { get; }

    /// <summary>Gets the optional plain-text summary extracted from XML documentation.</summary>
    public string? DocComment { get; }

    /// <summary>Gets the exported public constructors.</summary>
    public EquatableArray<ExportedObjectConstructor> Constructors { get; }

    /// <summary>Gets the exported public instance properties.</summary>
    public EquatableArray<ExportedObjectProperty> Properties { get; }

    /// <summary>Gets the exported public instance methods.</summary>
    public EquatableArray<ExportedMethod> InstanceMethods { get; }

    /// <summary>Gets the exported public static methods (such as factory methods).</summary>
    public EquatableArray<ExportedMethod> StaticMethods { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedObject"/> record.
    /// </summary>
    /// <param name="cSharpFullName">The fully qualified C# type name.</param>
    /// <param name="swiftName">The exported Swift type name.</param>
    /// <param name="isInterface">Whether the type is a C# interface.</param>
    /// <param name="isAbstract">Whether the type is abstract.</param>
    /// <param name="hasExportedSubtypes">Whether any exported class derives from this type.</param>
    /// <param name="baseObjectSwiftName">Swift name of the direct exported base class, if any.</param>
    /// <param name="baseIsDisposable">Whether the exported base class is already disposable.</param>
    /// <param name="implementedProtocols">Minimal exported Swift protocols conformed to or refined by this type.</param>
    /// <param name="isDisposable">Whether the type implements <see cref="System.IDisposable"/>.</param>
    /// <param name="disposeOnDeinit">Whether <c>deinit</c> automatically disposes the instance.</param>
    /// <param name="releaseEntryPoint">C ABI entry point for releasing the handle.</param>
    /// <param name="disposeEntryPoint">Optional C ABI entry point for explicit disposal.</param>
    /// <param name="runtimeTypeEntryPoint">Optional C ABI entry point for runtime subtype tag lookup.</param>
    /// <param name="runtimeSubtypes">Exported concrete subtypes assignable to this type.</param>
    /// <param name="constructors">Exported constructors.</param>
    /// <param name="properties">Exported instance properties.</param>
    /// <param name="instanceMethods">Exported instance methods.</param>
    /// <param name="staticMethods">Exported static methods.</param>
    /// <param name="docComment">Optional XML doc summary.</param>
    public ExportedObject(
        string cSharpFullName,
        string swiftName,
        bool isInterface,
        bool isAbstract,
        bool hasExportedSubtypes,
        string? baseObjectSwiftName,
        bool baseIsDisposable,
        EquatableArray<string> implementedProtocols,
        bool isDisposable,
        bool disposeOnDeinit,
        string releaseEntryPoint,
        string? disposeEntryPoint,
        string? runtimeTypeEntryPoint,
        EquatableArray<ExportedObjectSubtype> runtimeSubtypes,
        EquatableArray<ExportedObjectConstructor> constructors,
        EquatableArray<ExportedObjectProperty> properties,
        EquatableArray<ExportedMethod> instanceMethods,
        EquatableArray<ExportedMethod> staticMethods,
        string? docComment = null)
    {
        CSharpFullName = cSharpFullName;
        SwiftName = swiftName;
        IsInterface = isInterface;
        IsAbstract = isAbstract;
        HasExportedSubtypes = hasExportedSubtypes;
        BaseObjectSwiftName = baseObjectSwiftName;
        BaseIsDisposable = baseIsDisposable;
        ImplementedProtocols = implementedProtocols;
        IsDisposable = isDisposable;
        DisposeOnDeinit = disposeOnDeinit;
        ReleaseEntryPoint = releaseEntryPoint;
        DisposeEntryPoint = disposeEntryPoint;
        RuntimeTypeEntryPoint = runtimeTypeEntryPoint;
        RuntimeSubtypes = runtimeSubtypes;
        Constructors = constructors;
        Properties = properties;
        InstanceMethods = instanceMethods;
        StaticMethods = staticMethods;
        DocComment = docComment;
    }
}
