namespace DotSwift.Generator.Models;

/// <summary>
/// Semantic model of a method declared on a <c>[SwiftProtocol]</c> reverse interface.
/// </summary>
internal sealed record ExportedCallbackMethod
{
    /// <summary>Gets the unique sequential dispatch ID within the owning interface's sync or async dispatch table.</summary>
    public int MethodId { get; }

    /// <summary>Gets the original C# method name.</summary>
    public string CSharpName { get; }

    /// <summary>Gets the normalized Swift method name (trailing <c>Async</c> stripped when async).</summary>
    public string SwiftName { get; }

    /// <summary>Gets the fully qualified C# interface declaring this method.</summary>
    public string DeclaringInterfaceFullName { get; }

    /// <summary>Gets a value indicating whether this method is asynchronous (<c>Task</c>/<c>ValueTask</c>).</summary>
    public bool IsAsync { get; }

    /// <summary>Gets a value indicating whether this asynchronous method returns <c>ValueTask</c>/<c>ValueTask&lt;T&gt;</c>.</summary>
    public bool IsValueTask { get; }

    /// <summary>Gets a value indicating whether this method is already declared on an exported refined ancestor protocol.</summary>
    public bool IsInherited { get; }

    /// <summary>Gets the unwrapped return type descriptor (<see cref="SwiftTypeKind.Void"/> for <c>void</c>/<c>Task</c>/<c>ValueTask</c>).</summary>
    public TypeRef ReturnType { get; }

    /// <summary>Gets the exact C# return type syntax (including <c>Task&lt;T&gt;</c> and nullable annotations) for explicit interface implementation.</summary>
    public string ExactCSharpReturnType { get; }

    /// <summary>Gets the full C# parameter list (including <c>CancellationToken</c> if present).</summary>
    public EquatableArray<ExportedCallbackParameter> Parameters { get; }

    /// <summary>Gets the optional plain-text XML documentation summary.</summary>
    public string? DocComment { get; }

    /// <summary>Gets a value indicating whether any parameter is a <see cref="SwiftTypeKind.CancellationToken"/>.</summary>
    public bool HasCancellationToken => Parameters.Any(p => p.Type.Kind == SwiftTypeKind.CancellationToken);

    /// <summary>
    /// Initializes a new instance of the <see cref="ExportedCallbackMethod"/> record.
    /// </summary>
    /// <param name="methodId">The sequential dispatch ID within the owning interface's sync or async dispatch table.</param>
    /// <param name="cSharpName">The original C# method name.</param>
    /// <param name="swiftName">The normalized Swift method name.</param>
    /// <param name="declaringInterfaceFullName">The fully qualified C# interface declaring this method.</param>
    /// <param name="isAsync">Whether the method returns <c>Task</c> or <c>ValueTask</c>.</param>
    /// <param name="isValueTask">Whether the async method returns <c>ValueTask</c>/<c>ValueTask&lt;T&gt;</c>.</param>
    /// <param name="isInherited">Whether the method is already declared on an exported ancestor protocol.</param>
    /// <param name="returnType">The unwrapped return type descriptor.</param>
    /// <param name="exactCSharpReturnType">The exact C# return type syntax for explicit interface implementation.</param>
    /// <param name="parameters">The full C# parameter list.</param>
    /// <param name="docComment">Optional XML doc summary.</param>
    public ExportedCallbackMethod(
        int methodId,
        string cSharpName,
        string swiftName,
        string declaringInterfaceFullName,
        bool isAsync,
        bool isValueTask,
        bool isInherited,
        TypeRef returnType,
        string exactCSharpReturnType,
        EquatableArray<ExportedCallbackParameter> parameters,
        string? docComment = null)
    {
        MethodId = methodId;
        CSharpName = cSharpName;
        SwiftName = swiftName;
        DeclaringInterfaceFullName = declaringInterfaceFullName;
        IsAsync = isAsync;
        IsValueTask = isValueTask;
        IsInherited = isInherited;
        ReturnType = returnType;
        ExactCSharpReturnType = exactCSharpReturnType;
        Parameters = parameters;
        DocComment = docComment;
    }
}
