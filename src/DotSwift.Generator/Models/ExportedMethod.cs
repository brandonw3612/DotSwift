namespace DotSwift.Generator.Models;

/// <summary>
/// Semantic model of a static or instance method exported across the C ABI to Swift.
/// </summary>
internal sealed record ExportedMethod
{
    /// <summary>Gets the fully qualified C# name of the type declaring this method.</summary>
    public string ContainingTypeFullName { get; }

    /// <summary>Gets the Swift type or enum namespace name under which this method is emitted.</summary>
    public string ContainingTypeSwiftName { get; }

    /// <summary>Gets the original C# method identifier.</summary>
    public string CSharpMethodName { get; }

    /// <summary>Gets the Swift-idiomatic method name emitted in Swift bindings.</summary>
    public string SwiftMethodName { get; }

    /// <summary>Gets the unique C ABI <c>EntryPoint</c> symbol name.</summary>
    public string EntryPoint { get; }

    /// <summary>Gets a value indicating whether this method bridges to Swift <c>async throws</c>.</summary>
    public bool IsAsync { get; }

    /// <summary>Gets a value indicating whether this method bridges to a pull-based Swift <c>DotSwiftAsyncStream</c>.</summary>
    public bool IsStream { get; }

    /// <summary>Gets a value indicating whether synchronous Swift wrappers omit <c>throws</c> and trap on unexpected errors.</summary>
    public bool NoThrow { get; }

    /// <summary>Gets the optional plain-text documentation summary propagated to Swift DocC comments.</summary>
    public string? DocComment { get; }

    /// <summary>Gets a value indicating whether any parameter has type <see cref="SwiftTypeKind.CancellationToken"/>.</summary>
    public bool HasCancellationToken => Parameters.Any(p => p.Type.Kind == SwiftTypeKind.CancellationToken);

    /// <summary>Gets the resolved return type, or the yielded item type when <see cref="IsStream"/> is <see langword="true"/>.</summary>
    public TypeRef ReturnType { get; }

    /// <summary>Gets the resolved parameter descriptors in declaration order.</summary>
    public EquatableArray<ExportedParameter> Parameters { get; }

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedMethod"/> record.
    /// </summary>
    /// <param name="containingTypeFullName">The fully qualified C# name of the declaring type.</param>
    /// <param name="containingTypeSwiftName">The Swift type or namespace name owning this method.</param>
    /// <param name="cSharpMethodName">The original C# method name.</param>
    /// <param name="swiftMethodName">The generated Swift method name.</param>
    /// <param name="entryPoint">The unique C ABI symbol name for <c>[UnmanagedCallersOnly]</c>.</param>
    /// <param name="isAsync">Whether the C# method returns <c>Task</c>, <c>Task&lt;T&gt;</c>, <c>ValueTask</c>, or <c>ValueTask&lt;T&gt;</c>.</param>
    /// <param name="isStream">Whether the C# method returns <c>IAsyncEnumerable&lt;T&gt;</c>.</param>
    /// <param name="noThrow">Whether a synchronous method is marked <c>NoThrow = true</c>.</param>
    /// <param name="returnType">The resolved return type (or stream element type for streams).</param>
    /// <param name="parameters">The resolved ordered parameter list.</param>
    /// <param name="docComment">Optional XML summary text extracted from C# documentation comments.</param>
    public ExportedMethod(
        string containingTypeFullName,
        string containingTypeSwiftName,
        string cSharpMethodName,
        string swiftMethodName,
        string entryPoint,
        bool isAsync,
        bool isStream,
        bool noThrow,
        TypeRef returnType,
        EquatableArray<ExportedParameter> parameters,
        string? docComment = null)
    {
        ContainingTypeFullName = containingTypeFullName;
        ContainingTypeSwiftName = containingTypeSwiftName;
        CSharpMethodName = cSharpMethodName;
        SwiftMethodName = swiftMethodName;
        EntryPoint = entryPoint;
        IsAsync = isAsync;
        IsStream = isStream;
        NoThrow = noThrow;
        ReturnType = returnType;
        Parameters = parameters;
        DocComment = docComment;
    }

    /// <summary>
    /// Creates a copy of this method descriptor with an updated <see cref="SwiftMethodName"/>.
    /// </summary>
    /// <param name="swiftMethodName">The replacement Swift method name.</param>
    /// <returns>A new <see cref="ExportedMethod"/> instance with the updated Swift name.</returns>
    public ExportedMethod WithSwiftMethodName(string swiftMethodName) => new(
        ContainingTypeFullName,
        ContainingTypeSwiftName,
        CSharpMethodName,
        swiftMethodName,
        EntryPoint,
        IsAsync,
        IsStream,
        NoThrow,
        ReturnType,
        Parameters,
        DocComment);
}
