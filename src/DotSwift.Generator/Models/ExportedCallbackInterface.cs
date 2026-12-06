namespace DotSwift.Generator.Models;

/// <summary>
/// Semantic model of a <c>[SwiftProtocol]</c> .NET interface implemented by Swift types and passed back into .NET.
/// </summary>
internal sealed record ExportedCallbackInterface
{
    /// <summary>Gets the fully qualified C# interface name.</summary>
    public string CSharpFullName { get; }

    /// <summary>Gets the exported Swift protocol name.</summary>
    public string SwiftName { get; }

    /// <summary>Gets the sanitized C# proxy class identifier emitted in the <c>DotSwift.Generated</c> namespace.</summary>
    public string ProxyClassName { get; }

    /// <summary>Gets the minimal set of exported ancestor <c>[SwiftProtocol]</c> Swift protocol names refined by this protocol.</summary>
    public EquatableArray<string> ImplementedProtocols { get; }

    /// <summary>Gets a value indicating whether the interface inherits from <see cref="System.IDisposable"/>.</summary>
    public bool IsDisposable { get; }

    /// <summary>Gets a value indicating whether an exported refined ancestor protocol already declares <c>dispose()</c>.</summary>
    public bool BaseIsDisposable { get; }

    /// <summary>Gets the sync dispatch method ID for <see cref="System.IDisposable.Dispose"/>, or <see langword="null"/> if not disposable.</summary>
    public int? DisposeMethodId { get; }

    /// <summary>Gets the optional plain-text XML documentation summary.</summary>
    public string? DocComment { get; }

    /// <summary>Gets all properties (both own and inherited) implemented by the C# proxy and Swift dispatch table.</summary>
    public EquatableArray<ExportedCallbackProperty> Properties { get; }

    /// <summary>Gets all methods (both own and inherited) implemented by the C# proxy and Swift dispatch table.</summary>
    public EquatableArray<ExportedCallbackMethod> Methods { get; }

    /// <summary>Gets a value indicating whether this interface has any synchronous operations (properties, sync methods, or dispose).</summary>
    public bool HasSyncOperations =>
        DisposeMethodId.HasValue
        || Properties.Any(p => p.GetterMethodId.HasValue || p.SetterMethodId.HasValue)
        || Methods.Any(m => !m.IsAsync);

    /// <summary>Gets a value indicating whether this interface has any asynchronous methods.</summary>
    public bool HasAsyncOperations => Methods.Any(m => m.IsAsync);

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedCallbackInterface"/> record.
    /// </summary>
    /// <param name="cSharpFullName">The fully qualified C# interface name.</param>
    /// <param name="swiftName">The exported Swift protocol name.</param>
    /// <param name="proxyClassName">The generated C# proxy class name.</param>
    /// <param name="implementedProtocols">The minimal exported ancestor protocol names refined by this protocol.</param>
    /// <param name="isDisposable">Whether the interface inherits from <see cref="System.IDisposable"/>.</param>
    /// <param name="baseIsDisposable">Whether a refined ancestor protocol already declares <c>dispose()</c>.</param>
    /// <param name="disposeMethodId">The sync dispatch ID for <see cref="System.IDisposable.Dispose"/>, if disposable.</param>
    /// <param name="properties">All properties implemented by the proxy and Swift dispatch table.</param>
    /// <param name="methods">All methods implemented by the proxy and Swift dispatch table.</param>
    /// <param name="docComment">Optional XML doc summary.</param>
    public ExportedCallbackInterface(
        string cSharpFullName,
        string swiftName,
        string proxyClassName,
        EquatableArray<string> implementedProtocols,
        bool isDisposable,
        bool baseIsDisposable,
        int? disposeMethodId,
        EquatableArray<ExportedCallbackProperty> properties,
        EquatableArray<ExportedCallbackMethod> methods,
        string? docComment = null)
    {
        CSharpFullName = cSharpFullName;
        SwiftName = swiftName;
        ProxyClassName = proxyClassName;
        ImplementedProtocols = implementedProtocols;
        IsDisposable = isDisposable;
        BaseIsDisposable = baseIsDisposable;
        DisposeMethodId = disposeMethodId;
        Properties = properties;
        Methods = methods;
        DocComment = docComment;
    }
}
