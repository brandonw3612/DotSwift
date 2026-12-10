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

    /// <summary>Gets the C ABI entry point name for allocating native <c>DotSwiftBuffer</c> payloads from Swift callbacks.</summary>
    public string AllocBufferEntryPoint => $"{SymbolPrefix}_alloc_buffer";

    /// <summary>Gets the C ABI entry point name for allocating a cancellation token source handle.</summary>
    public string CancelCreateEntryPoint => $"{SymbolPrefix}_cancel_create";

    /// <summary>Gets the C ABI entry point name for triggering cancellation on an active handle.</summary>
    public string CancelTriggerEntryPoint => $"{SymbolPrefix}_cancel_trigger";

    /// <summary>Gets the C ABI entry point name for disposing and freeing a cancellation handle.</summary>
    public string CancelReleaseEntryPoint => $"{SymbolPrefix}_cancel_release";

    /// <summary>Gets the C ABI entry point name for creating a pull-based stream enumerator.</summary>
    public string StreamCreateEnumeratorEntryPoint => $"{SymbolPrefix}_stream_create_enumerator";

    /// <summary>Gets the C ABI entry point name for advancing a pull-based stream enumerator.</summary>
    public string StreamMoveNextEntryPoint => $"{SymbolPrefix}_stream_move_next";

    /// <summary>Gets the C ABI entry point name for cancelling an active pull-based stream enumerator.</summary>
    public string StreamCancelEnumeratorEntryPoint => $"{SymbolPrefix}_stream_cancel_enumerator";

    /// <summary>Gets the C ABI entry point name for signaling disposal of a pull-based stream enumerator from Swift <c>deinit</c>.</summary>
    public string StreamDisposeEnumeratorEntryPoint => $"{SymbolPrefix}_stream_dispose_enumerator";

    /// <summary>Gets the C ABI entry point name for releasing a pull-based stream sequence handle.</summary>
    public string StreamReleaseEntryPoint => $"{SymbolPrefix}_stream_release";

    /// <summary>Gets all exported enums referenced by exported signatures.</summary>
    public EquatableArray<ExportedEnum> Enums { get; }

    /// <summary>Gets all exported DTO structs/classes/records referenced by exported signatures.</summary>
    public EquatableArray<ExportedDto> Dtos { get; }

    /// <summary>Gets all exported polymorphic DTO unions referenced by exported signatures.</summary>
    public EquatableArray<ExportedUnion> Unions { get; }

    /// <summary>Gets all exported stateful objects and protocols.</summary>
    public EquatableArray<ExportedObject> Objects { get; }

    /// <summary>Gets all exported <c>[SwiftProtocol]</c> reverse interfaces implemented by Swift types.</summary>
    public EquatableArray<ExportedCallbackInterface> CallbackInterfaces { get; }

    /// <summary>Gets all top-level exported static methods.</summary>
    public EquatableArray<ExportedMethod> Methods { get; }

    /// <summary>Gets all top-level exported static properties.</summary>
    public EquatableArray<ExportedStaticProperty> Properties { get; }

    /// <summary>Gets all top-level exported static events.</summary>
    public EquatableArray<ExportedEvent> Events { get; }

    /// <summary>Gets a value indicating whether any exported method or object member is asynchronous.</summary>
    public bool HasAnyAsyncMethods =>
        Methods.Any(m => m.IsAsync)
        || Objects.Any(o => o.InstanceMethods.Any(m => m.IsAsync) || o.StaticMethods.Any(m => m.IsAsync));

    /// <summary>Gets a value indicating whether any exported method or object member returns an async stream.</summary>
    public bool HasAnyStreamMethods =>
        Methods.Any(m => m.IsStream)
        || Objects.Any(o => o.InstanceMethods.Any(m => m.IsStream) || o.StaticMethods.Any(m => m.IsStream));

    /// <summary>Gets a value indicating whether any static or object event is exported.</summary>
    public bool HasAnyEvents =>
        Events.Length > 0
        || Objects.Any(o => o.InstanceEvents.Length > 0 || o.StaticEvents.Length > 0);

    /// <summary>Gets a value indicating whether any async or event export uses cooperative cancellation handles.</summary>
    public bool HasAnyCancellableAsyncMethods =>
        HasAnyEvents
        || Methods.Any(m => m.IsAsync && m.HasCancellationToken)
        || Objects.Any(o =>
            o.InstanceMethods.Any(m => m.IsAsync && m.HasCancellationToken)
            || o.StaticMethods.Any(m => m.IsAsync && m.HasCancellationToken));

    /// <summary>Gets a value indicating whether any exported signature uses a Swift delegate or reverse callback interface.</summary>
    public bool HasAnyCallbacks =>
        CallbackInterfaces.Length > 0
        || ContainsAnyTypeMatching(t => t.Kind is SwiftTypeKind.Delegate or SwiftTypeKind.CallbackInterface);

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedModule"/> record.
    /// </summary>
    /// <param name="assemblyName">The compilation assembly name.</param>
    /// <param name="symbolPrefix">The snake_case C ABI symbol prefix.</param>
    /// <param name="enums">All exported enums referenced by exported signatures.</param>
    /// <param name="dtos">All exported DTOs referenced by exported signatures.</param>
    /// <param name="unions">All exported polymorphic DTO unions referenced by exported signatures.</param>
    /// <param name="objects">All exported stateful objects and protocols.</param>
    /// <param name="callbackInterfaces">All exported <c>[SwiftProtocol]</c> reverse interfaces.</param>
    /// <param name="methods">All top-level exported static methods.</param>
    /// <param name="properties">All top-level exported static properties.</param>
    /// <param name="events">All top-level exported static events.</param>
    public ExportedModule(
        string assemblyName,
        string symbolPrefix,
        EquatableArray<ExportedEnum> enums,
        EquatableArray<ExportedDto> dtos,
        EquatableArray<ExportedUnion> unions,
        EquatableArray<ExportedObject> objects,
        EquatableArray<ExportedCallbackInterface> callbackInterfaces,
        EquatableArray<ExportedMethod> methods,
        EquatableArray<ExportedStaticProperty> properties = default,
        EquatableArray<ExportedEvent> events = default)
    {
        AssemblyName = assemblyName;
        SymbolPrefix = symbolPrefix;
        Enums = enums;
        Dtos = dtos;
        Unions = unions;
        Objects = objects;
        CallbackInterfaces = callbackInterfaces;
        Methods = methods;
        Properties = properties;
        Events = events;
    }

    private bool ContainsAnyTypeMatching(Func<TypeRef, bool> predicate)
    {
        foreach (var method in Methods)
        {
            if (MatchesRecursive(method.ReturnType, predicate)) return true;
            foreach (var p in method.Parameters)
            {
                if (MatchesRecursive(p.Type, predicate)) return true;
            }
        }

        foreach (var prop in Properties)
        {
            if (MatchesRecursive(prop.Type, predicate)) return true;
        }

        foreach (var obj in Objects)
        {
            foreach (var ctor in obj.Constructors)
            {
                foreach (var p in ctor.Parameters)
                {
                    if (MatchesRecursive(p.Type, predicate)) return true;
                }
            }
            foreach (var prop in obj.Properties)
            {
                if (MatchesRecursive(prop.Type, predicate)) return true;
            }
            foreach (var prop in obj.StaticProperties)
            {
                if (MatchesRecursive(prop.Type, predicate)) return true;
            }
            foreach (var method in obj.InstanceMethods)
            {
                if (MatchesRecursive(method.ReturnType, predicate)) return true;
                foreach (var p in method.Parameters)
                {
                    if (MatchesRecursive(p.Type, predicate)) return true;
                }
            }
            foreach (var method in obj.StaticMethods)
            {
                if (MatchesRecursive(method.ReturnType, predicate)) return true;
                foreach (var p in method.Parameters)
                {
                    if (MatchesRecursive(p.Type, predicate)) return true;
                }
            }
        }

        foreach (var dto in Dtos)
        {
            foreach (var member in dto.Members)
            {
                if (MatchesRecursive(member.Type, predicate)) return true;
            }
        }

        foreach (var union in Unions)
        {
            foreach (var variant in union.Variants)
            {
                if (variant.PayloadType is not null && MatchesRecursive(variant.PayloadType, predicate)) return true;
            }
        }

        foreach (var cb in CallbackInterfaces)
        {
            foreach (var prop in cb.Properties)
            {
                if (MatchesRecursive(prop.Type, predicate)) return true;
            }
            foreach (var method in cb.Methods)
            {
                if (MatchesRecursive(method.ReturnType, predicate)) return true;
                foreach (var p in method.Parameters)
                {
                    if (MatchesRecursive(p.Type, predicate)) return true;
                }
            }
        }

        return false;
    }

    private static bool MatchesRecursive(TypeRef type, Func<TypeRef, bool> predicate)
    {
        if (predicate(type)) return true;
        if (type.ElementType is not null && MatchesRecursive(type.ElementType, predicate)) return true;
        if (type.KeyType is not null && MatchesRecursive(type.KeyType, predicate)) return true;
        if (type.ValueType is not null && MatchesRecursive(type.ValueType, predicate)) return true;
        if (type.DelegateReturnType is not null && MatchesRecursive(type.DelegateReturnType, predicate)) return true;
        foreach (var p in type.DelegateParameters)
        {
            if (MatchesRecursive(p.Type, predicate)) return true;
        }
        return false;
    }
}
