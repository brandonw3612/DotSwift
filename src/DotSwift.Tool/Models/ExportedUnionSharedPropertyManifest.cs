using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of a base-type property shared across every variant of an <see cref="ExportedUnionManifest"/>,
/// emitted as a forwarding computed property on the generated Swift enum.
/// </summary>
public sealed class ExportedUnionSharedPropertyManifest
{
    /// <summary>Gets or sets the Swift <c>lowerCamelCase</c> property name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the resolved type of the shared property.</summary>
    [JsonPropertyName("type")]
    public TypeRefManifest Type { get; set; } = new();

    /// <summary>Gets or sets optional documentation summary text for Swift DocC comments.</summary>
    [JsonPropertyName("doc")]
    public string? Doc { get; set; }
}
