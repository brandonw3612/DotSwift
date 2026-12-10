namespace DotSwift.Generator.Diagnostics;

/// <summary>
/// Centralizes fully qualified metadata names of DotSwift attributes and .NET BCL types
/// inspected by the source generator during semantic analysis.
/// </summary>
internal static class WellKnownTypes
{
    /// <summary>Fully qualified name of <c>DotSwift.Attributes.SwiftExportAttribute</c>.</summary>
    public const string SwiftExportAttribute = "DotSwift.Attributes.SwiftExportAttribute";

    /// <summary>Fully qualified name of <c>DotSwift.Attributes.SwiftStaticAttribute</c>.</summary>
    public const string SwiftStaticAttribute = "DotSwift.Attributes.SwiftStaticAttribute";

    /// <summary>Fully qualified name of <c>DotSwift.Attributes.SwiftObjectAttribute</c>.</summary>
    public const string SwiftObjectAttribute = "DotSwift.Attributes.SwiftObjectAttribute";

    /// <summary>Fully qualified name of <c>DotSwift.Attributes.SwiftProtocolAttribute</c>.</summary>
    public const string SwiftProtocolAttribute = "DotSwift.Attributes.SwiftProtocolAttribute";

    /// <summary>Fully qualified name of <c>DotSwift.Attributes.SwiftUnionAttribute</c>.</summary>
    public const string SwiftUnionAttribute = "DotSwift.Attributes.SwiftUnionAttribute";

    /// <summary>Fully qualified name of <c>DotSwift.Attributes.SwiftIgnoreAttribute</c>.</summary>
    public const string SwiftIgnoreAttribute = "DotSwift.Attributes.SwiftIgnoreAttribute";

    /// <summary>Fully qualified name of <c>System.Text.Json.Serialization.JsonDerivedTypeAttribute</c>.</summary>
    public const string JsonDerivedTypeAttribute = "System.Text.Json.Serialization.JsonDerivedTypeAttribute";

    /// <summary>Simple metadata name of <c>JsonIgnoreAttribute</c> recognized alongside <c>[SwiftIgnore]</c>.</summary>
    public const string JsonIgnoreAttributeName = "JsonIgnoreAttribute";

    /// <summary>Fully qualified name of <see cref="System.IDisposable"/>.</summary>
    public const string Disposable = "System.IDisposable";

    /// <summary>Fully qualified name of <see cref="System.FlagsAttribute"/>.</summary>
    public const string FlagsAttribute = "System.FlagsAttribute";

    /// <summary>Fully qualified name of <c>System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute</c>.</summary>
    public const string SetsRequiredMembersAttribute = "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute";

    /// <summary>Fully qualified name of <see cref="System.Threading.CancellationToken"/>.</summary>
    public const string CancellationToken = "System.Threading.CancellationToken";

    /// <summary>Fully qualified open generic name of <c>System.Collections.Generic.IAsyncEnumerable&lt;T&gt;</c>.</summary>
    public const string AsyncEnumerable = "System.Collections.Generic.IAsyncEnumerable<T>";

    /// <summary>Fully qualified name of <see cref="System.Threading.Tasks.Task"/>.</summary>
    public const string Task = "System.Threading.Tasks.Task";

    /// <summary>Fully qualified open generic name of <see cref="System.Threading.Tasks.Task{TResult}"/>.</summary>
    public const string GenericTask = "System.Threading.Tasks.Task<TResult>";

    /// <summary>Fully qualified name of <c>System.Threading.Tasks.ValueTask</c>.</summary>
    public const string ValueTask = "System.Threading.Tasks.ValueTask";

    /// <summary>Fully qualified open generic name of <c>System.Threading.Tasks.ValueTask&lt;TResult&gt;</c>.</summary>
    public const string GenericValueTask = "System.Threading.Tasks.ValueTask<TResult>";

    /// <summary>Fully qualified open generic name of <c>System.ReadOnlyMemory&lt;T&gt;</c>.</summary>
    public const string ReadOnlyMemory = "System.ReadOnlyMemory<T>";

    /// <summary>Fully qualified name of <see cref="System.EventHandler"/>.</summary>
    public const string EventHandler = "System.EventHandler";

    /// <summary>Fully qualified open generic name of <see cref="System.EventHandler{TEventArgs}"/>.</summary>
    public const string GenericEventHandler = "System.EventHandler<TEventArgs>";

    /// <summary>Fully qualified name of <see cref="System.EventArgs"/>.</summary>
    public const string EventArgs = "System.EventArgs";
}
