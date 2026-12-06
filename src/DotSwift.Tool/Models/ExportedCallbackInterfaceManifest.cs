using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of a <c>[SwiftProtocol]</c> reverse interface implemented in Swift and invoked from .NET.
/// </summary>
public sealed class ExportedCallbackInterfaceManifest
{
    /// <summary>Gets or sets the exported Swift protocol name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the minimal list of exported ancestor <c>[SwiftProtocol]</c> Swift protocol names refined by this protocol.</summary>
    [JsonPropertyName("implementedProtocols")]
    public List<string> ImplementedProtocols { get; set; } = [];

    /// <summary>Gets or sets a value indicating whether the .NET interface inherits from <see cref="System.IDisposable"/>.</summary>
    [JsonPropertyName("isDisposable")]
    public bool IsDisposable { get; set; }

    /// <summary>Gets or sets a value indicating whether an exported refined ancestor protocol already declares <c>dispose()</c>.</summary>
    [JsonPropertyName("baseIsDisposable")]
    public bool BaseIsDisposable { get; set; }

    /// <summary>Gets or sets the sync dispatch method ID for <see cref="System.IDisposable.Dispose"/>, or <see langword="null"/> if not disposable.</summary>
    [JsonPropertyName("disposeMethodId")]
    public int? DisposeMethodId { get; set; }

    /// <summary>Gets or sets optional documentation summary text for Swift DocC comments.</summary>
    [JsonPropertyName("doc")]
    public string? Doc { get; set; }

    /// <summary>Gets or sets all properties (own and inherited) dispatched on this reverse interface.</summary>
    [JsonPropertyName("properties")]
    public List<ExportedCallbackPropertyManifest> Properties { get; set; } = [];

    /// <summary>Gets or sets all methods (own and inherited) dispatched on this reverse interface.</summary>
    [JsonPropertyName("methods")]
    public List<ExportedCallbackMethodManifest> Methods { get; set; } = [];

    /// <summary>Gets a value indicating whether this interface has any synchronous operations (properties, sync methods, or disposal).</summary>
    [JsonIgnore]
    public bool HasSyncOperations =>
        DisposeMethodId.HasValue
        || Properties.Any(p => p.GetterMethodId.HasValue || p.SetterMethodId.HasValue)
        || Methods.Any(m => !m.IsAsync);

    /// <summary>Gets a value indicating whether this interface has any asynchronous methods.</summary>
    [JsonIgnore]
    public bool HasAsyncOperations => Methods.Any(m => m.IsAsync);
}
