using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of a property declared on a <c>[SwiftProtocol]</c> reverse interface.
/// </summary>
public sealed class ExportedCallbackPropertyManifest
{
    /// <summary>Gets or sets the Swift <c>lowerCamelCase</c> property name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the resolved property type descriptor.</summary>
    [JsonPropertyName("type")]
    public TypeRefManifest Type { get; set; } = new();

    /// <summary>Gets or sets the sync dispatch method ID for reading the property, or <see langword="null"/> if write-only.</summary>
    [JsonPropertyName("getterMethodId")]
    public int? GetterMethodId { get; set; }

    /// <summary>Gets or sets the sync dispatch method ID for writing the property, or <see langword="null"/> if read-only.</summary>
    [JsonPropertyName("setterMethodId")]
    public int? SetterMethodId { get; set; }

    /// <summary>Gets or sets a value indicating whether this property is already declared on an exported refined ancestor protocol.</summary>
    [JsonPropertyName("isInherited")]
    public bool IsInherited { get; set; }

    /// <summary>Gets or sets optional documentation summary text for Swift DocC comments.</summary>
    [JsonPropertyName("doc")]
    public string? Doc { get; set; }
}
