using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of an exported C# <c>event</c> bridged to a Swift <c>AsyncThrowingStream</c> subscription method.
/// </summary>
public sealed class ExportedEventManifest
{
    /// <summary>Gets or sets the Swift namespace, class, or protocol name owning this event.</summary>
    [JsonPropertyName("typeName")]
    public string TypeName { get; set; } = string.Empty;

    /// <summary>Gets or sets the original C# event name.</summary>
    [JsonPropertyName("csharpEventName")]
    public string CSharpEventName { get; set; } = string.Empty;

    /// <summary>Gets or sets the Swift-idiomatic method name used to subscribe to this event.</summary>
    [JsonPropertyName("swiftEventName")]
    public string SwiftEventName { get; set; } = string.Empty;

    /// <summary>Gets or sets the NativeAOT C ABI entry point name for subscribing to this event.</summary>
    [JsonPropertyName("entryPoint")]
    public string EntryPoint { get; set; } = string.Empty;

    /// <summary>Gets or sets optional documentation summary text for Swift DocC comments.</summary>
    [JsonPropertyName("doc")]
    public string? Doc { get; set; }

    /// <summary>
    /// Gets or sets the payload elements forwarded to Swift.
    /// Empty for <c>Void</c> signal events, length 1 for single-value streams, and length 2+ for tuple streams.
    /// </summary>
    [JsonPropertyName("payload")]
    public List<ExportedEventParameterManifest> Payload { get; set; } = [];
}
