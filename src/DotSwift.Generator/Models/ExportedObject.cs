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

    /// <summary>Gets the exported public instance events.</summary>
    public EquatableArray<ExportedEvent> InstanceEvents { get; }

    /// <summary>Gets the exported public static events.</summary>
    public EquatableArray<ExportedEvent> StaticEvents { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedObject"/> record.
    /// </summary>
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
        EquatableArray<ExportedEvent> instanceEvents = default,
        EquatableArray<ExportedEvent> staticEvents = default,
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
        InstanceEvents = instanceEvents;
        StaticEvents = staticEvents;
        DocComment = docComment;
    }
}
