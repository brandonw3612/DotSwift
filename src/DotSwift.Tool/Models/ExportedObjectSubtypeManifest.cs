using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest entry mapping a runtime subtype dispatch tag to a concrete exported Swift class name.
/// </summary>
public sealed class ExportedObjectSubtypeManifest
{
    /// <summary>Gets or sets the one-based runtime tag returned by the object's <c>runtimeTypeEntryPoint</c>.</summary>
    [JsonPropertyName("tag")]
    public int Tag { get; set; }

    /// <summary>Gets or sets the Swift subclass name instantiated when <see cref="Tag"/> matches.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;
}
