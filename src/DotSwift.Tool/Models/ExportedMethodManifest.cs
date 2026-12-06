using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of an exported static or instance method to be emitted in C headers and Swift wrappers.
/// </summary>
public sealed class ExportedMethodManifest
{
    /// <summary>Gets or sets the Swift enum namespace or object type name owning this method.</summary>
    [JsonPropertyName("typeName")]
    public string TypeName { get; set; } = string.Empty;

    /// <summary>Gets or sets the original C# method name.</summary>
    [JsonPropertyName("csharpMethodName")]
    public string CSharpMethodName { get; set; } = string.Empty;

    /// <summary>Gets or sets the Swift-idiomatic method name (with redundant <c>Async</c> suffix stripped when unambiguous).</summary>
    [JsonPropertyName("swiftMethodName")]
    public string SwiftMethodName { get; set; } = string.Empty;

    /// <summary>Gets or sets the unique C ABI entry point symbol name.</summary>
    [JsonPropertyName("entryPoint")]
    public string EntryPoint { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether the method is emitted as Swift <c>async throws</c>.</summary>
    [JsonPropertyName("isAsync")]
    public bool IsAsync { get; set; }

    /// <summary>Gets or sets a value indicating whether the method is emitted as a pull-based Swift <c>DotSwiftAsyncStream</c>.</summary>
    [JsonPropertyName("isStream")]
    public bool IsStream { get; set; }

    /// <summary>Gets or sets a value indicating whether a synchronous static method omits <c>throws</c> in Swift.</summary>
    [JsonPropertyName("noThrow")]
    public bool NoThrow { get; set; }

    /// <summary>Gets or sets a value indicating whether an async or streaming method bridges cooperative task cancellation.</summary>
    [JsonPropertyName("hasCancellationToken")]
    public bool HasCancellationToken { get; set; }

    /// <summary>Gets or sets optional documentation summary text for Swift DocC comments.</summary>
    [JsonPropertyName("doc")]
    public string? Doc { get; set; }

    /// <summary>Gets or sets the resolved return type (or yielded element type when <see cref="IsStream"/> is <see langword="true"/>).</summary>
    [JsonPropertyName("returnType")]
    public TypeRefManifest ReturnType { get; set; } = new();

    /// <summary>Gets or sets the ordered non-cancellation parameter descriptors.</summary>
    [JsonPropertyName("parameters")]
    public List<ExportedParameterManifest> Parameters { get; set; } = [];
}
