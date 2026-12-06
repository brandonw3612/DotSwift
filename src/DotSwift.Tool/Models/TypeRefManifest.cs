using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of a resolved type reference used in method signatures, properties, DTO fields, and union variants.
/// </summary>
public sealed class TypeRefManifest
{
    /// <summary>Gets or sets the DotSwift type kind name (matching <c>SwiftTypeKind</c>, such as <c>"Int32"</c>, <c>"Dto"</c>, or <c>"List"</c>).</summary>
    [JsonPropertyName("kind")]
    public string Kind { get; set; } = "Void";

    /// <summary>Gets or sets the Swift type name for named kinds (<c>Enum</c>, <c>Dto</c>, <c>Union</c>, <c>Object</c>, or <c>CallbackInterface</c>).</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    /// <summary>Gets or sets a value indicating whether an <c>Object</c> reference targets a Swift <c>protocol</c> (requiring <c>any</c>).</summary>
    [JsonPropertyName("isInterface")]
    public bool IsInterface { get; set; }

    /// <summary>Gets or sets the underlying primitive integral type name when <see cref="Kind"/> is <c>"Enum"</c>.</summary>
    [JsonPropertyName("underlyingType")]
    public string? UnderlyingType { get; set; }

    /// <summary>Gets or sets the inner element type for <c>Optional</c>, <c>List</c>, and <c>Set</c> kinds.</summary>
    [JsonPropertyName("elementType")]
    public TypeRefManifest? ElementType { get; set; }

    /// <summary>Gets or sets the key type when <see cref="Kind"/> is <c>"Dictionary"</c>.</summary>
    [JsonPropertyName("keyType")]
    public TypeRefManifest? KeyType { get; set; }

    /// <summary>Gets or sets the value type when <see cref="Kind"/> is <c>"Dictionary"</c>.</summary>
    [JsonPropertyName("valueType")]
    public TypeRefManifest? ValueType { get; set; }

    /// <summary>Gets or sets a value indicating whether a <c>Delegate</c> type is asynchronous.</summary>
    [JsonPropertyName("isAsync")]
    public bool IsAsync { get; set; }

    /// <summary>Gets or sets a value indicating whether an asynchronous <c>Delegate</c> accepts a <c>CancellationToken</c>.</summary>
    [JsonPropertyName("hasCancellationToken")]
    public bool HasCancellationToken { get; set; }

    /// <summary>Gets or sets the unwrapped return type when <see cref="Kind"/> is <c>"Delegate"</c>.</summary>
    [JsonPropertyName("returnType")]
    public TypeRefManifest? ReturnType { get; set; }

    /// <summary>Gets or sets the parameter list when <see cref="Kind"/> is <c>"Delegate"</c>.</summary>
    [JsonPropertyName("parameters")]
    public List<ExportedParameterManifest>? Parameters { get; set; }

    /// <summary>
    /// Gets a value indicating whether values of this type cross the C ABI serialized in a binary wire buffer
    /// rather than as a direct scalar C parameter or return value.
    /// </summary>
    [JsonIgnore]
    public bool UsesBinaryWire => Kind is "Dto" or "Union" or "Optional" or "List" or "Set" or "Dictionary"
        or "Guid" or "DateTime" or "DateTimeOffset" or "TimeSpan" or "Decimal" or "Uri" or "Data";
}
