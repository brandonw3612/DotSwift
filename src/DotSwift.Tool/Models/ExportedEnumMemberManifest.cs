using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of a single case inside an <see cref="ExportedEnumManifest"/>.
/// </summary>
public sealed class ExportedEnumMemberManifest
{
    /// <summary>Gets or sets the Swift <c>lowerCamelCase</c> enum case name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the invariant numeric literal representing the case's raw value.</summary>
    [JsonPropertyName("rawValue")]
    public string RawValue { get; set; } = "0";

    /// <summary>Gets or sets optional documentation summary text for Swift DocC comments.</summary>
    [JsonPropertyName("doc")]
    public string? Doc { get; set; }
}
