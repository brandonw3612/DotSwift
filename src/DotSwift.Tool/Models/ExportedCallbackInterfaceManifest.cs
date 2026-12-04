using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of a <c>[SwiftProtocol]</c> reverse interface implemented in Swift and invoked from .NET.
/// </summary>
public sealed class ExportedCallbackInterfaceManifest
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("implementedProtocols")]
    public List<string> ImplementedProtocols { get; set; } = [];

    [JsonPropertyName("isDisposable")]
    public bool IsDisposable { get; set; }

    [JsonPropertyName("baseIsDisposable")]
    public bool BaseIsDisposable { get; set; }

    [JsonPropertyName("disposeMethodId")]
    public int? DisposeMethodId { get; set; }

    [JsonPropertyName("doc")]
    public string? Doc { get; set; }

    [JsonPropertyName("properties")]
    public List<ExportedCallbackPropertyManifest> Properties { get; set; } = [];

    [JsonPropertyName("methods")]
    public List<ExportedCallbackMethodManifest> Methods { get; set; } = [];

    [JsonIgnore]
    public bool HasSyncOperations =>
        DisposeMethodId.HasValue
        || Properties.Any(p => p.GetterMethodId.HasValue || p.SetterMethodId.HasValue)
        || Methods.Any(m => !m.IsAsync);

    [JsonIgnore]
    public bool HasAsyncOperations => Methods.Any(m => m.IsAsync);
}
