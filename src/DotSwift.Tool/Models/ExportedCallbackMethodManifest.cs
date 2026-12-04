using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of a method declared on a <c>[SwiftProtocol]</c> reverse interface.
/// </summary>
public sealed class ExportedCallbackMethodManifest
{
    [JsonPropertyName("methodId")]
    public int MethodId { get; set; }

    [JsonPropertyName("swiftName")]
    public string SwiftName { get; set; } = string.Empty;

    [JsonPropertyName("isAsync")]
    public bool IsAsync { get; set; }

    [JsonPropertyName("hasCancellationToken")]
    public bool HasCancellationToken { get; set; }

    [JsonPropertyName("isInherited")]
    public bool IsInherited { get; set; }

    [JsonPropertyName("doc")]
    public string? Doc { get; set; }

    [JsonPropertyName("returnType")]
    public TypeRefManifest ReturnType { get; set; } = new();

    [JsonPropertyName("parameters")]
    public List<ExportedParameterManifest> Parameters { get; set; } = [];
}
