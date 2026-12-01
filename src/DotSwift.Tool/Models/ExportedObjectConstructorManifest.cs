using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of a public constructor on an <see cref="ExportedObjectManifest"/>.
/// </summary>
public sealed class ExportedObjectConstructorManifest
{
    /// <summary>Gets or sets the C ABI entry point that constructs the .NET object and returns its <c>GCHandle</c>.</summary>
    [JsonPropertyName("entryPoint")]
    public string EntryPoint { get; set; } = string.Empty;

    /// <summary>Gets or sets optional documentation summary text for Swift DocC comments.</summary>
    [JsonPropertyName("doc")]
    public string? Doc { get; set; }

    /// <summary>Gets or sets the ordered constructor parameter descriptors.</summary>
    [JsonPropertyName("parameters")]
    public List<ExportedParameterManifest> Parameters { get; set; } = [];
}
