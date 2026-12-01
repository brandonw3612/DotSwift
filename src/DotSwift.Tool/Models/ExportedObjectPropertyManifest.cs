using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of a public instance property on an <see cref="ExportedObjectManifest"/>.
/// </summary>
public sealed class ExportedObjectPropertyManifest
{
    /// <summary>Gets or sets the Swift <c>lowerCamelCase</c> property name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the resolved type of the property.</summary>
    [JsonPropertyName("type")]
    public TypeRefManifest Type { get; set; } = new();

    /// <summary>Gets or sets the C ABI entry point for reading the property, or empty when <see cref="OmitGetter"/> is <see langword="true"/>.</summary>
    [JsonPropertyName("getterEntryPoint")]
    public string GetterEntryPoint { get; set; } = string.Empty;

    /// <summary>Gets or sets the C ABI entry point for setting the property, or <see langword="null"/> if read-only.</summary>
    [JsonPropertyName("setterEntryPoint")]
    public string? SetterEntryPoint { get; set; }

    /// <summary>Gets or sets a value indicating whether the Swift getter is omitted because an ancestor already defines it.</summary>
    [JsonPropertyName("omitGetter")]
    public bool OmitGetter { get; set; }

    /// <summary>Gets or sets optional documentation summary text for Swift DocC comments.</summary>
    [JsonPropertyName("doc")]
    public string? Doc { get; set; }
}
