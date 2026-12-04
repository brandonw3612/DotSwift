using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of a property declared on a <c>[SwiftProtocol]</c> reverse interface.
/// </summary>
public sealed class ExportedCallbackPropertyManifest
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("type")]
    public TypeRefManifest Type { get; set; } = new();

    [JsonPropertyName("getterMethodId")]
    public int? GetterMethodId { get; set; }

    [JsonPropertyName("setterMethodId")]
    public int? SetterMethodId { get; set; }

    [JsonPropertyName("isInherited")]
    public bool IsInherited { get; set; }

    [JsonPropertyName("doc")]
    public string? Doc { get; set; }
}
