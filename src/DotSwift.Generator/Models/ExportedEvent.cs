namespace DotSwift.Generator.Models;

/// <summary>
/// Semantic model of a C# <c>event</c> exported to Swift as an <c>AsyncThrowingStream</c> subscription method
/// with configurable backpressure (<c>BufferingPolicy</c>).
/// </summary>
internal sealed record ExportedEvent
{
    /// <summary>Gets the fully qualified C# name of the declaring type.</summary>
    public string ContainingTypeFullName { get; }

    /// <summary>Gets the Swift namespace, class, or protocol name owning this event.</summary>
    public string ContainingTypeSwiftName { get; }

    /// <summary>Gets the original C# event name.</summary>
    public string CSharpEventName { get; }

    /// <summary>Gets the Swift-idiomatic method name used to subscribe to this event.</summary>
    public string SwiftEventName { get; }

    /// <summary>Gets the fully qualified non-nullable C# delegate type name of the event.</summary>
    public string DelegateTypeFullName { get; }

    /// <summary>
    /// Gets a value indicating whether the delegate's first parameter is an ignored <c>object? sender</c>
    /// (as in <see cref="System.EventHandler"/> and <see cref="System.EventHandler{TEventArgs}"/>).
    /// </summary>
    public bool HasSenderParameter { get; }

    /// <summary>
    /// Gets a value indicating whether the delegate's second parameter is an ignored <see cref="System.EventArgs"/>
    /// (producing a <c>Void</c> signal stream in Swift).
    /// </summary>
    public bool HasIgnoredEventArgsParameter { get; }

    /// <summary>
    /// Gets the resolved payload parameters forwarded to Swift.
    /// Empty for <c>Void</c> signal events, length 1 for single-value streams, and length 2+ for tuple streams.
    /// </summary>
    public EquatableArray<ExportedEventParameter> PayloadParameters { get; }

    /// <summary>Gets the unique C ABI entry point name allocated for subscribing to this event.</summary>
    public string EntryPoint { get; }

    /// <summary>Gets the optional plain-text summary extracted from XML documentation.</summary>
    public string? DocComment { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedEvent"/> record.
    /// </summary>
    /// <param name="containingTypeFullName">The fully qualified C# name of the declaring type.</param>
    /// <param name="containingTypeSwiftName">The Swift namespace, class, or protocol name owning this event.</param>
    /// <param name="cSharpEventName">The original C# event name.</param>
    /// <param name="swiftEventName">The Swift-idiomatic subscription method name.</param>
    /// <param name="delegateTypeFullName">The fully qualified non-nullable C# delegate type name.</param>
    /// <param name="hasSenderParameter">Whether the delegate includes an ignored <c>object? sender</c> parameter.</param>
    /// <param name="hasIgnoredEventArgsParameter">Whether the delegate includes an ignored <see cref="System.EventArgs"/> parameter.</param>
    /// <param name="payloadParameters">The resolved payload parameters forwarded to Swift.</param>
    /// <param name="entryPoint">The unique C ABI entry point name allocated for subscribing to this event.</param>
    /// <param name="docComment">Optional XML doc summary.</param>
    public ExportedEvent(
        string containingTypeFullName,
        string containingTypeSwiftName,
        string cSharpEventName,
        string swiftEventName,
        string delegateTypeFullName,
        bool hasSenderParameter,
        bool hasIgnoredEventArgsParameter,
        EquatableArray<ExportedEventParameter> payloadParameters,
        string entryPoint,
        string? docComment = null)
    {
        ContainingTypeFullName = containingTypeFullName;
        ContainingTypeSwiftName = containingTypeSwiftName;
        CSharpEventName = cSharpEventName;
        SwiftEventName = swiftEventName;
        DelegateTypeFullName = delegateTypeFullName;
        HasSenderParameter = hasSenderParameter;
        HasIgnoredEventArgsParameter = hasIgnoredEventArgsParameter;
        PayloadParameters = payloadParameters;
        EntryPoint = entryPoint;
        DocComment = docComment;
    }
}
