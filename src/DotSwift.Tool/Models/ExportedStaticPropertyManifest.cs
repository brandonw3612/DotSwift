using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of a public static property exported on a static Swift enum namespace
/// or on a stateful <see cref="ExportedObjectManifest"/> class.
/// </summary>
public sealed class ExportedStaticPropertyManifest
{
    /// <summary>Gets or sets the Swift namespace enum or class name owning this static property.</summary>
    [JsonPropertyName("typeName")]
    public string TypeName { get; set; } = string.Empty;

    /// <summary>Gets or sets the Swift <c>lowerCamelCase</c> (or overridden) property name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the resolved type of the property.</summary>
    [JsonPropertyName("type")]
    public TypeRefManifest Type { get; set; } = new();

    /// <summary>Gets or sets the C ABI entry point for reading the property, or <see langword="null"/> if write-only.</summary>
    [JsonPropertyName("getterEntryPoint")]
    public string? GetterEntryPoint { get; set; }

    /// <summary>Gets or sets the C ABI entry point for setting the property, or <see langword="null"/> if read-only.</summary>
    [JsonPropertyName("setterEntryPoint")]
    public string? SetterEntryPoint { get; set; }

    /// <summary>Gets or sets a value indicating whether to emit non-throwing Swift accessors when eligible.</summary>
    [JsonPropertyName("noThrow")]
    public bool NoThrow { get; set; }

    /// <summary>Gets or sets optional documentation summary text for Swift DocC comments.</summary>
    [JsonPropertyName("doc")]
    public string? Doc { get; set; }
}
