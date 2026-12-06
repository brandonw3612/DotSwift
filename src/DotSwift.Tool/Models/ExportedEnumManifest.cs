using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of an exported enum to be emitted as an open <c>RawRepresentable</c> Swift <c>enum</c>
/// or a Swift <c>OptionSet</c> struct (when <see cref="IsFlags"/> is <see langword="true"/>).
/// </summary>
public sealed class ExportedEnumManifest
{
    /// <summary>Gets or sets the Swift enum name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets the underlying integral primitive kind name (such as <c>"Int32"</c> or <c>"UInt64"</c>).</summary>
    [JsonPropertyName("underlyingType")]
    public string UnderlyingType { get; set; } = "Int32";

    /// <summary>Gets or sets a value indicating whether the .NET enum is decorated with <c>[Flags]</c> and emitted as a Swift <c>OptionSet</c>.</summary>
    [JsonPropertyName("isFlags")]
    public bool IsFlags { get; set; }

    /// <summary>Gets or sets the ABI data-flow direction (<c>"ToSwift"</c>, <c>"FromSwift"</c>, or <c>"Both"</c>).</summary>
    [JsonPropertyName("direction")]
    public string Direction { get; set; } = "Both";

    /// <summary>Gets a value indicating whether Swift must emit a <c>_dotSwiftRead</c> decoder for this enum.</summary>
    [JsonIgnore]
    public bool FlowsToSwift => Direction is "ToSwift" or "Both";

    /// <summary>Gets a value indicating whether Swift must emit a <c>_dotSwiftWrite</c> encoder for this enum.</summary>
    [JsonIgnore]
    public bool FlowsFromSwift => Direction is "FromSwift" or "Both";

    /// <summary>Gets or sets optional documentation summary text for Swift DocC comments.</summary>
    [JsonPropertyName("doc")]
    public string? Doc { get; set; }

    /// <summary>Gets or sets the enum's constant case descriptors.</summary>
    [JsonPropertyName("members")]
    public List<ExportedEnumMemberManifest> Members { get; set; } = [];
}
