using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of a single method or constructor parameter emitted in C prototypes and Swift signatures.
/// </summary>
public sealed class ExportedParameterManifest
{
    /// <summary>Gets or sets the parameter identifier name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the resolved parameter type descriptor.</summary>
    [JsonPropertyName("type")]
    public TypeRefManifest Type { get; set; } = new();

    /// <summary>Gets or sets an optional Swift literal default value expression, or <see langword="null"/> if required.</summary>
    [JsonPropertyName("defaultValue")]
    public string? DefaultValue { get; set; }
}
