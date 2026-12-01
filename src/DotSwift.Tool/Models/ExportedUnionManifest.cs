using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of an exported polymorphic DTO union emitted as a Swift associated-value <c>enum</c>.
/// </summary>
public sealed class ExportedUnionManifest
{
    /// <summary>Gets or sets the Swift enum name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the ABI data-flow direction (<c>"ToSwift"</c>, <c>"FromSwift"</c>, or <c>"Both"</c>).</summary>
    [JsonPropertyName("direction")]
    public string Direction { get; set; } = "Both";

    /// <summary>Gets a value indicating whether Swift must emit a <c>_dotSwiftRead</c> decoder for this union.</summary>
    [JsonIgnore]
    public bool FlowsToSwift => Direction is "ToSwift" or "Both";

    /// <summary>Gets a value indicating whether Swift must emit a <c>_dotSwiftWrite</c> encoder for this union.</summary>
    [JsonIgnore]
    public bool FlowsFromSwift => Direction is "FromSwift" or "Both";

    /// <summary>Gets or sets optional documentation summary text for Swift DocC comments.</summary>
    [JsonPropertyName("doc")]
    public string? Doc { get; set; }

    /// <summary>Gets or sets the ordered variant cases of this union.</summary>
    [JsonPropertyName("variants")]
    public List<ExportedUnionVariantManifest> Variants { get; set; } = [];

    /// <summary>Gets or sets properties common to all variants that are emitted as forwarding computed properties.</summary>
    [JsonPropertyName("sharedProperties")]
    public List<ExportedUnionSharedPropertyManifest> SharedProperties { get; set; } = [];
}
