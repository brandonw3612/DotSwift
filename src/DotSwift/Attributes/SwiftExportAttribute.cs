namespace DotSwift.Attributes;

/// <summary>
/// Marks a public static class, public static method, or public static event to be exported to Swift via the NativeAOT C ABI.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Event, Inherited = false, AllowMultiple = false)]
public sealed class SwiftExportAttribute : Attribute
{
    /// <summary>
    /// Gets or sets an optional custom name used in the generated Swift API.
    /// Defaults to a Swift-idiomatic <c>lowerCamelCase</c> name for methods and events, or the C# type name for classes.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Gets or sets an optional explicit C ABI symbol name for
    /// <see cref="System.Runtime.InteropServices.UnmanagedCallersOnlyAttribute.EntryPoint"/>.
    /// </summary>
    public string? EntryPoint { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to generate a non-throwing Swift function for a synchronous method
    /// (no <c>try</c> required, convenient inside SwiftUI <c>ViewBuilder</c> expressions).
    /// Ignored for async/streaming methods, events, instance methods, and methods accepting stateful object handles.
    /// If a .NET exception occurs at runtime, Swift traps with a descriptive <c>fatalError</c>.
    /// </summary>
    public bool NoThrow { get; set; }
}
