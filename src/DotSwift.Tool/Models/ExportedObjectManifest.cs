using System.Text.Json.Serialization;

namespace DotSwift.Tool.Models;

/// <summary>
/// Manifest descriptor of a stateful .NET class, abstract class, or interface exported to Swift via a <c>GCHandle</c>.
/// </summary>
public sealed class ExportedObjectManifest
{
    /// <summary>Gets or sets the exported Swift class or protocol name.</summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Gets or sets a value indicating whether this type is emitted as a Swift <c>protocol</c>.</summary>
    [JsonPropertyName("isInterface")]
    public bool IsInterface { get; set; }

    /// <summary>Gets or sets a value indicating whether this type is abstract and cannot be directly instantiated.</summary>
    [JsonPropertyName("isAbstract")]
    public bool IsAbstract { get; set; }

    /// <summary>Gets or sets a value indicating whether another exported class inherits from this type.</summary>
    [JsonPropertyName("hasExportedSubtypes")]
    public bool HasExportedSubtypes { get; set; }

    /// <summary>Gets or sets the Swift name of the direct exported base class, or <see langword="null"/> if none.</summary>
    [JsonPropertyName("baseObject")]
    public string? BaseObject { get; set; }

    /// <summary>Gets or sets a value indicating whether the exported base class already declares <c>dispose()</c>.</summary>
    [JsonPropertyName("baseIsDisposable")]
    public bool BaseIsDisposable { get; set; }

    /// <summary>Gets or sets the minimal list of exported Swift protocols conformed to or refined by this type.</summary>
    [JsonPropertyName("implementedProtocols")]
    public List<string> ImplementedProtocols { get; set; } = [];

    /// <summary>Gets or sets a value indicating whether the type exposes explicit <c>dispose()</c> support.</summary>
    [JsonPropertyName("isDisposable")]
    public bool IsDisposable { get; set; }

    /// <summary>Gets or sets a value indicating whether Swift <c>deinit</c> disposes the managed target before freeing its handle.</summary>
    [JsonPropertyName("disposeOnDeinit")]
    public bool DisposeOnDeinit { get; set; } = true;

    /// <summary>Gets or sets the C ABI entry point invoked by Swift <c>deinit</c> to release the handle.</summary>
    [JsonPropertyName("releaseEntryPoint")]
    public string ReleaseEntryPoint { get; set; } = string.Empty;

    /// <summary>Gets or sets the C ABI entry point invoked by Swift <c>dispose()</c>, or <see langword="null"/>.</summary>
    [JsonPropertyName("disposeEntryPoint")]
    public string? DisposeEntryPoint { get; set; }

    /// <summary>Gets or sets the C ABI entry point returning a runtime subtype tag for polymorphic handle wrapping.</summary>
    [JsonPropertyName("runtimeTypeEntryPoint")]
    public string? RuntimeTypeEntryPoint { get; set; }

    /// <summary>Gets or sets the ordered runtime subtype tag mappings for polymorphic dispatch.</summary>
    [JsonPropertyName("runtimeSubtypes")]
    public List<ExportedObjectSubtypeManifest> RuntimeSubtypes { get; set; } = [];

    /// <summary>Gets or sets optional documentation summary text for Swift DocC comments.</summary>
    [JsonPropertyName("doc")]
    public string? Doc { get; set; }

    /// <summary>Gets or sets the exported constructors emitted as throwing Swift initializers.</summary>
    [JsonPropertyName("constructors")]
    public List<ExportedObjectConstructorManifest> Constructors { get; set; } = [];

    /// <summary>Gets or sets the exported instance properties.</summary>
    [JsonPropertyName("properties")]
    public List<ExportedObjectPropertyManifest> Properties { get; set; } = [];

    /// <summary>Gets or sets the exported instance methods.</summary>
    [JsonPropertyName("instanceMethods")]
    public List<ExportedMethodManifest> InstanceMethods { get; set; } = [];

    /// <summary>Gets or sets the exported static methods (such as factory methods).</summary>
    [JsonPropertyName("staticMethods")]
    public List<ExportedMethodManifest> StaticMethods { get; set; } = [];

    /// <summary>Gets or sets the exported instance events.</summary>
    [JsonPropertyName("instanceEvents")]
    public List<ExportedEventManifest> InstanceEvents { get; set; } = [];

    /// <summary>Gets or sets the exported static events.</summary>
    [JsonPropertyName("staticEvents")]
    public List<ExportedEventManifest> StaticEvents { get; set; } = [];
}
