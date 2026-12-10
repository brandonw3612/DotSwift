namespace DotSwift.Attributes;

/// <summary>
/// Marks a public static class, public static method, public static property, or public static event to be exported to Swift via the NativeAOT C ABI.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Property | AttributeTargets.Event, Inherited = false, AllowMultiple = false)]
public sealed class SwiftExportAttribute : Attribute
{
    /// <summary>
    /// Gets or sets an optional custom name used in the generated Swift API.
    /// Defaults to a Swift-idiomatic <c>lowerCamelCase</c> name for methods, properties, and events, or the C# type name for classes.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Gets or sets an optional explicit C ABI symbol name for
    /// <see cref="System.Runtime.InteropServices.UnmanagedCallersOnlyAttribute.EntryPoint"/>.
    /// For read-write static properties, <c>_get</c> and <c>_set</c> suffixes are appended automatically.
    /// </summary>
    public string? EntryPoint { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to generate a non-throwing Swift function or static property
    /// (no <c>try</c> required, convenient inside SwiftUI <c>ViewBuilder</c> expressions).
    /// Ignored for async/streaming methods, events, instance members, and methods or property setters accepting stateful object handles.
    /// If a .NET exception occurs at runtime, Swift traps with a descriptive <c>fatalError</c>.
    /// </summary>
    public bool NoThrow { get; set; }
}
