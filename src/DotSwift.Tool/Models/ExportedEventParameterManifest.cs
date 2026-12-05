using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of a single payload element carried by an exported C# <c>event</c>.
/// </summary>
public sealed class ExportedEventParameterManifest
{
    /// <summary>
    /// Gets or sets the optional Swift tuple element label for multi-parameter custom delegates.
    /// </summary>
    [JsonPropertyName("label")]
    public string? Label { get; set; }

    /// <summary>Gets or sets the payload element type descriptor.</summary>
    [JsonPropertyName("type")]
    public TypeRefManifest Type { get; set; } = new();
}
