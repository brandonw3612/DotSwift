using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of an exported DTO to be emitted as a Swift <c>struct</c>.
/// </summary>
public sealed class ExportedDtoManifest
{
    /// <summary>Gets or sets the Swift struct name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the ABI data-flow direction (<c>"ToSwift"</c>, <c>"FromSwift"</c>, or <c>"Both"</c>).</summary>
    [JsonPropertyName("direction")]
    public string Direction { get; set; } = "Both";

    /// <summary>Gets a value indicating whether Swift must emit a <c>_dotSwiftRead</c> decoder for this DTO.</summary>
    [JsonIgnore]
    public bool FlowsToSwift => Direction is "ToSwift" or "Both";

    /// <summary>Gets a value indicating whether Swift must emit a <c>_dotSwiftWrite</c> encoder and mutable <c>var</c> fields.</summary>
    [JsonIgnore]
    public bool FlowsFromSwift => Direction is "FromSwift" or "Both";

    /// <summary>Gets or sets optional documentation summary text for Swift DocC comments.</summary>
    [JsonPropertyName("doc")]
    public string? Doc { get; set; }

    /// <summary>Gets or sets the ordered stored fields of this DTO.</summary>
    [JsonPropertyName("fields")]
    public List<ExportedDtoFieldManifest> Fields { get; set; } = [];
}
