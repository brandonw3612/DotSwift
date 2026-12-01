using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of a single concrete case within an <see cref="ExportedUnionManifest"/>.
/// </summary>
public sealed class ExportedUnionVariantManifest
{
    /// <summary>Gets or sets the wire discriminator tag identifying this variant.</summary>
    [JsonPropertyName("tag")]
    public int Tag { get; set; }

    /// <summary>Gets or sets the Swift <c>lowerCamelCase</c> enum case name.</summary>
    [JsonPropertyName("caseName")]
    public string CaseName { get; set; } = string.Empty;

    /// <summary>Gets or sets the associated DTO payload type, or <see langword="null"/> for a payload-less marker case.</summary>
    [JsonPropertyName("payloadType")]
    public TypeRefManifest? PayloadType { get; set; }

    /// <summary>Gets or sets optional documentation summary text for Swift DocC comments.</summary>
    [JsonPropertyName("doc")]
    public string? Doc { get; set; }
}
