using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of a method declared on a <c>[SwiftProtocol]</c> reverse interface.
/// </summary>
public sealed class ExportedCallbackMethodManifest
{
    /// <summary>Gets or sets the sequential dispatch ID within the owning interface's sync or async dispatch table.</summary>
    [JsonPropertyName("methodId")]
    public int MethodId { get; set; }

    /// <summary>Gets or sets the normalized Swift method name.</summary>
    [JsonPropertyName("swiftName")]
    public string SwiftName { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether this method is emitted as Swift <c>async throws</c>.</summary>
    [JsonPropertyName("isAsync")]
    public bool IsAsync { get; set; }

    /// <summary>Gets or sets a value indicating whether this asynchronous method accepts a .NET <c>CancellationToken</c>.</summary>
    [JsonPropertyName("hasCancellationToken")]
    public bool HasCancellationToken { get; set; }

    /// <summary>Gets or sets a value indicating whether this method is already declared on an exported refined ancestor protocol.</summary>
    [JsonPropertyName("isInherited")]
    public bool IsInherited { get; set; }

    /// <summary>Gets or sets optional documentation summary text for Swift DocC comments.</summary>
    [JsonPropertyName("doc")]
    public string? Doc { get; set; }

    /// <summary>Gets or sets the unwrapped return type descriptor.</summary>
    [JsonPropertyName("returnType")]
    public TypeRefManifest ReturnType { get; set; } = new();

    /// <summary>Gets or sets the ordered non-cancellation parameter descriptors.</summary>
    [JsonPropertyName("parameters")]
    public List<ExportedParameterManifest> Parameters { get; set; } = [];
}
